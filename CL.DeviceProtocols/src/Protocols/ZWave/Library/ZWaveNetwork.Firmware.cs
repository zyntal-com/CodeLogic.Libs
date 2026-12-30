using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

// Firmware updates of the controller stick itself, and its bootloader.
public sealed partial class ZWaveNetwork
{
    private volatile bool _restartingController;
    private volatile bool _firmwareUpdateFailed;
    private bool _stuckReported;

    /// <summary>Replaces the serial port or TCP connection (tests).</summary>
    internal Func<IByteTransport>? TransportFactory { get; set; }

    /// <summary>Replaces the timeouts of the host (tests).</summary>
    internal ZWaveTimeouts? HostTimeouts { get; set; }

    /// <summary>What the stick runs: the Serial API, its bootloader (only a firmware can be flashed), or nothing known.</summary>
    public SerialMode Mode => _driver?.Mode ?? SerialMode.Unknown;

    // After a failed update the stick has no firmware: keep it reachable for the next try, whatever the configuration says.
    private BootloaderMode EffectiveBootloaderMode =>
        Config.BootloaderMode == BootloaderMode.Recover && _firmwareUpdateFailed ? BootloaderMode.Allow : Config.BootloaderMode;

    /// <summary>
    /// Updates the firmware of the controller stick from a file: a ZIP archive with one firmware file, or the firmware file
    /// itself (<c>.gbl</c> for 700/800-series sticks). See
    /// <see cref="UpdateControllerFirmwareAsync(ReadOnlyMemory{byte}, IProgress{ControllerFirmwareUpdateProgress}?, CancellationToken)"/>.
    /// </summary>
    /// <param name="fileName">The name of the file; its extension tells the format.</param>
    /// <param name="fileContent">The file.</param>
    /// <param name="progress">Told about every block.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    public Task<Result<ControllerFirmwareUpdateResult>> UpdateControllerFirmwareAsync(string fileName, byte[] fileContent,
        IProgress<ControllerFirmwareUpdateProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var firmware = FirmwareFile.Load(fileName, fileContent);
        return firmware.IsFailure
            ? Task.FromResult<Result<ControllerFirmwareUpdateResult>>(firmware.Error!)
            : UpdateControllerFirmwareAsync(firmware.Value!.Data, progress, cancellationToken);
    }

    /// <summary>
    /// Updates the firmware of the controller stick (see
    /// <see cref="ZWaveDriver.UpdateControllerFirmwareAsync(ReadOnlyMemory{byte}, IProgress{ControllerFirmwareUpdateProgress}?, CancellationToken)"/>)
    /// and connects again afterwards. Also works while the stick is connected in bootloader mode
    /// (<see cref="ZWaveOptions.BootloaderMode"/>). <see cref="StopAsync"/> waits for a running update.
    /// <para>
    /// <b>Use at your own risk:</b> the image must be made for exactly this stick. After a failed or cancelled update the
    /// stick usually stays in its bootloader (<see cref="Mode"/>); then start another update.
    /// </para>
    /// </summary>
    /// <param name="image">The image: the content of the .gbl file, or the extracted 500-series image.</param>
    /// <param name="progress">Told about every block.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    /// <returns>How the update ended. Errors are for updates that could not start, and for cancellation.</returns>
    public Task<Result<ControllerFirmwareUpdateResult>> UpdateControllerFirmwareAsync(ReadOnlyMemory<byte> image,
        IProgress<ControllerFirmwareUpdateProgress>? progress = null, CancellationToken cancellationToken = default) =>
        RestartControllerAsync(async driver =>
        {
            var r = await driver.UpdateControllerFirmwareAsync(image, progress, cancellationToken).ConfigureAwait(false);
            _firmwareUpdateFailed = driver.Mode is SerialMode.Bootloader or SerialMode.Unknown;
            return (r, r.IsSuccess && r.Value!.Success);
        }, cancellationToken);

    /// <summary>Restarts a 700/800-series stick into its bootloader (see <see cref="ZWaveDriver.EnterBootloaderAsync"/>).</summary>
    /// <param name="cancellationToken">Cancels waiting for a free controller.</param>
    public async Task<Result> EnterBootloaderAsync(CancellationToken cancellationToken = default)
    {
        var r = await RestartControllerAsync<bool>(async driver =>
        {
            var entered = await driver.EnterBootloaderAsync(cancellationToken).ConfigureAwait(false);
            return (entered.IsFailure ? entered.Error! : true, false);
        }, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>
    /// Runs the firmware from the bootloader (see <see cref="ZWaveDriver.LeaveBootloaderAsync"/>) and connects again.
    /// Returns what the stick runs now.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting for a free controller.</param>
    public Task<Result<SerialMode>> LeaveBootloaderAsync(CancellationToken cancellationToken = default) =>
        RestartControllerAsync(async driver =>
        {
            var r = await driver.LeaveBootloaderAsync(cancellationToken).ConfigureAwait(false);
            return (r, r.IsSuccess && r.Value == SerialMode.SerialApi);
        }, cancellationToken);

    /// <summary>
    /// Runs something that restarts the stick while the reconnect supervision keeps its hands off. When it asks for it, or
    /// nothing answers anymore, a new driver is connected: that loads the cache and starts the interviews as after a
    /// reconnect.
    /// </summary>
    private async Task<Result<T>> RestartControllerAsync<T>(Func<ZWaveDriver, Task<(Result<T> Result, bool Reconnect)>> work, CancellationToken cancellationToken)
    {
        if (_driver is not { } driver || _cts is not { } lifetime)
        {
            return _stuckReported
                ? Error.Unavailable(ZWaveErrors.StuckInBootloader, $"Z-Wave controller '{Name}' is stuck in its bootloader. Set bootloaderMode to 'allow' to flash a firmware.")
                : NotConnected();
        }
        CancellationToken stopping;
        try
        {
            stopping = lifetime.Token;
            if (!await _connectLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
                return Error.Conflict(DeviceProtocolsErrors.Busy, $"Z-Wave controller '{Name}' is connecting or being updated.");
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The operation was cancelled.");
        }

        _restartingController = true;
        try
        {
            (Result<T> Result, bool Reconnect) done;
            try
            {
                if (_driver != driver) return NotConnected();
                if (Config.UseCache && driver.Mode == SerialMode.SerialApi)
                {
                    var saved = await SaveCacheAsync(CancellationToken.None).ConfigureAwait(false);
                    if (saved.IsFailure) Log.Warning($"Z-Wave {Name}: {saved.Error!.Message}");
                }
                done = await work(driver).ConfigureAwait(false);
            }
            finally
            {
                _connectLock.Release();
            }
            var lost = driver.Mode == SerialMode.Unknown;
            if ((!done.Reconnect && !lost) || stopping.IsCancellationRequested) return done.Result;
            await DisconnectAsync(saveCache: false).ConfigureAwait(false);
            try
            {
                // When this fails, the supervision goes on trying.
                var connected = await ConnectAsync(stopping).ConfigureAwait(false);
                if (connected.IsFailure) Log.Warning($"Z-Wave {Name}: not connected again yet: {connected.Error!.Message}");
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { } // stopped meanwhile; the result counts
            return done.Result;
        }
        finally
        {
            _restartingController = false;
        }
    }

    private HealthStatus? ModeHealth(ZWaveDriver driver)
    {
        if (driver.IsControllerFirmwareUpdateInProgress) return HealthStatus.Degraded($"{Name}: the controller's firmware is being updated");
        return driver.Mode switch
        {
            SerialMode.Bootloader => HealthStatus.Unhealthy($"{Name}: the controller is in its bootloader; flash a firmware"),
            SerialMode.Cli => HealthStatus.Unhealthy($"{Name}: the module runs an end device firmware, not a controller"),
            _ => null,
        };
    }

    private void OnConnectedInOtherMode(ZWaveDriver driver)
    {
        var mode = driver.Mode;
        Log.Warning(mode == SerialMode.Bootloader
            ? $"Z-Wave {Name}: connected in bootloader mode; only a firmware can be flashed"
            : $"Z-Wave {Name}: the module runs an end device firmware, not a controller");
        Events?.Publish(new ZWaveControllerModeEvent(Name, mode, driver.Host.Bootloader?.Version));
    }

    // Reported once, not at every attempt to reconnect.
    private void ReportStuckInBootloader(Error error)
    {
        var stuck = error.Code == ZWaveErrors.StuckInBootloader;
        if (stuck && !_stuckReported)
        {
            Log.Warning($"Z-Wave {Name}: {error.Message}");
            Events?.Publish(new ZWaveControllerModeEvent(Name, SerialMode.Bootloader, null));
        }
        _stuckReported = stuck;
    }
}
