using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

/// <summary>
/// Talks the Serial API with one controller: listens on the transport, ACKs what it receives, and runs one command
/// at a time through ACK, response and callback.
/// </summary>
/// <remarks>
/// <para>
/// Three loops:
/// </para>
/// <list type="bullet">
///   <item><description><b>Read loop</b>: reads the transport, cuts frames (<see cref="SerialFrameParser"/>), hands
///     ACK/NAK/CAN to the command waiting for them, answers every data frame with ACK (or NAK for a bad checksum)
///     at once, and queues the frame for the dispatcher. It never runs handlers, so slow code can't delay an
///     ACK.</description></item>
///   <item><description><b>Dispatcher</b>: gives each frame to the first <see cref="MessageSubscription"/> that matches
///     (the running command's response or callback, or a waiter of the driver). Requests nobody waits for go to
///     <see cref="Unsolicited"/>; responses nobody waits for are dropped.</description></item>
///   <item><description><b>Command runner</b> (<see cref="ExecuteAsync"/>): one command on the wire at a time, with the
///     retry rules of zwave-js.</description></item>
/// </list>
/// <para>
/// Ported from zwave-js <c>SerialAPICommandMachine.ts</c>, <c>Driver.executeSerialAPICommand</c>,
/// <c>Driver.serialport_onData</c> and <c>Driver.drainSerialAPIQueue</c>.
/// </para>
/// </remarks>
public sealed partial class SerialApiHost : IAsyncDisposable
{
    private static readonly byte[] AckBytes = [(byte)SerialFrameHeader.Ack];
    private static readonly byte[] NakBytes = [(byte)SerialFrameHeader.Nak];
    private static readonly TimeSpan CanRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SendDataAbortAckTimeout = TimeSpan.FromMilliseconds(500);

    private readonly IByteTransport _transport;
    private readonly ILogger _log;
    private readonly SerialFrameParser _parser = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly Lock _gate = new();
    private readonly List<MessageSubscription> _subscriptions = [];
    private readonly Channel<SerialMessage> _unsolicited = Channel.CreateUnbounded<SerialMessage>();

    private Channel<SerialMessage> _incoming = Channel.CreateUnbounded<SerialMessage>();
    private TaskCompletionSource<SerialFrameKind>? _headerWaiter;
    private CancellationTokenSource? _lifetime;
    private Task _readLoop = Task.CompletedTask;
    private Task _dispatchLoop = Task.CompletedTask;
    private CancellationTokenSource? _currentCommand;
    private Error? _abortReason;
    private byte _lastCallbackId;
    private volatile bool _running;

    /// <summary>Creates a host for a transport. It does nothing until <see cref="StartAsync"/>.</summary>
    /// <param name="transport">The connection to the controller.</param>
    /// <param name="timeouts">Timeouts and attempts; zwave-js defaults when null.</param>
    /// <param name="logger">Logs frames at Trace and problems at Warning.</param>
    /// <param name="time">Clock for timeouts; <see cref="TimeProvider.System"/> when null.</param>
    public SerialApiHost(IByteTransport transport, ZWaveTimeouts? timeouts = null, ILogger? logger = null, TimeProvider? time = null)
    {
        _transport = transport;
        Timeouts = timeouts ?? new ZWaveTimeouts();
        _log = logger ?? NullLogger.Instance;
        Time = time ?? TimeProvider.System;
    }

    /// <summary>Timeouts and attempts in use.</summary>
    public ZWaveTimeouts Timeouts { get; }

    /// <summary>What is known about the controller; the start-up sequence fills it in.</summary>
    public SerialApiContext Context { get; } = new();

    /// <summary>The clock used for timeouts.</summary>
    public TimeProvider Time { get; }

    /// <summary>Whether the transport is open and the loops run.</summary>
    public bool IsRunning => _running;

    /// <summary>The transport's name, for logs.</summary>
    public string TransportName => _transport.Name;

    /// <summary>Requests from the controller that no subscription took: received commands, updates, unexpected callbacks.</summary>
    public ChannelReader<SerialMessage> Unsolicited => _unsolicited.Reader;

    /// <summary>Raised (on a pool thread) when the transport closes without <see cref="StopAsync"/>.</summary>
    public event Action<Error>? ConnectionLost;

