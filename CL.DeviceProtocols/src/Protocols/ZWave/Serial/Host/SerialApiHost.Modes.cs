using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

// The bootloader and the end device command line on the same port. A host reads the Serial API unless BeginModeDetection
// was called; then the next bytes decide (zwave-js ZWaveSerialParser + SerialModeSwitch, Driver.serialport_onBootloaderData,
// serialport_onCLIData).
public sealed partial class SerialApiHost
{
    private readonly Lock _modeLock = new();
    private readonly SerialModeDetector _detector = new();
    private readonly BootloaderParser _bootloaderParser = new();
    private readonly CliParser _cliParser = new();
    private readonly List<ChunkQueue<BootloaderChunk>> _bootloaderQueues = [];
    private readonly List<ChunkQueue<CliChunk>> _cliQueues = [];
    private SerialMode _mode = SerialMode.SerialApi;
    private GeckoBootloader? _bootloader;
    private EndDeviceCli? _cli;
    private bool _serialApiStarted;
    private bool _dropPartialFrame;
    private TaskCompletionSource _modeSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ITimer? _flushTimer;
    private long _lastOutput;

    /// <summary>
    /// Whose output the received bytes are read as. <see cref="SerialMode.Unknown"/> while the next bytes decide that.
    /// </summary>
    public SerialMode Mode
    {
        get { lock (_modeLock) return _mode; }
    }

    /// <summary>The bootloader while the module shows its menu, else null.</summary>
    public GeckoBootloader? Bootloader
    {
        get { lock (_modeLock) return _bootloader; }
    }

    /// <summary>The command line while the module runs an end device firmware, else null.</summary>
    public EndDeviceCli? Cli
    {
        get { lock (_modeLock) return _cli; }
    }

    /// <summary>What was found since <see cref="BeginModeDetection"/>: a menu, a prompt or a started Serial API.</summary>
    internal SerialMode DetectedMode
    {
        get
        {
            lock (_modeLock)
                return _bootloader is not null ? SerialMode.Bootloader : _cli is not null ? SerialMode.Cli : _serialApiStarted ? SerialMode.SerialApi : SerialMode.Unknown;
        }
    }

    /// <summary>Forgets what is on the other side; the next bytes decide it.</summary>
    internal void BeginModeDetection() => SwitchMode(SerialMode.Unknown);

    /// <summary>Reads the Serial API again when neither a menu nor a prompt was found, whatever the bytes so far looked like.</summary>
    internal void AssumeSerialApi()
    {
        lock (_modeLock)
        {
            if (_bootloader is null && _cli is null) SwitchMode(SerialMode.SerialApi);
        }
    }

    /// <summary>After the command line was told to restart into the bootloader, unless the menu is here already.</summary>
    internal void EndCliMode()
    {
        lock (_modeLock)
        {
            if (_mode == SerialMode.Cli) BeginModeDetection();
        }
    }

    private void SwitchMode(SerialMode mode)
    {
        lock (_modeLock)
        {
            _mode = mode;
            _bootloader = null;
            _cli = null;
            _serialApiStarted = false;
            _dropPartialFrame = true;
            _detector.Reset();
            _bootloaderParser.Reset();
            _cliParser.Reset();
        }
    }

