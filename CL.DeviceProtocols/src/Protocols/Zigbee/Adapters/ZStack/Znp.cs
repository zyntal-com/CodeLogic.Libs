using System.Threading.Channels;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

/// <summary>A step with the stick failed. It stays inside the adapter: every public method turns it into a result.</summary>
internal sealed class ZnpException(Error error) : Exception(error.Message)
{
    public Error Error { get; } = error;
}

/// <summary>
/// The connection to the firmware: one request at a time with its answer, and what the stick tells by itself, in order. A loop reads the port and never waits for
/// anything else; another one hands out the events.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/z-stack/znp/znp.ts</c>.</remarks>
internal sealed class Znp(IByteTransport transport, ZStackTimings timings, ILogger log) : IAsyncDisposable
{
    private readonly SemaphoreSlim _oneRequest = new(1, 1);
    private readonly Lock _gate = new();
    private readonly List<Waiter> _waiters = [];
    private readonly Channel<MtFrame> _events = Channel.CreateUnbounded<MtFrame>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _closing = new();
    private Pending? _pending;
    private Error? _over;
    private Task _reading = Task.CompletedTask;
    private Task _telling = Task.CompletedTask;

    private sealed record Pending(MtSystem System, byte Command, TaskCompletionSource<byte[]> Answer);

    /// <summary>Handles what the stick tells, one after the other.</summary>
    public Func<MtFrame, Task>? Handler { get; set; }

    /// <summary>The port is gone.</summary>
    public event Action<string>? Lost;

    /// <summary>Whether requests can be sent.</summary>
    public bool IsOpen { get; private set; }

    public async Task<Result> OpenAsync(CancellationToken ct)
    {
        var opened = await transport.OpenAsync(ct).ConfigureAwait(false);
        if (opened.IsFailure) return opened;
        IsOpen = true;
        _reading = Task.Run(ReadAsync, CancellationToken.None);
        _telling = Task.Run(TellAsync, CancellationToken.None);
        return Result.Success();
    }