    /// <summary>
    /// Every frame on the wire, one entry per frame (ACK/NAK/CAN, data frames, discarded bytes), decoded for reading.
    /// Raised on the read loop or the writer: keep handlers short. Frames are also logged at Trace level.
    /// </summary>
    public event Action<SerialTraceEntry>? FrameTraced;

    private void TraceFrame(TraceDirection direction, ReadOnlySpan<byte> bytes, bool discarded = false)
    {
        var handler = FrameTraced;
        var log = _log.IsEnabled(LogLevel.Trace);
        if (handler is null && !log) return;
        Trace(SerialTraceDecoder.Frame(direction, bytes, Time.GetUtcNow(), discarded));
    }

    private void Trace(SerialTraceEntry entry)
    {
        var handler = FrameTraced;
        if (_log.IsEnabled(LogLevel.Trace)) _log.Trace($"Z-Wave {entry}");
        if (handler is null) return;
        try
        {
            handler(entry);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Debug($"Z-Wave: a FrameTraced handler threw: {ex.Message}");
        }
    }

    /// <summary>
    /// Accept one ACK whose high nibble is corrupted. Set after a soft reset of 700/800-series controllers
    /// (SDK 7.19 and later); the parser clears it on the next ACK.
    /// </summary>
    public bool IgnoreAckHighNibble
    {
        get => _parser.IgnoreAckHighNibble;
        set => _parser.IgnoreAckHighNibble = value;
    }

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    /// <summary>Opens the transport and starts listening.</summary>
    public async Task<Result> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_running) return Result.Success();
        // After a lost connection the old loops are still set up: end them first (they wait on the old channel).
        await StopAsync().ConfigureAwait(false);
        var opened = await _transport.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (opened.IsFailure) return opened;

        _parser.Reset();
        _incoming = Channel.CreateUnbounded<SerialMessage>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _lifetime = new CancellationTokenSource();
        _running = true;
        var token = _lifetime.Token;
        _readLoop = Task.Run(() => ReadLoopAsync(token), CancellationToken.None);
        _dispatchLoop = Task.Run(() => DispatchLoopAsync(token), CancellationToken.None);
        _log.Info($"Z-Wave: listening on {_transport.Name}");
        return Result.Success();
    }

    /// <summary>Stops listening and closes the transport. A running command fails with <c>zwave.not_connected</c>.</summary>
    public async Task StopAsync()
    {
        var lifetime = _lifetime;
        if (lifetime is null) return;
        _lifetime = null;
        _running = false;
        AbortCurrentCommand(NotConnected());
        await lifetime.CancelAsync().ConfigureAwait(false);
        await _transport.CloseAsync().ConfigureAwait(false);
        _incoming.Writer.TryComplete();
        try { await Task.WhenAll(_readLoop, _dispatchLoop).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException) { }
        OnConnectionEnded();
        lifetime.Dispose();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _unsolicited.Writer.TryComplete();
    }

    // ── Commands ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Sends a command and waits for its ACK, response and callback, as the command expects. Commands run one at a
    /// time. CAN and a missing ACK are retried (<see cref="ZWaveTimeouts.ControllerAttempts"/>); NAK is not.
    /// A response or callback that reports failure is not an error here: check <see cref="SerialCommandResult.Status"/>.
    /// </summary>
    public async Task<Result<SerialCommandResult>> ExecuteAsync(SerialApiRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_running) return NotConnected();
        if (!Context.Supports(request.Function))
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"The controller does not support {request.Function}.");
        try
        {
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Cancelled();
        }

        try
        {
            request.CallbackId = request.NeedsCallbackId ? NextCallbackId() : (byte)0;
            var serialized = request.ToMessage(Context).Serialize();
            if (serialized.IsFailure) return serialized.Error!;
            var frame = serialized.Value!;

            for (var attempt = 1; ; attempt++)
            {
                if (NotInSerialApiMode() is { } wrongMode) return wrongMode;
                var result = await ExecuteOnceGuardedAsync(request, frame, cancellationToken).ConfigureAwait(false);
                if (result.IsFailure && attempt < Timeouts.ControllerAttempts)
                {
                    if (result.Error!.Code == ZWaveErrors.Can)
                    {
                        _log.Debug($"Z-Wave: {request} collided (CAN), attempt {attempt}; retrying");
                        if (!await DelayAsync(CanRetryDelay, cancellationToken).ConfigureAwait(false)) return Cancelled();
                        continue;
                    }
                    if (result.Error.Code == ZWaveErrors.AckTimeout)
                    {
                        _log.Debug($"Z-Wave: no ACK for {request}, attempt {attempt}; retrying");
                        continue;
                    }
                }
                return result;
            }
        }
        finally
        {
            _commandLock.Release();
        }
    }

    /// <summary>
    /// Ends the running command with <paramref name="reason"/>, for example when the controller restarted
    /// unexpectedly (<c>SerialApiStarted</c>). Does nothing when no command runs.
    /// </summary>
    public void AbortCurrentCommand(Error reason)
    {
        CancellationTokenSource? current;
        lock (_gate)
        {
            current = _currentCommand;
            if (current is null) return;
            _abortReason = reason;
        }
        try { current.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Receives every incoming frame that matches <paramref name="predicate"/> until the subscription is disposed.
    /// Subscribe before sending whatever triggers the frame.
    /// </summary>
    public MessageSubscription Subscribe(Func<SerialMessage, bool> predicate)
    {
        var sub = new MessageSubscription(this, predicate);
        lock (_gate) _subscriptions.Add(sub);
        return sub;
    }

    /// <summary>Waits for one frame that matches <paramref name="predicate"/>.</summary>
    public async Task<Result<SerialMessage>> WaitForMessageAsync(Func<SerialMessage, bool> predicate, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var sub = Subscribe(predicate);
        try
        {
            var msg = await sub.ReadAsync(timeout, cancellationToken).ConfigureAwait(false);
            return msg is null
                ? Error.Timeout(ZWaveErrors.ResponseTimeout, $"No matching message within {timeout.TotalMilliseconds:0} ms.")
                : msg;
        }
        catch (OperationCanceledException)
        {
            return Cancelled();
        }
    }

    internal void Unsubscribe(MessageSubscription subscription)
    {
        lock (_gate) _subscriptions.Remove(subscription);
    }

    private async Task<Result<SerialCommandResult>> ExecuteOnceGuardedAsync(SerialApiRequest request, byte[] frame, CancellationToken cancellationToken)
    {
        var lifetime = _lifetime;
        if (lifetime is null) return NotConnected();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        lock (_gate)
        {
            _currentCommand = cts;
            _abortReason = null;
        }
        try
        {
            return await ExecuteOnceAsync(request, frame, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Error? reason;
            lock (_gate) reason = _abortReason;
            if (reason is not null) return reason;
            return cancellationToken.IsCancellationRequested ? Cancelled() : NotConnected();
        }
        finally
        {
            lock (_gate)
            {
                _currentCommand = null;
                _abortReason = null;
            }
        }
    }

    private async Task<Result<SerialCommandResult>> ExecuteOnceAsync(SerialApiRequest request, byte[] frame, CancellationToken ct)
    {
        // Subscribe before writing: the answer can arrive before WriteAsync returns.
        using var sub = Subscribe(m => request.IsExpectedResponse(m) || request.IsExpectedCallback(m));

        if (request.ExpectsAck)
        {
            var acked = await SendFrameAwaitAckAsync(frame, Timeouts.Ack, ct).ConfigureAwait(false);
            if (acked.IsFailure) return acked.Error!;
        }
        else
        {
            var written = await WriteAsync(frame, ct).ConfigureAwait(false);
            if (written.IsFailure) return written.Error!;
        }

        if (!request.ExpectsResponse && !request.ExpectsCallback)
            return new SerialCommandResult(SerialCommandStatus.Ok, null, null);

        ISerialApiMessage? response = null;
        var responseTimedOut = false;
        Queue<SerialMessage> early = [];

        if (request.ExpectsResponse)
        {
            var timeout = request.ResponseTimeout ?? Timeouts.Response;
            var started = Time.GetTimestamp();
            while (response is null)
            {
                var remaining = timeout - Time.GetElapsedTime(started);
                var msg = remaining > TimeSpan.Zero ? await sub.ReadAsync(remaining, ct).ConfigureAwait(false) : null;
                if (msg is null)
                {
                    if (!request.IsSendData)
                        return Error.Timeout(ZWaveErrors.ResponseTimeout, $"The controller did not respond to {request} within {timeout.TotalMilliseconds:0} ms.");
                    // zwave-js: abort the transmission and wait for the callback, which will report failure.
                    _log.Warning($"Z-Wave: no response to {request}; aborting the transmission");
                    await AbortSendDataAsync(ct).ConfigureAwait(false);
                    responseTimedOut = true;
                    break;
                }
                if (!request.IsExpectedResponse(msg))
                {
                    early.Enqueue(msg); // a callback that overtook the response
                    continue;
                }
                var parsed = Parse(request, msg, isResponse: true);
                if (parsed.IsFailure) return parsed.Error!;
                response = parsed.Value!;
                if (response is ISuccessIndicator { IsOk: false })
                    return new SerialCommandResult(SerialCommandStatus.ResponseNok, response, null);
            }
        }

        if (!request.ExpectsCallback)
            return new SerialCommandResult(SerialCommandStatus.Ok, response, null);

        var callbackTimeout = request.CallbackTimeout ?? Timeouts.SendDataCallback;
        var callbackStarted = Time.GetTimestamp();
        var abortSent = !request.IsSendData || responseTimedOut; // the response timeout already sent the abort
        while (true)
        {
            SerialMessage? msg;
            if (!early.TryDequeue(out msg))
            {
                var elapsed = Time.GetElapsedTime(callbackStarted);
                var wait = callbackTimeout - elapsed;
                if (!abortSent) wait = TimeSpan.FromTicks(Math.Min(wait.Ticks, (Timeouts.SendDataAbort - elapsed).Ticks));
                msg = wait > TimeSpan.Zero ? await sub.ReadAsync(wait, ct).ConfigureAwait(false) : null;
                if (msg is null)
                {
                    if (!abortSent && Time.GetElapsedTime(callbackStarted) < callbackTimeout)
                    {
                        _log.Warning($"Z-Wave: no callback for {request} after {Timeouts.SendDataAbort.TotalSeconds:0} s; aborting the transmission");
                        await AbortSendDataAsync(ct).ConfigureAwait(false);
                        abortSent = true;
                        continue;
                    }
                    return responseTimedOut
                        ? Error.Timeout(ZWaveErrors.ResponseTimeout, $"The controller did not respond to {request}.")
                        : Error.Timeout(ZWaveErrors.CallbackTimeout, $"No callback for {request} within {callbackTimeout.TotalMilliseconds:0} ms.");
                }
            }
            if (!request.IsExpectedCallback(msg)) continue;

            var parsed = Parse(request, msg, isResponse: false);
            if (parsed.IsFailure) return parsed.Error!;
            var callback = parsed.Value!;
            if (callback is ISuccessIndicator { IsOk: false })
            {
                return responseTimedOut
                    ? Error.Timeout(ZWaveErrors.ResponseTimeout, $"The controller did not respond to {request}.")
                    : new SerialCommandResult(SerialCommandStatus.CallbackNok, response, callback);
            }
            if (callback is IMultiStageCallback { IsFinal: false })
            {
                callbackStarted = Time.GetTimestamp();
                continue;
            }
            return new SerialCommandResult(SerialCommandStatus.Ok, response, callback);
        }
    }

    private Result<ISerialApiMessage> Parse(SerialApiRequest request, SerialMessage message, bool isResponse)
    {
        try
        {
            return Result<ISerialApiMessage>.Success(isResponse ? request.ParseResponse(message, Context) : request.ParseCallback(message, Context));
        }
        catch (PayloadTooShortException ex)
        {
            return Error.Validation(DeviceProtocolsErrors.Invalid, $"Malformed {(isResponse ? "response" : "callback")} to {request}.", ex.Message);
        }
    }

    // zwave-js Driver.abortSendData: written directly, waits briefly for any header, result ignored.
    private async Task AbortSendDataAsync(CancellationToken ct)
    {
        var frame = SerialMessage.Request(FunctionType.SendDataAbort).Serialize().Value!;
        await SendFrameAwaitAckAsync(frame, SendDataAbortAckTimeout, ct).ConfigureAwait(false);
    }

    private async Task<Result> SendFrameAwaitAckAsync(byte[] frame, TimeSpan ackTimeout, CancellationToken ct)
    {
        var waiter = new TaskCompletionSource<SerialFrameKind>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _headerWaiter = waiter;
        try
        {
            var written = await WriteAsync(frame, ct).ConfigureAwait(false);
            if (written.IsFailure) return written;
            SerialFrameKind header;
            try
            {
                header = await waiter.Task.WaitAsync(ackTimeout, Time, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return Error.Timeout(ZWaveErrors.AckTimeout, $"The controller did not ACK within {ackTimeout.TotalMilliseconds:0} ms.");
            }
            return header switch
            {
                SerialFrameKind.Ack => Result.Success(),
                SerialFrameKind.Nak => Error.Unavailable(ZWaveErrors.Nak, "The controller rejected the frame (NAK)."),
                _ => Error.Unavailable(ZWaveErrors.Can, "The controller dropped the frame because it was sending itself (CAN)."),
            };
        }
        finally
        {
            lock (_gate)
            {
                if (_headerWaiter == waiter) _headerWaiter = null;
            }
        }
    }

    private byte NextCallbackId()
    {
        // 1..255, never 0 (zwave-js createWrappingCounter(0xff)).
        _lastCallbackId = (byte)(_lastCallbackId % 255 + 1);
        return _lastCallbackId;
    }

    // ── Loops ─────────────────────────────────────────────────────────────────

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[512];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await _transport.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0) break;
                var serialApi = RouteReceived(buffer.AsMemory(0, read));
                foreach (var frame in _parser.Push(serialApi.Span))
                    await HandleFrameAsync(frame, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.Error($"Z-Wave: the read loop on {_transport.Name} failed", ex);
        }

        if (!ct.IsCancellationRequested)
        {
            _running = false;
            OnConnectionEnded();
            var error = Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The connection to {_transport.Name} was lost.");
            _log.Warning($"Z-Wave: connection to {_transport.Name} lost");
            AbortCurrentCommand(error);
            var handler = ConnectionLost;
            if (handler is not null) _ = Task.Run(() => handler(error), CancellationToken.None);
        }
    }

    private async Task HandleFrameAsync(SerialFrame frame, CancellationToken ct)
    {
        TraceFrame(TraceDirection.In, frame.Bytes.Span, frame.Kind == SerialFrameKind.Discarded);
        switch (frame.Kind)
        {
            case SerialFrameKind.Ack:
            case SerialFrameKind.Nak:
            case SerialFrameKind.Can:
                TaskCompletionSource<SerialFrameKind>? waiter;
                lock (_gate)
                {
                    waiter = _headerWaiter;
                    _headerWaiter = null;
                }
                if (waiter is null) _log.Debug($"Z-Wave: unexpected {frame.Kind}");
                else waiter.TrySetResult(frame.Kind);
                break;

            case SerialFrameKind.Discarded:
                _log.Debug($"Z-Wave: discarded {frame.Bytes.Length} invalid byte(s): {Convert.ToHexString(frame.Bytes.Span)}");
                break;

            case SerialFrameKind.Data:
                var parsed = SerialMessage.Parse(frame.Bytes.Span);
                if (parsed.IsFailure)
                {
                    _log.Warning($"Z-Wave: invalid frame {Convert.ToHexString(frame.Bytes.Span)} ({parsed.Error!.Message}); sending NAK");
                    await WriteAsync(NakBytes, ct).ConfigureAwait(false);
                    break;
                }
                await WriteAsync(AckBytes, ct).ConfigureAwait(false);
                if (parsed.Value is { Type: MessageType.Request, Function: FunctionType.SerialApiStarted }) OnSerialApiStarted();
                _incoming.Writer.TryWrite(parsed.Value!);
                break;
        }
    }

    private async Task DispatchLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var message in _incoming.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                MessageSubscription? target = null;
                lock (_gate)
                {
                    foreach (var sub in _subscriptions)
                    {
                        bool matches;
                        try { matches = sub.Predicate(message); }
                        catch (Exception ex)
                        {
                            _log.Error("Z-Wave: a message predicate threw", ex);
                            matches = false;
                        }
                        if (matches)
                        {
                            target = sub;
                            break;
                        }
                    }
                }
                if (target?.TryDeliver(message) == true) continue;
                if (message.Type == MessageType.Response)
                {
                    _log.Debug($"Z-Wave: unexpected response {message}");
                    continue;
                }
                _unsolicited.Writer.TryWrite(message);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<Result> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct, string? text = null)
    {
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Cancelled();
        }
        try
        {
            if (text is null) TraceFrame(TraceDirection.Out, data.Span);
            else TraceText(TraceDirection.Out, Mode == SerialMode.Cli ? TraceKind.Cli : TraceKind.Bootloader, text, data.Span);
            await _transport.WriteAsync(data, ct).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or TimeoutException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"Could not write to {_transport.Name}.", ex.Message);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<bool> DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, Time, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private Error NotConnected() => Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The connection to {_transport.Name} is not open.");

    private static Error Cancelled() => Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The operation was cancelled.");
}