    /// <summary>
    /// Waits until <see cref="DetectedMode"/> is known (or is <paramref name="wanted"/>). Returns it, or Unknown after the
    /// timeout and when the connection breaks.
    /// </summary>
    internal async Task<SerialMode> WaitForModeAsync(TimeSpan timeout, SerialMode? wanted = null, CancellationToken ct = default)
    {
        var started = Time.GetTimestamp();
        while (true)
        {
            Task signal;
            lock (_modeLock)
            {
                var mode = DetectedMode;
                if (mode != SerialMode.Unknown && (wanted is null || mode == wanted)) return mode;
                signal = _modeSignal.Task;
            }
            var remaining = timeout - Time.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero || !_running) return SerialMode.Unknown;
            try { await signal.WaitAsync(remaining, Time, ct).ConfigureAwait(false); }
            catch (TimeoutException) { return SerialMode.Unknown; }
        }
    }

    internal ChunkQueue<BootloaderChunk> SubscribeBootloader() => Subscribe(_bootloaderQueues);

    internal ChunkQueue<CliChunk> SubscribeCli() => Subscribe(_cliQueues);

    private ChunkQueue<T> Subscribe<T>(List<ChunkQueue<T>> queues) where T : class
    {
        var queue = new ChunkQueue<T>(Time, q => { lock (_modeLock) queues.Remove(q); });
        lock (_modeLock)
        {
            if (_running) queues.Add(queue);
            else queue.Close();
        }
        return queue;
    }

    /// <summary>Sends a NAK and returns whether a NAK came back, as a command line does (zwave-js <c>detectMode</c>).</summary>
    internal async Task<bool> SendNakAwaitNakAsync(TimeSpan timeout, CancellationToken ct) =>
        (await SendFrameAwaitAckAsync(NakBytes, timeout, ct).ConfigureAwait(false)).Error?.Code == ZWaveErrors.Nak;

    /// <summary>
    /// Sends EnterBootloader and reads everything that follows as bootloader output. The parsers change in the middle of
    /// the command, so its ACK is not awaited (zwave-js <c>enterBootloaderFromSerialAPI</c>).
    /// </summary>
    internal async Task<Result> SendEnterBootloaderAsync(CancellationToken ct)
    {
        try { await _commandLock.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return Cancelled(); }
        try
        {
            if (!_running) return NotConnected();
            SwitchMode(SerialMode.Bootloader);
            var written = await WriteAsync(SerialMessage.Request(FunctionType.EnterBootloader).Serialize().Value!, CancellationToken.None).ConfigureAwait(false);
            if (written.IsFailure) SwitchMode(SerialMode.SerialApi);
            return written;
        }
        finally
        {
            _commandLock.Release();
        }
    }

    /// <summary>Writes ASCII text to the bootloader or command line.</summary>
    internal Task<Result> WriteTextAsync(string text, CancellationToken ct) => WriteRawAsync(Encoding.ASCII.GetBytes(text), text.Trim(), ct);

    /// <summary>Writes bytes that are not a Serial API frame.</summary>
    internal async Task<Result> WriteRawAsync(ReadOnlyMemory<byte> data, string summary, CancellationToken ct)
    {
        if (!_running) return NotConnected();
        return await WriteAsync(data, ct, summary).ConfigureAwait(false);
    }

    private Error? NotInSerialApiMode() => DetectedMode switch
    {
        SerialMode.Bootloader => Error.Conflict(ZWaveErrors.WrongMode, "The controller is in its bootloader; it only takes a firmware upload."),
        SerialMode.Cli => Error.Conflict(ZWaveErrors.WrongMode, "The Z-Wave module runs an end device firmware, not a controller."),
        _ when Mode == SerialMode.Bootloader => Error.Conflict(ZWaveErrors.WrongMode, "The controller is entering its bootloader."),
        _ => null,
    };

    // ── Receiving ─────────────────────────────────────────────────────────────

    // Returns the bytes for the Serial API parser.
    private ReadOnlyMemory<byte> RouteReceived(ReadOnlyMemory<byte> data)
    {
        lock (_modeLock)
        {
            if (_dropPartialFrame)
            {
                _dropPartialFrame = false;
                _parser.Reset();
            }
            if (_mode == SerialMode.SerialApi) return data;
            if (_mode == SerialMode.Unknown)
            {
                (_mode, data) = _detector.Inspect(data);
                if (_mode is SerialMode.Unknown or SerialMode.SerialApi) return data;
            }
            // The menu can arrive before the answer to the command that restarts into the bootloader was handled.
            if (_mode == SerialMode.Cli && data.Span.IndexOf(Encoding.ASCII.GetBytes(BootloaderParser.MenuPreamble)) >= 0) SwitchMode(SerialMode.Bootloader);

            var partial = false;
            if (_mode == SerialMode.Bootloader)
            {
                foreach (var chunk in _bootloaderParser.Push(data.Span)) OnBootloaderChunk(chunk);
                partial = _bootloaderParser.HasPartialOutput;
            }
            else
            {
                foreach (var chunk in _cliParser.Push(data.Span)) OnCliChunk(chunk);
                partial = _cliParser.HasPartialOutput;
            }
            _lastOutput = Time.GetTimestamp();
            if (partial)
            {
                _flushTimer ??= Time.CreateTimer(_ => FlushPartialOutput(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _flushTimer.Change(Timeouts.Bootloader.PartialOutput, Timeout.InfiniteTimeSpan);
            }
            return ReadOnlyMemory<byte>.Empty;
        }
    }

    private void FlushPartialOutput()
    {
        lock (_modeLock)
        {
            // More arrived while the timer fired: it was started again.
            if (Time.GetElapsedTime(_lastOutput) < Timeouts.Bootloader.PartialOutput * 0.9) return;
            if (_mode == SerialMode.Bootloader) foreach (var chunk in _bootloaderParser.Flush()) OnBootloaderChunk(chunk);
            else if (_mode == SerialMode.Cli) foreach (var chunk in _cliParser.Flush()) OnCliChunk(chunk);
        }
    }

    private void OnBootloaderChunk(BootloaderChunk chunk)
    {
        TraceText(TraceDirection.In, TraceKind.Bootloader, chunk switch
        {
            BootloaderFlowChunk f => f.Command.ToString().ToUpperInvariant(),
            BootloaderMenuChunk m => $"menu, version {m.Version}",
            BootloaderMessageChunk m => m.Text,
            BootloaderErrorChunk e => e.Error,
            _ => "",
        });
        if (chunk is BootloaderErrorChunk error) _log.Warning($"Z-Wave: {error.Error} {error.Raw}");
        if (_bootloader is null && chunk is BootloaderMenuChunk menu)
        {
            _log.Info($"Z-Wave: the controller is in its bootloader, version {menu.Version}");
            _bootloader = new GeckoBootloader(this, _log, menu.Version, menu.Options);
            SignalMode();
        }
        foreach (var queue in _bootloaderQueues) queue.Add(chunk);
    }

    private void OnCliChunk(CliChunk chunk)
    {
        TraceText(TraceDirection.In, TraceKind.Cli, chunk switch
        {
            CliFlowChunk f => f.Command.ToString().ToUpperInvariant(),
            CliMessageChunk m => m.Text,
            _ => ">",
        });
        if (_cli is null && chunk is CliPromptChunk)
        {
            _log.Info("Z-Wave: the module runs an end device firmware with a command line");
            _cli = new EndDeviceCli(this);
            SignalMode();
        }
        foreach (var queue in _cliQueues) queue.Add(chunk);
    }

    private void OnSerialApiStarted()
    {
        lock (_modeLock)
        {
            _serialApiStarted = true;
            SignalMode();
        }
    }

    // Everybody who waits for the bootloader stops when the connection ends.
    private void OnConnectionEnded()
    {
        lock (_modeLock)
        {
            foreach (var queue in _bootloaderQueues) queue.Close();
            foreach (var queue in _cliQueues) queue.Close();
            _flushTimer?.Dispose();
            _flushTimer = null;
            // A module in another mode may be in any mode when the port is opened again.
            if (_mode != SerialMode.SerialApi) BeginModeDetection();
            SignalMode();
        }
    }

    private void SignalMode()
    {
        var signal = _modeSignal;
        _modeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.TrySetResult();
    }

    private void TraceText(TraceDirection direction, TraceKind kind, string text, ReadOnlySpan<byte> bytes = default)
    {
        if (FrameTraced is null && !_log.IsEnabled(LogLevel.Trace)) return;
        Trace(SerialTraceDecoder.Text(direction, kind, text, Time.GetUtcNow(), bytes));
    }
}
