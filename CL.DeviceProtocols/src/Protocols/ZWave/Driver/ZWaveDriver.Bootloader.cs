using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Serial API, bootloader and end device command line (zwave-js Driver.ts: detectMode, enterBootloader, leaveBootloader,
// ensureSerialAPI, ensureCLIReady and the bootloader part of start).
public sealed partial class ZWaveDriver
{
    // The controller did not come back after a restart.
    private volatile bool _applicationLost;
    private bool _restoreLongNodeIds;
    private SerialMode _reportedMode = SerialMode.SerialApi;

    /// <summary>
    /// What the module runs now. <see cref="SerialMode.Unknown"/> when the connection is closed or the controller did not
    /// come back after a restart. In the other modes than <see cref="SerialMode.SerialApi"/> commands fail with
    /// <c>zwave.wrong_mode</c>.
    /// </summary>
    public SerialMode Mode
    {
        get
        {
            if (!Host.IsRunning) return SerialMode.Unknown;
            if (Host.Mode == SerialMode.Bootloader || Host.Bootloader is not null) return SerialMode.Bootloader;
            if (Host.Cli is not null) return SerialMode.Cli;
            return _applicationLost || Host.Mode == SerialMode.Unknown ? SerialMode.Unknown : SerialMode.SerialApi;
        }
    }

    /// <summary>The controller entered or left its bootloader, or did not come back after a restart.</summary>
    public event Action<SerialMode>? ModeChanged;

    private void ReportMode()
    {
        var mode = Mode;
        if (mode == _reportedMode) return;
        _reportedMode = mode;
        RaiseSafely(() => ModeChanged?.Invoke(mode), nameof(ModeChanged));
    }

    // A handler that throws must not end a firmware upload.
    private void RaiseSafely(Action raise, string what)
    {
        try
        {
            raise();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Z-Wave: a {what} handler threw", ex);
        }
    }

    /// <summary>
    /// Restarts a 700/800-series controller into its bootloader (or an end device whose command line has a
    /// <c>bootloader</c> command). No node can be reached until <see cref="LeaveBootloaderAsync"/>. Firmware updates do
    /// this on their own.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting for a free controller; once the restart was requested, it is completed.</param>
    public async Task<Result> EnterBootloaderAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return Cancelled();
        if (IsControllerFirmwareUpdateInProgress) return ControllerUpdateBusy();
        if (Mode == SerialMode.SerialApi && !UsesBootloaderForUpdates)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, "Only 700/800-series controllers have a bootloader that can be entered.");
        var r = await RunNvmExclusiveAsync<bool>(async _ =>
        {
            var entered = await EnterBootloaderCoreAsync().ConfigureAwait(false);
            if (entered.IsFailure)
            {
                await RecoverFromFailedEnterAsync().ConfigureAwait(false);
                return entered.Error!;
            }
            return true;
        }, cancellationToken).ConfigureAwait(false);
        ReportMode();
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>
    /// Runs the application from the bootloader, waits until it answers and reads the controller again. Returns what
    /// answers now: <see cref="SerialMode.Bootloader"/> when there is no working firmware,
    /// <see cref="SerialMode.Unknown"/> when nothing answers.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting for a free controller; once the application was started, this waits for it.</param>
    public async Task<Result<SerialMode>> LeaveBootloaderAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return Cancelled();
        if (IsControllerFirmwareUpdateInProgress) return ControllerUpdateBusy();
        if (Host.Bootloader is null) return Error.Conflict(ZWaveErrors.WrongMode, "The controller is not in its bootloader.");
        var r = await RunNvmExclusiveAsync<SerialMode>(async _ =>
        {
            var mode = await LeaveBootloaderCoreAsync(CancellationToken.None).ConfigureAwait(false);
            if (mode != SerialMode.SerialApi) return mode;
            var ready = await ReadControllerAfterRestartAsync(CancellationToken.None).ConfigureAwait(false);
            return ready.IsFailure ? ready.Error! : mode;
        }, cancellationToken).ConfigureAwait(false);
        ReportMode();
        return r;
    }

    // ── Start-up ────────────────────────────────────────────────────────────

    /// <summary>
    /// Finds out what the module runs, and starts the application when it is in its bootloader, as
    /// <see cref="ZWaveDriverOptions.BootloaderMode"/> says.
    /// </summary>
    private async Task<Result<SerialMode>> DetectAndRecoverAsync(CancellationToken ct)
    {
        try
        {
            _applicationLost = false;
            var mode = await DetectModeAsync(ct).ConfigureAwait(false);
            if (mode == SerialMode.Bootloader && Options.BootloaderMode != BootloaderMode.Stay)
            {
                _log.Warning("Z-Wave: the controller is in its bootloader, attempting to recover...");
                mode = await LeaveBootloaderCoreAsync(ct).ConfigureAwait(false);
                if (mode == SerialMode.Bootloader && Options.BootloaderMode == BootloaderMode.Recover)
                    return Error.Unavailable(ZWaveErrors.StuckInBootloader,
                        "The controller stays in its bootloader: it has no working firmware. Allow bootloader mode to flash one.");
                if (mode == SerialMode.Unknown)
                    return Error.Unavailable(ZWaveErrors.ControllerRestartFailed, "The controller did not answer after leaving its bootloader.");
            }
            if (mode == SerialMode.Bootloader) _log.Warning("Z-Wave: staying in bootloader mode; only a firmware can be uploaded");
            _reportedMode = mode;
            return mode;
        }
        catch (OperationCanceledException)
        {
            return Cancelled();
        }
    }

    private async Task<SerialMode> DetectModeAsync(CancellationToken ct)
    {
        var t = Host.Timeouts.Bootloader;
        Host.BeginModeDetection();
        // The NAK that resets the communication with the Serial API also makes a bootloader print its menu. A command line
        // answers it with a NAK, and a line break with its prompt.
        if (await Host.SendNakAwaitNakAsync(t.DetectNak, ct).ConfigureAwait(false))
            await Host.WriteTextAsync("\n", ct).ConfigureAwait(false);
        // A prompt or a menu can also show up without that, e.g. when the module just started.
        var mode = await WaitForOtherApplicationAsync(t.Detect, ct).ConfigureAwait(false);
        // Something that looks like a menu or a prompt began, but its end is missing.
        if (mode == SerialMode.Unknown && Host.Mode is SerialMode.Bootloader or SerialMode.Cli)
        {
            // Without a menu, the bootloader may still wait for the data of an upload that was never finished.
            if (Host.Mode == SerialMode.Bootloader)
                await Host.WriteRawAsync(new[] { (byte)XModemByte.Can }, "cancel", ct).ConfigureAwait(false);
            mode = await WaitForOtherApplicationAsync(t.PartialOutput + t.Detect, ct).ConfigureAwait(false);
        }
        if (mode == SerialMode.Unknown)
        {
            Host.AssumeSerialApi();
            return SerialMode.SerialApi;
        }
        if (mode == SerialMode.Cli) await EnsureCliReadyAsync(ct).ConfigureAwait(false);
        return mode;
    }

    // A Serial API that happens to start now does not end the wait: it is what is assumed anyway.
    private async Task<SerialMode> WaitForOtherApplicationAsync(TimeSpan timeout, CancellationToken ct)
    {
        var mode = await Host.WaitForModeAsync(timeout, ct: ct).ConfigureAwait(false);
        return mode == SerialMode.SerialApi ? SerialMode.Unknown : mode;
    }

    private async Task EnsureCliReadyAsync(CancellationToken ct)
    {
        // After booting, the command line can take a while to answer commands.
        var t = Host.Timeouts.Bootloader;
        await Task.Delay(t.CliReady, Host.Time, ct).ConfigureAwait(false);
        for (var attempt = 1; Host.Cli is { } cli; attempt++)
        {
            if (await cli.DetectCommandsAsync(ct).ConfigureAwait(false)) return;
            if (attempt == 3) break;
            await Task.Delay(t.CliRetry, Host.Time, ct).ConfigureAwait(false);
        }
        _log.Warning("Z-Wave: the command line of the module did not list its commands");
    }

    // ── Entering and leaving ────────────────────────────────────────────────

    private async Task<Result> EnterBootloaderCoreAsync()
    {
        if (Host.Bootloader is not null) return Result.Success();
        _log.Info("Z-Wave: entering the bootloader...");
        if (Host.Cli is { } cli)
        {
            var restarted = await cli.ExecuteCommandAsync("bootloader").ConfigureAwait(false);
            if (restarted.IsFailure) return restarted.Error!;
            Host.EndCliMode();
        }
        else
        {
            _restoreLongNodeIds = Host.Context.NodeIdType == NodeIdType.Long;
            var sent = await Host.SendEnterBootloaderAsync(CancellationToken.None).ConfigureAwait(false);
            if (sent.IsFailure) return sent;
        }

        var timeout = Host.Timeouts.Bootloader.Enter;
        var mode = await Host.WaitForModeAsync(timeout, SerialMode.Bootloader).ConfigureAwait(false);
        if (mode != SerialMode.Bootloader && !Host.IsRunning && await ReopenPortAsync(CancellationToken.None).ConfigureAwait(false))
        {
            // The port was gone while the module restarted, so the menu may have been missed: any byte prints it again.
            mode = await Host.WaitForModeAsync(Host.Timeouts.Bootloader.Detect, SerialMode.Bootloader).ConfigureAwait(false);
            if (mode != SerialMode.Bootloader)
            {
                await Host.SendNakAwaitNakAsync(TimeSpan.FromMilliseconds(1), CancellationToken.None).ConfigureAwait(false);
                mode = await Host.WaitForModeAsync(timeout, SerialMode.Bootloader).ConfigureAwait(false);
            }
        }
        return mode == SerialMode.Bootloader
            ? Result.Success()
            : Error.Timeout(ZWaveErrors.BootloaderTimeout, "The controller did not show its bootloader menu.");
    }

    // The menu did not show up. Most likely the application still runs, or runs again.
    private async Task RecoverFromFailedEnterAsync()
    {
        if (Host.Bootloader is not null || Host.Cli is not null) return;
        if (Host.IsRunning) Host.BeginModeDetection();
        var mode = await PollSerialApiAsync(CancellationToken.None).ConfigureAwait(false);
        _applicationLost = mode == SerialMode.Unknown;
        if (mode != SerialMode.SerialApi) return;
        Host.AssumeSerialApi();
        await ReadControllerAfterRestartAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the application and waits for it. Returns what answers: the Serial API, a command line, the bootloader again
    /// (the application is broken), or nothing.
    /// </summary>
    private async Task<SerialMode> LeaveBootloaderCoreAsync(CancellationToken ct)
    {
        if (Host.Bootloader is not { } bootloader) return Mode;
        _log.Info("Z-Wave: leaving the bootloader...");
        // This may be another firmware than before.
        Host.Context.SupportedFunctions = null;
        Host.Context.SdkVersion = null;
        Host.Context.NodeIdType = NodeIdType.Short;
        Context.NodeIdType = NodeIdType.Short;

        var run = await bootloader.RunApplicationAsync(ct).ConfigureAwait(false);
        if (run.IsFailure && Host.Bootloader is not null) return SerialMode.Bootloader; // the menu has no "run"
        var mode = await Host.WaitForModeAsync(Host.Timeouts.Bootloader.RunApplication, ct: ct).ConfigureAwait(false);
        if (mode == SerialMode.Unknown) mode = await EnsureSerialApiAsync(ct).ConfigureAwait(false);
        if (mode == SerialMode.Cli) await EnsureCliReadyAsync(ct).ConfigureAwait(false);
        _applicationLost = mode == SerialMode.Unknown;
        if (_applicationLost) _log.Error("Z-Wave: the controller does not answer after leaving its bootloader");
        return mode;
    }

    /// <summary>Waits longer for the application, opens the port again if it is gone, and polls (zwave-js <c>ensureSerialAPI</c>).</summary>
    private async Task<SerialMode> EnsureSerialApiAsync(CancellationToken ct)
    {
        if (!Host.IsRunning && !await ReopenPortAsync(ct).ConfigureAwait(false)) return SerialMode.Unknown;
        var mode = await Host.WaitForModeAsync(Host.Timeouts.SerialApiStarted, ct: ct).ConfigureAwait(false);
        if (mode != SerialMode.Unknown) return mode;
        _log.Info("Z-Wave: the controller did not report that it started, checking if it responds...");
        mode = await PollSerialApiAsync(ct).ConfigureAwait(false);
        foreach (var delay in Host.Timeouts.Bootloader.PollDelays)
        {
            if (mode != SerialMode.Unknown) break;
            mode = await Host.WaitForModeAsync(delay, ct: ct).ConfigureAwait(false);
            if (mode == SerialMode.Unknown) mode = await PollSerialApiAsync(ct).ConfigureAwait(false);
        }
        return mode;
    }

    private async Task<SerialMode> PollSerialApiAsync(CancellationToken ct)
    {
        var version = await Host.SendAsync(new GetControllerVersionRequest(), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return version.IsSuccess ? SerialMode.SerialApi : Host.DetectedMode;
    }

    private async Task<bool> ReopenPortAsync(CancellationToken ct)
    {
        var t = Host.Timeouts.Bootloader;
        for (var attempt = 1; attempt <= t.ReopenAttempts; attempt++)
        {
            if ((await Host.StartAsync(ct).ConfigureAwait(false)).IsSuccess) return true;
            if (attempt < t.ReopenAttempts) await Task.Delay(t.ReopenPort, Host.Time, ct).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>
    /// Reads the controller after its application started. The network did not change, so known nodes keep what is known
    /// about them.
    /// </summary>
    private async Task<Result> ReadControllerAfterRestartAsync(CancellationToken ct)
    {
        _applicationLost = true; // until it answered
        if (_restoreLongNodeIds && !await TrySetNodeIdTypeAsync(NodeIdType.Long, ct).ConfigureAwait(false))
            _log.Warning("Z-Wave: could not switch back to 16-bit node IDs after the restart");
        _restoreLongNodeIds = false;

        var id = await ControllerIdentity.QueryAsync(Host, ct).ConfigureAwait(false);
        if (id.IsFailure) return id.Error!;
        Identity = id.Value!;
        _applicationLost = false;
        if (_receiveLoop is null)
        {
            Start(Identity.HomeId, Identity.OwnNodeId);
        }
        else
        {
            Context.HomeId = Identity.HomeId;
            Context.OwnNodeId = Identity.OwnNodeId;
            Context.NodeIdType = Host.Context.NodeIdType;
            if (Context.SecurityManagerS0 is { } s0) s0.OwnNodeId = Identity.OwnNodeId;
        }
        var current = Identity.AllNodeIds.ToHashSet();
        foreach (var gone in _nodes.Keys.Where(n => !current.Contains(n)).ToList()) RemoveNode(gone);
        foreach (var n in current) GetOrAddNode(n);
        await ConfigureControllerAsync(ct).ConfigureAwait(false);
        return Result.Success();
    }
}
