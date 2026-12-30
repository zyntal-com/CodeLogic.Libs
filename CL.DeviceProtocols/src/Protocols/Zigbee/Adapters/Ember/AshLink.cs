using System.Diagnostics;
using System.Threading.Channels;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

/// <summary>
/// The line to a Silicon Labs stick: frames arrive in both directions once, and in the right order. Up to three are on their way at the same time; what is lost or
/// damaged is sent again.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/ember/uart/ash.ts</c>.</remarks>
internal sealed class AshLink(IByteTransport transport, ILogger log, EmberTimings timings) : IAsyncDisposable
{
    private const int Window = 3, MaxTimeouts = 6;
    private const byte StartedBySoftware = 11;

    private enum State { Closed, Resetting, Connected, Failed }

    private readonly Lock _gate = new();
    private readonly AshParser _parser = new();
    private readonly Channel<byte[]> _out = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly Queue<byte[]> _waiting = new();
    private readonly Queue<(int Number, byte[] Data, long SentAt)> _unconfirmed = new();
    private State _state;
    private TaskCompletionSource<string?>? _started; // null: it started; else why not
    private int _nextNumber, _confirmed, _expected, _timeouts;
    private bool _ackOwed, _rejecting;
    private TimeSpan _ackPeriod = timings.Ack;
    private Timer? _timer;
    private long _timerDue;
    private Task _reading = Task.CompletedTask, _writing = Task.CompletedTask;

    /// <summary>An EZSP frame came in. Raised by the loop that reads, one after the other.</summary>
    public event Action<byte[]>? Received;

    /// <summary>The line is broken for good, or the stick started again by itself. Raised once.</summary>
    public event Action<string>? Failed;

    /// <summary>Whether frames can be sent.</summary>
    public bool IsConnected { get { lock (_gate) return _state == State.Connected; } }

    /// <summary>Opens the port, and lets the firmware of the stick start again.</summary>
    public async Task<Result> ConnectAsync(CancellationToken ct)
    {
        if (!transport.IsOpen)
        {
            var opened = await transport.OpenAsync(ct).ConfigureAwait(false);
            if (opened.IsFailure) return opened;
        }
        lock (_gate)
        {
            if (_state != State.Closed) return Error.Conflict(DeviceProtocolsErrors.Busy, $"{transport.Name} is open already.");
            _state = State.Resetting;
            _timer = new Timer(_ => OnTimer());
        }
        _reading = Task.Run(ReadAsync, CancellationToken.None);
        _writing = Task.Run(WriteAsync, CancellationToken.None);
        for (var attempt = 1; attempt <= timings.ResetAttempts; attempt++)
        {
            TaskCompletionSource<string?> started;
            lock (_gate)
            {
                if (_state != State.Resetting) break;
                started = _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
                // Cancel ends whatever was on the line before.
                Write([AshFrame.Cancel, .. AshFrame.Encode(AshFrame.Reset, [])]);
            }
            try
            {
                var problem = await started.Task.WaitAsync(timings.Reset, ct).ConfigureAwait(false);
                return problem is null ? Result.Success() : Error.Unavailable(DeviceProtocolsErrors.Unreachable, problem);
            }
            catch (TimeoutException) { log.Debug($"Zigbee: {transport.Name} did not start again, attempt {attempt}"); }
        }
        return Error.Timeout(DeviceProtocolsErrors.Timeout, $"The stick on {transport.Name} does not answer.");
    }

    /// <summary>Sends an EZSP frame. It arrives, or the line fails.</summary>
    public Result Send(ReadOnlySpan<byte> data)
    {
        if (data.Length is < AshFrame.MinData or > AshFrame.MaxData) return Error.Validation(DeviceProtocolsErrors.Invalid, $"A frame of {data.Length} bytes does not fit.");
        var mixed = AshFrame.Mix(data);
        lock (_gate)
        {
            if (_state != State.Connected) return Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The stick is not connected.");
            _waiting.Enqueue(mixed);
            Pump();
        }
        return Result.Success();
    }

    // ── Out ─────────────────────────────────────────────────────────────────

    // All of these run under the lock; the bytes go out in the same order.
    private void Write(byte[] bytes) => _out.Writer.TryWrite(bytes);

    private void Pump()
    {
        while (_waiting.Count > 0 && _unconfirmed.Count < Window)
        {
            var data = _waiting.Dequeue();
            var number = _nextNumber;
            _nextNumber = number + 1 & 7;
            _unconfirmed.Enqueue((number, data, Stopwatch.GetTimestamp()));
            Write(AshFrame.Encode((byte)(number << 4 | _expected), data));
            _ackOwed = false; // it is in the data frame
            if (_unconfirmed.Count == 1) StartTimer();
        }
        if (!_ackOwed) return;
        _ackOwed = false;
        Write(AshFrame.Encode((byte)(AshFrame.Ack | _expected), []));
    }

    private void SendAgain()
    {
        if (_unconfirmed.Count == 0) return;
        Write([AshFrame.Cancel]);
        foreach (var (number, data, _) in _unconfirmed) Write(AshFrame.Encode((byte)(number << 4 | 0x08 | _expected), data));
        _ackOwed = false;
        StartTimer();
    }

    private void Reject()
    {
        if (_rejecting) return; // once is enough until the right frame comes
        _rejecting = true;
        _ackOwed = false;
        Write(AshFrame.Encode((byte)(AshFrame.Nak | _expected), []));
    }

