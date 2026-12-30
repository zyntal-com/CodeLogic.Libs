using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>How a firmware update of the controller ended.</summary>
/// <remarks>zwave-js <c>OTWFirmwareUpdateStatus</c>, with more cases for what zwave-js throws.</remarks>
public enum ControllerFirmwareUpdateStatus
{
    /// <summary>The controller runs the new firmware (or stays in its bootloader because the options say so).</summary>
    Ok,

    /// <summary>The bootloader did not answer in time.</summary>
    Timeout,

    /// <summary>One block was rejected or not answered too often.</summary>
    RetryLimitReached,

    /// <summary>The controller rejected the image or aborted the transfer.</summary>
    Aborted,

    /// <summary>The caller cancelled the update.</summary>
    Cancelled,

    /// <summary>The connection to the controller broke.</summary>
    ConnectionLost,

    /// <summary>The controller did not enter its bootloader. Its firmware was not touched.</summary>
    BootloaderNotEntered,

    /// <summary>The image was accepted, but the controller did not start it.</summary>
    ApplicationNotStarted,

    /// <summary>Another error; see the message.</summary>
    Failed,
}

/// <summary>Progress of a firmware update of the controller.</summary>
/// <remarks>zwave-js <c>OTWFirmwareUpdateProgress</c>.</remarks>
/// <param name="SentFragments">Blocks the controller accepted. Starts again when the upload is started again.</param>
/// <param name="TotalFragments">Number of blocks.</param>
/// <param name="Progress">In %, two decimals.</param>
public sealed record ControllerFirmwareUpdateProgress(int SentFragments, int TotalFragments, double Progress);

/// <summary>The outcome of a firmware update of the controller.</summary>
/// <remarks>zwave-js <c>OTWFirmwareUpdateResult</c>.</remarks>
/// <param name="Status">How it ended.</param>
/// <param name="Mode">
/// What the controller runs now. <see cref="SerialMode.Bootloader"/> after a failure: the old firmware is gone, and
/// another update can (and must) be started. <see cref="SerialMode.Unknown"/>: it does not answer.
/// </param>
/// <param name="Message">What went wrong, or null.</param>
/// <param name="BootloaderErrorCode">The error code the bootloader gave, or null.</param>
public sealed record ControllerFirmwareUpdateResult(ControllerFirmwareUpdateStatus Status, SerialMode Mode, string? Message = null, int? BootloaderErrorCode = null)
{
    /// <summary>Whether the update succeeded.</summary>
    public bool Success => Status == ControllerFirmwareUpdateStatus.Ok;
}

// Firmware updates of the controller itself, "over the wire" (zwave-js Driver.firmwareUpdateOTW). The 500-series part is
// FirmwareUpdateOtw500Async in ZWaveDriver.Nvm.cs.
public sealed partial class ZWaveDriver
{
    private static ReadOnlySpan<byte> GblMagic => [0xEB, 0x17, 0xA6, 0x03];
    private int _controllerFirmwareUpdate;

    /// <summary>Whether the controller's own firmware is being updated.</summary>
    public bool IsControllerFirmwareUpdateInProgress => Volatile.Read(ref _controllerFirmwareUpdate) != 0;

    /// <summary>Progress of a firmware update of the controller.</summary>
    public event Action<ControllerFirmwareUpdateProgress>? ControllerFirmwareUpdateProgressed;

    /// <summary>A firmware update of the controller ended, successfully or not (also when it was cancelled).</summary>
    public event Action<ControllerFirmwareUpdateResult>? ControllerFirmwareUpdateFinished;

    // While the SDK version is not known, the supported functions decide.
    private bool UsesBootloaderForUpdates => NvmAccess != NvmAccessKind.Legacy500;

    private static Error ControllerUpdateBusy() =>
        Error.Conflict(DeviceProtocolsErrors.Busy, "The firmware of the controller is being updated.");