    private async Task ReadAsync()
    {
        var parser = new MtParser();
        var buffer = new byte[512];
        var why = "The connection to the stick was closed.";
        try
        {
            while (!_closing.IsCancellationRequested)
            {
                var count = await transport.ReadAsync(buffer, _closing.Token).ConfigureAwait(false);
                if (count == 0) break;
                foreach (var frame in parser.Push(buffer.AsSpan(0, count))) Take(frame);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or UnauthorizedAccessException) { why = $"The connection to the stick was lost: {ex.Message}"; }
        if (_closing.IsCancellationRequested) return;
        Fail(Error.Unavailable(DeviceProtocolsErrors.NotConnected, why));
        Lost?.Invoke(why);
    }

    private void Take(MtFrame frame)
    {
        if (log.IsEnabled(LogLevel.Trace)) log.Trace($"Z-Stack: < {frame}");
        if (frame.Type == MtType.Answer)
        {
            Pending? pending;
            lock (_gate) pending = _pending;
            if (pending is not null && frame.Is(pending.System, pending.Command)) pending.Answer.TrySetResult(frame.Data);
            // "I do not know this": its status, and the two command bytes that it got.
            else if (pending is not null && frame.System == MtSystem.Unknown && frame.Data is [_, var asked, var command, ..] && (asked & 0x1F) == (byte)pending.System && command == pending.Command)
                pending.Answer.TrySetException(new ZnpException(Error.Validation(DeviceProtocolsErrors.NotSupported, $"The firmware of the stick does not know the command {pending.System} 0x{command:X2}.")));
            return;
        }
        if (frame.Type != MtType.Event) return;
        lock (_gate)
        {
            foreach (var w in _waiters.Where(w => w.Matches(frame)).ToList()) w.Done(frame);
        }
        _events.Writer.TryWrite(frame);
    }

    private async Task TellAsync()
    {
        try
        {
            await foreach (var frame in _events.Reader.ReadAllAsync(_closing.Token).ConfigureAwait(false))
            {
                try { if (Handler is { } handler) await handler(frame).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { log.Debug($"Z-Stack: {frame} was not understood: {ex.Message}"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Ends everything that waits, and lets nothing more through.</summary>
    public void Fail(Error error)
    {
        lock (_gate)
        {
            IsOpen = false;
            _over ??= error;
            _pending?.Answer.TrySetException(new ZnpException(error));
            foreach (var w in _waiters.ToList()) w.Failed(new ZnpException(error));
        }
    }

    // ── Requests ────────────────────────────────────────────────────────────

    /// <summary>Sends a request and returns the data of its answer.</summary>
    /// <remarks>Once it was sent it is not cancelled any more: a late answer would be taken for the one to the next request.</remarks>
    public async Task<byte[]> RequestAsync(MtSystem system, byte command, byte[] data, CancellationToken ct, TimeSpan? timeout = null)
    {
        await _oneRequest.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = new Pending(system, command, new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_gate)
            {
                if (_over is { } over) throw new ZnpException(over);
                _pending = pending;
            }
            await WriteAsync(new MtFrame(MtType.Request, system, command, data)).ConfigureAwait(false);
            try { return await pending.Answer.Task.WaitAsync(timeout ?? timings.Request, CancellationToken.None).ConfigureAwait(false); }
            catch (TimeoutException) { throw new ZnpException(Error.Timeout(DeviceProtocolsErrors.Timeout, $"The stick did not answer {system} 0x{command:X2} in time.")); }
        }
        finally
        {
            lock (_gate) _pending = null;
            _oneRequest.Release();
        }
    }

    /// <summary>Sends a request whose answer starts with a status, and checks it: success is fine, and so is <paramref name="also"/>.</summary>
    public async Task<byte[]> CommandAsync(MtSystem system, byte command, byte[] data, CancellationToken ct, ZnpStatus? also = null, TimeSpan? timeout = null)
    {
        var answer = await RequestAsync(system, command, data, ct, timeout).ConfigureAwait(false);
        var status = (ZnpStatus)(answer.Length > 0 ? answer[0] : 0);
        return status == ZnpStatus.Success || status == also ? answer
            : throw new ZnpException(Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick refused {system} 0x{command:X2}: {Describe(status)}."));
    }

    /// <summary>"MacNoAcknowledge (0xE9)".</summary>
    public static string Describe(ZnpStatus status) => Enum.IsDefined(status) ? $"{status} (0x{(byte)status:X2})" : $"status 0x{(byte)status:X2}";

    /// <summary>Starts the firmware anew, and waits until it is there again.</summary>
    public async Task ResetAsync(CancellationToken ct)
    {
        using var back = WaitFor(f => f.Is(MtSystem.Sys, Mt.SysResetIndication));
        await _oneRequest.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_gate) if (_over is { } over) throw new ZnpException(over);
            await WriteAsync(new MtFrame(MtType.Event, MtSystem.Sys, Mt.SysReset, [1])).ConfigureAwait(false); // 1: the firmware only
            await back.WaitAsync(timings.Reset, "The stick did not start again.", ct).ConfigureAwait(false);
        }
        finally { _oneRequest.Release(); }
    }

    public async Task WriteAsync(MtFrame frame)
    {
        if (log.IsEnabled(LogLevel.Trace)) log.Trace($"Z-Stack: > {frame}");
        await WriteRawAsync(frame.ToBytes()).ConfigureAwait(false);
    }

    /// <summary>Writes bytes that are no frame, for the bootloader.</summary>
    public async Task WriteRawAsync(byte[] bytes)
    {
        try { await transport.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or TimeoutException or UnauthorizedAccessException)
        {
            throw new ZnpException(Error.Unavailable(DeviceProtocolsErrors.NotConnected, "Nothing can be sent to the stick.", ex.Message));
        }
    }

    // ── Waiting for something that the stick tells ──────────────────────────

    /// <summary>Starts to listen for an event. Do it before what brings it.</summary>
    public Waiter WaitFor(Func<MtFrame, bool> matches)
    {
        var w = new Waiter(this, matches);
        lock (_gate)
        {
            if (_over is { } over) w.Failed(new ZnpException(over));
            else _waiters.Add(w);
        }
        return w;
    }

    internal sealed class Waiter(Znp owner, Func<MtFrame, bool> matches) : IDisposable
    {
        private readonly TaskCompletionSource<MtFrame> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Matches(MtFrame frame)
        {
            // A frame that is too short is not the one.
            try { return matches(frame); }
            catch (Exception ex) when (ex is Core.ZigbeeFormatException or IndexOutOfRangeException or ArgumentOutOfRangeException) { return false; }
        }

        public void Done(MtFrame frame) => _done.TrySetResult(frame);

        public void Failed(ZnpException error)
        {
            _done.TrySetException(error);
            _ = _done.Task.Exception; // nobody may be waiting any more
        }

        public async Task<MtFrame> WaitAsync(TimeSpan timeout, string late, CancellationToken ct)
        {
            try { return await _done.Task.WaitAsync(timeout, ct).ConfigureAwait(false); }
            catch (TimeoutException) { throw new ZnpException(Error.Timeout(DeviceProtocolsErrors.Timeout, late)); }
        }

        public void Dispose() { lock (owner._gate) owner._waiters.Remove(this); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_closing.IsCancellationRequested) return;
        await _closing.CancelAsync().ConfigureAwait(false);
        Fail(Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The connection to the stick is closed."));
        await transport.DisposeAsync().ConfigureAwait(false);
        // A read of a serial port does not always end when the port is closed.
        try { await Task.WhenAll(_reading, _telling).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }
}