    private void StartTimer()
    {
        _timerDue = Stopwatch.GetTimestamp() + (long)(_ackPeriod.TotalSeconds * Stopwatch.Frequency);
        _timer?.Change(_ackPeriod, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer()
    {
        lock (_gate)
        {
            if (_state != State.Connected || _unconfirmed.Count == 0) return;
            var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _timerDue);
            if (left > TimeSpan.FromMilliseconds(1)) // set again while it went off
            {
                _timer?.Change(left, Timeout.InfiniteTimeSpan);
                return;
            }
            if (++_timeouts < MaxTimeouts)
            {
                _ackPeriod = Limit(_ackPeriod * 2);
                SendAgain();
                return;
            }
        }
        Fail($"The stick on {transport.Name} does not answer any more.");
    }

    private TimeSpan Limit(TimeSpan period) => period < timings.AckMin ? timings.AckMin : period > timings.AckMax ? timings.AckMax : period;

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var bytes in _out.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false)) await transport.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException) { Fail($"Nothing can be sent to {transport.Name}: {ex.Message}"); }
    }

    // ── In ──────────────────────────────────────────────────────────────────

    private async Task ReadAsync()
    {
        var buffer = new byte[1024];
        while (true)
        {
            int count;
            try { count = await transport.ReadAsync(buffer, _stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or TimeoutException) { count = 0; }
            if (count == 0) break;
            for (var i = 0; i < count; i++)
            {
                if (_parser.Push(buffer[i], out var frame, out var bad)) Handle(frame);
                else if (bad is { } control) HandleDamaged(control);
            }
        }
        Fail($"The connection to {transport.Name} was closed.");
    }

    private void HandleDamaged(byte control)
    {
        lock (_gate)
        {
            if (_state != State.Connected) return;
            log.Debug($"Zigbee: a frame from {transport.Name} was damaged");
            if (control < 0x80) Reject();
        }
    }

    private void Handle(AshFrame frame)
    {
        byte[]? data = null;
        string? problem = null;
        lock (_gate)
        {
            if (_state == State.Resetting)
            {
                // Another reason than ours: it is from an earlier start, and the answer to the reset is still to come.
                if (frame.Type != AshFrameType.ResetAck || (frame.Data[0] == AshFrame.Version && frame.Data[1] != StartedBySoftware)) return;
                if (frame.Data[0] != AshFrame.Version)
                {
                    _started?.TrySetResult($"The stick speaks version {frame.Data[0]} of ASH, but only {AshFrame.Version} is known.");
                    return;
                }
                _state = State.Connected;
                _ackOwed = true;
                Pump();
                _started?.TrySetResult(null);
                return;
            }
            if (_state != State.Connected) return;
            var type = frame.Type;
            if (type is AshFrameType.Data or AshFrameType.Ack or AshFrameType.Nak && !Confirm(frame.AckNumber))
            {
                log.Debug($"Zigbee: {transport.Name} confirmed frame {frame.AckNumber}, which was not sent");
                type = AshFrameType.Invalid;
            }
            switch (type)
            {
                case AshFrameType.Data when frame.Number == _expected:
                    _expected = _expected + 1 & 7;
                    _rejecting = false;
                    _ackOwed = true;
                    data = AshFrame.Mix(frame.Data);
                    break;
                case AshFrameType.Data when frame.IsRepeated: // it was here already, and our answer got lost
                    _ackOwed = true;
                    break;
                case AshFrameType.Data:
                    Reject();
                    break;
                case AshFrameType.Nak:
                    SendAgain();
                    break;
                case AshFrameType.ResetAck:
                    problem = $"The stick on {transport.Name} started again by itself (reason {frame.Data[1]}).";
                    break;
                case AshFrameType.Error:
                    problem = $"The stick on {transport.Name} stopped with error 0x{frame.Data[1]:X2}.";
                    break;
                case AshFrameType.Invalid when frame.Control < 0x80:
                    Reject();
                    break;
            }
            if (problem is null) Pump();
        }
        if (problem is not null) Fail(problem);
        else if (data is not null) Received?.Invoke(data);
    }

    // Everything before the number arrived.
    private bool Confirm(int number)
    {
        var count = number - _confirmed & 7;
        if (count > _unconfirmed.Count) return false;
        if (count == 0) return true;
        var took = TimeSpan.Zero;
        for (var i = 0; i < count; i++) took = Stopwatch.GetElapsedTime(_unconfirmed.Dequeue().SentAt);
        _confirmed = number;
        if (_timeouts == 0) _ackPeriod = Limit((_ackPeriod * 7 + took * 4) / 8);
        _timeouts = 0;
        if (_unconfirmed.Count > 0) StartTimer();
        else _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return true;
    }

    // ── The end ─────────────────────────────────────────────────────────────

    /// <summary>Ends the line because of something that only the layer above knows.</summary>
    public void Fail(string reason)
    {
        lock (_gate)
        {
            if (_state is State.Failed or State.Closed) return;
            _state = State.Failed;
            _waiting.Clear();
            _unconfirmed.Clear();
            _started?.TrySetResult(reason);
        }
        if (!_stop.IsCancellationRequested) Failed?.Invoke(reason);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        Fail("It was closed.");
        await transport.DisposeAsync().ConfigureAwait(false);
        try { await Task.WhenAll(_reading, _writing).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { } // a port that hangs must not hold up the rest
        if (_timer is { } timer) await timer.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }
}