    /// <summary>
    /// Updates the controller's own firmware from a file: a ZIP archive with one firmware file, or the firmware file
    /// itself (<c>.gbl</c> for 700/800-series controllers). See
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
    /// Updates the controller's own firmware. 700/800-series controllers (and any controller that is in its bootloader)
    /// are restarted into the bootloader, which takes the image; 500-series controllers get it into their NVM. Afterwards
    /// the controller is restarted and read again. Commands to nodes wait until the update ended.
    /// <para>
    /// <b>Use at your own risk:</b> the image must be made for exactly this controller. The bootloader overwrites the old
    /// firmware with the first block, so after a failed or cancelled update the controller usually stays in its bootloader
    /// and cannot be used until an update succeeds.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Ported from zwave-js <c>firmwareUpdateOTW</c>. An update that started but failed is a successful
    /// <see cref="Result"/> with <see cref="ControllerFirmwareUpdateResult.Success"/> false, as for node updates; errors
    /// are for updates that could not start and for cancellation (<see cref="Mode"/> and
    /// <see cref="ControllerFirmwareUpdateFinished"/> then say what state the controller is in).
    /// </remarks>
    /// <param name="image">The image: the content of the .gbl file, or the extracted 500-series image.</param>
    /// <param name="progress">Told about every block.</param>
    /// <param name="cancellationToken">Cancels the update. An image that was transferred completely is still installed.</param>
    public async Task<Result<ControllerFirmwareUpdateResult>> UpdateControllerFirmwareAsync(ReadOnlyMemory<byte> image,
        IProgress<ControllerFirmwareUpdateProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return Cancelled();
        if (image.IsEmpty) return InvalidImage("The firmware image is empty.");
        if (image.Length > FirmwareFile.MaxFirmwareSize) return InvalidImage("The firmware image is too large.");
        if (Interlocked.CompareExchange(ref _controllerFirmwareUpdate, 1, 0) != 0) return ControllerUpdateBusy();
        try
        {
            if (!_firmwareSessions.IsEmpty)
                return Error.Conflict(DeviceProtocolsErrors.Busy, "The firmware of a node is being updated.");
            var mode = Mode;
            if (mode == SerialMode.Unknown) return Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The controller is not connected or does not answer.");

            var isGbl = image.Span.StartsWith(GblMagic);
            Result<ControllerFirmwareUpdateResult> result;
            if (mode == SerialMode.SerialApi && !UsesBootloaderForUpdates)
            {
                if (isGbl) return InvalidImage("This is a firmware for 700/800-series controllers (.gbl); this is a 500-series controller.");
                result = await UpdateControllerFirmware500Async(image, progress, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Checked here because the bootloader overwrites the old firmware before it notices.
                if (!isGbl) return InvalidImage("This is not a Gecko bootloader image (.gbl).");
                result = await RunNvmExclusiveAsync(ct => UpdateControllerFirmware700Async(image, progress, ct), cancellationToken).ConfigureAwait(false);
            }
            if (result.IsFailure) return result;

            var outcome = result.Value!;
            if (outcome.Success) _log.Info("Z-Wave: the firmware update of the controller succeeded");
            else _log.Error($"Z-Wave: the firmware update of the controller failed ({outcome.Status}, now in mode {outcome.Mode}): {outcome.Message}");
            ReportMode();
            RaiseSafely(() => ControllerFirmwareUpdateFinished?.Invoke(outcome), nameof(ControllerFirmwareUpdateFinished));
            return outcome.Status == ControllerFirmwareUpdateStatus.Cancelled
                ? Error.Unavailable(DeviceProtocolsErrors.Cancelled, outcome.Mode == SerialMode.SerialApi
                    ? "The firmware update of the controller was cancelled; the controller runs its old firmware."
                    : "The firmware update of the controller was cancelled; the controller has no working firmware until an update succeeds.")
                : result;
        }
        finally
        {
            Volatile.Write(ref _controllerFirmwareUpdate, 0);
        }
    }

    private static Error InvalidImage(string message) => Error.Validation(ZWaveErrors.FirmwareFileInvalid, message);

    private void ReportControllerProgress(IProgress<ControllerFirmwareUpdateProgress>? progress, int sent, int total)
    {
        var p = new ControllerFirmwareUpdateProgress(sent, total, Math.Round(100.0 * sent / total, 2));
        RaiseSafely(() =>
        {
            progress?.Report(p);
            ControllerFirmwareUpdateProgressed?.Invoke(p);
        }, nameof(ControllerFirmwareUpdateProgressed));
    }

    // ── 500 series ──────────────────────────────────────────────────────────

    private async Task<Result<ControllerFirmwareUpdateResult>> UpdateControllerFirmware500Async(ReadOnlyMemory<byte> image,
        IProgress<ControllerFirmwareUpdateProgress>? progress, CancellationToken ct)
    {
        var started = false;
        var r = await FirmwareUpdateOtw500Async(image, new DirectProgress(p =>
        {
            started = true;
            ReportControllerProgress(progress, p.Sent, p.Total);
        }), ct).ConfigureAwait(false);
        if (r.IsSuccess) return new ControllerFirmwareUpdateResult(ControllerFirmwareUpdateStatus.Ok, Mode);
        var error = r.Error!;
        if (!started) return error;
        if (error.Code == ZWaveErrors.ControllerRestartFailed) _applicationLost = true;
        var status = error.Code switch
        {
            ZWaveErrors.OtwFailed => ControllerFirmwareUpdateStatus.Aborted,
            DeviceProtocolsErrors.Cancelled => ControllerFirmwareUpdateStatus.Cancelled,
            DeviceProtocolsErrors.NotConnected => ControllerFirmwareUpdateStatus.ConnectionLost,
            ZWaveErrors.ControllerRestartFailed => ControllerFirmwareUpdateStatus.ApplicationNotStarted,
            _ => ControllerFirmwareUpdateStatus.Failed,
        };
        return new ControllerFirmwareUpdateResult(status, Mode, error.Message);
    }

    // Progress<T> reports on the thread pool, where blocks can overtake each other.
    private sealed class DirectProgress(Action<(int Sent, int Total)> report) : IProgress<(int Sent, int Total)>
    {
        public void Report((int Sent, int Total) value) => report(value);
    }

    // ── 700/800 series ──────────────────────────────────────────────────────

    private async Task<Result<ControllerFirmwareUpdateResult>> UpdateControllerFirmware700Async(ReadOnlyMemory<byte> image,
        IProgress<ControllerFirmwareUpdateProgress>? progress, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Cancelled();
        var maxAttempts = Math.Clamp(Options.ControllerFirmwareUpdateAttempts, 1, 5);
        BootloaderUploadResult upload;
        SerialMode mode;
        for (var attempt = 1; ; attempt++)
        {
            var entered = await EnterBootloaderCoreAsync().ConfigureAwait(false);
            if (entered.IsFailure)
            {
                await RecoverFromFailedEnterAsync().ConfigureAwait(false);
                // A command line without the command, or a write that failed: nothing happened yet.
                if (attempt == 1 && entered.Error!.Code == DeviceProtocolsErrors.NotSupported) return entered.Error;
                return new ControllerFirmwareUpdateResult(ControllerFirmwareUpdateStatus.BootloaderNotEntered, Mode, entered.Error!.Message);
            }
            ReportMode();
            if (Host.Bootloader is not { } bootloader)
                return new ControllerFirmwareUpdateResult(ControllerFirmwareUpdateStatus.ConnectionLost, Mode, "The connection was lost.");

            _log.Info($"Z-Wave: uploading {image.Length} bytes of firmware to the controller (attempt {attempt}/{maxAttempts})");
            var uploaded = await bootloader.UploadAsync(image, (sent, total) => ReportControllerProgress(progress, sent, total), ct).ConfigureAwait(false);
            if (uploaded.IsFailure)
            {
                // The menu offers no upload: run the application again.
                if (await LeaveAfterUpdateAsync(inMenu: true).ConfigureAwait(false) == SerialMode.SerialApi)
                    await ReadControllerAfterRestartAsync(CancellationToken.None).ConfigureAwait(false);
                return uploaded.Error!;
            }
            upload = uploaded.Value!;
            mode = await LeaveAfterUpdateAsync(upload.InMenu).ConfigureAwait(false);

            if (!upload.IsTransferError || ct.IsCancellationRequested) break;
            if (attempt >= maxAttempts)
            {
                _log.Error("Z-Wave: maximum firmware update attempts reached, giving up");
                break;
            }
            if (mode == SerialMode.Unknown) break;
            _log.Warning($"Z-Wave: retrying the firmware update: {upload.Message}");
            try { await Task.Delay(Host.Timeouts.Bootloader.RetryUpload, Host.Time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                upload = new BootloaderUploadResult(BootloaderUploadStatus.Cancelled, "The upload was cancelled.");
                break;
            }
        }

        var message = upload.Message;
        var status = upload.Status switch
        {
            BootloaderUploadStatus.Ok => ControllerFirmwareUpdateStatus.Ok,
            BootloaderUploadStatus.Timeout => ControllerFirmwareUpdateStatus.Timeout,
            BootloaderUploadStatus.RetryLimitReached => ControllerFirmwareUpdateStatus.RetryLimitReached,
            BootloaderUploadStatus.Aborted => ControllerFirmwareUpdateStatus.Aborted,
            BootloaderUploadStatus.Cancelled => ControllerFirmwareUpdateStatus.Cancelled,
            _ => ControllerFirmwareUpdateStatus.ConnectionLost,
        };
        if (mode == SerialMode.SerialApi)
        {
            var ready = await ReadControllerAfterRestartAsync(CancellationToken.None).ConfigureAwait(false);
            if (ready.IsFailure)
            {
                mode = Mode;
                message ??= ready.Error!.Message;
            }
        }
        // A module that runs an end device firmware now did start it.
        if (status == ControllerFirmwareUpdateStatus.Ok && Options.BootloaderMode != BootloaderMode.Stay && mode is SerialMode.Bootloader or SerialMode.Unknown)
        {
            status = ControllerFirmwareUpdateStatus.ApplicationNotStarted;
            message ??= mode == SerialMode.Bootloader
                ? "The bootloader accepted the image but did not start it."
                : "The bootloader accepted the image, but the controller does not answer.";
        }
        return new ControllerFirmwareUpdateResult(status, mode, message, upload.ErrorCode);
    }

    // The bootloader only takes the run command in its menu.
    private async Task<SerialMode> LeaveAfterUpdateAsync(bool inMenu) =>
        inMenu && Options.BootloaderMode != BootloaderMode.Stay ? await LeaveBootloaderCoreAsync(CancellationToken.None).ConfigureAwait(false) : Mode;
}
