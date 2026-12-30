using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>An entry of the bootloader menu.</summary>
/// <param name="Number">The number that selects it.</param>
/// <param name="Name">Its text, e.g. <c>upload gbl</c>.</param>
public sealed record BootloaderOption(int Number, string Name);

/// <summary>How a firmware upload to the bootloader ended.</summary>
internal enum BootloaderUploadStatus
{
    Ok,
    /// <summary>The bootloader did not answer in time.</summary>
    Timeout,
    /// <summary>One block was sent too often.</summary>
    RetryLimitReached,
    /// <summary>The bootloader aborted the upload.</summary>
    Aborted,
    /// <summary>The caller cancelled the upload.</summary>
    Cancelled,
    /// <summary>The connection broke.</summary>
    ConnectionLost,
}

/// <summary>The outcome of one upload.</summary>
/// <param name="Status">How it ended.</param>
/// <param name="Message">What went wrong.</param>
/// <param name="ErrorCode">The code the bootloader printed.</param>
/// <param name="InMenu">Whether the bootloader is back in its menu; otherwise it still waits for data.</param>
internal sealed record BootloaderUploadResult(BootloaderUploadStatus Status, string? Message = null, int? ErrorCode = null, bool InMenu = true)
{
    /// <summary>Whether sending the same file again can help: the transfer failed, not the check of the image.</summary>
    public bool IsTransferError => Status is BootloaderUploadStatus.Timeout or BootloaderUploadStatus.RetryLimitReached
        || (Status == BootloaderUploadStatus.Aborted && ErrorCode is { } code && (code & 0xF0) == 0x20);
}

/// <summary>
/// The Gecko bootloader of a 700/800-series module while it shows its menu: the menu options and the firmware upload
/// (XMODEM-CRC with 128-byte blocks). Get it from <see cref="SerialApiHost.Bootloader"/>.
/// </summary>
/// <remarks>Ported from zwave-js <c>driver/Bootloader.ts</c> and <c>Driver.firmwareUpdateOTW700Internal</c>.</remarks>
public sealed partial class GeckoBootloader
{
    private const int BlockSize = 128;
    private const string UploadName = "upload gbl";
    private const string RunName = "run";

    private readonly SerialApiHost _host;
    private readonly ILogger _log;
    private bool _uploadPending;

    [GeneratedRegex("(block|file) error 0x([0-9a-f]{1,4})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ErrorCode();

    internal GeckoBootloader(SerialApiHost host, ILogger log, string version, IReadOnlyList<BootloaderOption> options)
    {
        _host = host;
        _log = log;
        Version = version;
        Options = options;
    }

    /// <summary>The bootloader version, e.g. <c>2.05.01</c>.</summary>
    public string Version { get; }

    /// <summary>The menu.</summary>
    public IReadOnlyList<BootloaderOption> Options { get; }

    private BootloaderTimeouts Timeouts => _host.Timeouts.Bootloader;

    /// <summary>The menu option with this name (case does not matter), or null.</summary>
    /// <param name="name">The name, e.g. <c>ebl info</c>.</param>
    public BootloaderOption? FindOption(string name) =>
        Options.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Selects a menu option by name. For <c>run</c> use <c>ZWaveDriver.LeaveBootloaderAsync</c>, which also waits for the
    /// application; for <c>upload gbl</c> use <c>ZWaveDriver.UpdateControllerFirmwareAsync</c>.
    /// </summary>
    /// <param name="name">The name, e.g. <c>ebl info</c>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public Task<Result> SelectOptionAsync(string name, CancellationToken cancellationToken = default)
    {
        if (FindOption(name) is not { } option)
            return Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.NotSupported, $"The bootloader menu has no option \"{name}\"."));
        // Whatever runs next, it is not this menu: find out again what answers.
        if (option.Name.Equals(RunName, StringComparison.OrdinalIgnoreCase)) _host.BeginModeDetection();
        return _host.WriteTextAsync(option.Number.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    internal Task<Result> RunApplicationAsync(CancellationToken ct) => SelectOptionAsync(RunName, ct);

    /// <summary>Uploads an image. The bootloader is back in its menu afterwards unless the result says otherwise.</summary>
    internal async Task<Result<BootloaderUploadResult>> UploadAsync(ReadOnlyMemory<byte> image, Action<int, int> onProgress, CancellationToken ct)
    {
        if (FindOption(UploadName) is null)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, "The bootloader does not support uploading a GBL file.");
        // An earlier upload that could not be cancelled: the bootloader would take the menu choice for data.
        if (_uploadPending && !await CancelUploadAsync().ConfigureAwait(false))
            return new BootloaderUploadResult(BootloaderUploadStatus.Timeout, "The bootloader still waits for the data of an earlier upload.", InMenu: false);

        _uploadPending = true;
        BootloaderUploadResult result;
        try
        {
            result = await TransferAsync(image, onProgress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = new BootloaderUploadResult(BootloaderUploadStatus.Cancelled, "The upload was cancelled.");
        }
        if (result.Status is BootloaderUploadStatus.Ok or BootloaderUploadStatus.Aborted) _uploadPending = false;
        // After a failed transfer the bootloader waits for blocks forever and takes the next menu choice for a bad block.
        else if (result.Status == BootloaderUploadStatus.ConnectionLost || !await CancelUploadAsync().ConfigureAwait(false))
            return result with { InMenu = false };
        return result;
    }

    private async Task<BootloaderUploadResult> TransferAsync(ReadOnlyMemory<byte> image, Action<int, int> onProgress, CancellationToken ct)
    {
        using var chunks = _host.SubscribeBootloader();
        ct.ThrowIfCancellationRequested();
        if ((await SelectOptionAsync(UploadName, ct).ConfigureAwait(false)).IsFailure) return ConnectionLost(ct);
        if (await chunks.WaitAsync(c => c is BootloaderMessageChunk { Text: "begin upload" } ? c : null, Timeouts.BeginUpload, ct).ConfigureAwait(false) is null
            || await chunks.WaitAsync(c => c is BootloaderFlowChunk { Command: XModemByte.C } ? c : null, Timeouts.ReadyForData, ct).ConfigureAwait(false) is null)
        {
            return chunks.IsClosed ? ConnectionLost(ct) : new(BootloaderUploadStatus.Timeout, "The bootloader did not start the upload.");
        }

        var total = (image.Length + BlockSize - 1) / BlockSize;
        for (var number = 1; number <= total; number++)
        {
            var frame = EncodeBlock(number, image, (number - 1) * BlockSize);
            var accepted = false;
            for (var attempt = 0; attempt < Timeouts.BlockAttempts && !accepted; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                // Late answers to an earlier block say nothing about this one, except that the upload was aborted.
                if (chunks.Drain(c => c is BootloaderFlowChunk { Command: XModemByte.Can })) return await ReadAbortReasonAsync(chunks, ct).ConfigureAwait(false);
                if ((await _host.WriteRawAsync(frame, $"block {number}/{total}", ct).ConfigureAwait(false)).IsFailure) return ConnectionLost(ct);
                var answer = await chunks.WaitAsync(c => c is BootloaderFlowChunk { Command: not XModemByte.C } f ? f : null, Timeouts.Block, ct).ConfigureAwait(false);
                switch (answer?.Command)
                {
                    case XModemByte.Ack:
                        accepted = true;
                        break;
                    case XModemByte.Can:
                        return await ReadAbortReasonAsync(chunks, ct).ConfigureAwait(false);
                    case null when chunks.IsClosed:
                        return ConnectionLost(ct);
                    case null:
                        // The bootloader ACKs a block it already accepted, so sending it again is safe.
                        _log.Warning($"Z-Wave: the bootloader did not respond to block {number}, sending it again...");
                        break;
                    default:
                        _log.Warning($"Z-Wave: the bootloader rejected block {number}, sending it again...");
                        break;
                }
            }
            if (!accepted) return new(BootloaderUploadStatus.RetryLimitReached, $"Block {number} of {total} was not accepted after {Timeouts.BlockAttempts} attempts.");
            onProgress(number, total);
        }

        if ((await _host.WriteRawAsync(new[] { (byte)XModemByte.Eot }, "end of transfer", ct).ConfigureAwait(false)).IsFailure) return ConnectionLost(ct);
        var complete = false;
        var menu = false;
        // From here on the bootloader has the whole image: a cancellation would only hide that it was accepted.
        await chunks.WaitAsync(c =>
        {
            complete |= c is BootloaderMessageChunk m && m.Text.Contains("upload complete", StringComparison.Ordinal);
            menu |= c is BootloaderMenuChunk;
            return complete && menu ? c : null;
        }, Timeouts.Complete, CancellationToken.None).ConfigureAwait(false);
        if (complete && menu) return new(BootloaderUploadStatus.Ok);
        return chunks.IsClosed ? ConnectionLost(ct) : new(BootloaderUploadStatus.Timeout, "The bootloader did not acknowledge the end of the transfer.");
    }

    private static BootloaderUploadResult ConnectionLost(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new(BootloaderUploadStatus.ConnectionLost, "The connection was lost during the upload.");
    }

    // SOH, block number, its complement, 128 bytes (padded with 0xFF), CRC-16.
    private static byte[] EncodeBlock(int number, ReadOnlyMemory<byte> image, int offset)
    {
        var frame = new byte[BlockSize + 5];
        frame[0] = (byte)XModemByte.Soh;
        frame[1] = (byte)number;
        frame[2] = (byte)~number;
        var data = frame.AsSpan(3, BlockSize);
        data.Fill(0xFF);
        image.Span.Slice(offset, Math.Min(BlockSize, image.Length - offset)).CopyTo(data);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3 + BlockSize), Crc16.Compute(data, 0x0000));
        return frame;
    }

    // The bootloader says why after it aborted, and shows its menu.
    private async Task<BootloaderUploadResult> ReadAbortReasonAsync(ChunkQueue<BootloaderChunk> chunks, CancellationToken ct)
    {
        var reason = await chunks.WaitAsync(c => c is BootloaderMessageChunk m && m.Text.Contains("error 0x", StringComparison.OrdinalIgnoreCase) ? m : null,
            Timeouts.AbortReason, CancellationToken.None).ConfigureAwait(false);
        await chunks.WaitAsync(c => c as BootloaderMenuChunk, Timeouts.AbortReason, CancellationToken.None).ConfigureAwait(false);
        if (chunks.IsClosed) return ConnectionLost(ct);

        var message = "The bootloader aborted the upload.";
        int? code = null;
        if (reason is not null)
        {
            message += $" {reason.Text}";
            if (ErrorCode().Match(reason.Text) is { Success: true } m)
            {
                code = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (ExplainError(m.Groups[1].Value.Equals("file", StringComparison.OrdinalIgnoreCase), code.Value) is { } explanation) message += $". {explanation}";
            }
        }
        return new(BootloaderUploadStatus.Aborted, message, code);
    }

    /// <summary>Cancels an upload and waits for the menu (zwave-js <c>cancelBootloaderUpload</c>).</summary>
    private async Task<bool> CancelUploadAsync()
    {
        _log.Info("Z-Wave: cancelling the firmware upload...");
        using var chunks = _host.SubscribeBootloader();
        for (var attempt = 0; attempt < Timeouts.CancelAttempts && !chunks.IsClosed; attempt++)
        {
            if ((await _host.WriteRawAsync(new[] { (byte)XModemByte.Can }, "cancel", CancellationToken.None).ConfigureAwait(false)).IsFailure) return false;
            if (await chunks.WaitAsync(c => c as BootloaderMenuChunk, Timeouts.Cancel, CancellationToken.None).ConfigureAwait(false) is null) continue;
            _uploadPending = false;
            return true;
        }
        _log.Warning("Z-Wave: the bootloader did not return to its menu after cancelling the upload; staying in bootloader mode");
        return false;
    }

    /// <summary>
    /// Explains the code printed after <c>block error 0x</c> or <c>file error 0x</c>; null for unknown codes. The codes
    /// are those of <c>btl_comm_xmodem_common.c</c> in Simplicity SDK 2024.12.2.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>explainBootloaderError</c>.</remarks>
    internal static string? ExplainError(bool isFileError, int code) => (isFileError, code) switch
    {
        (false, 0x21) => "A block did not start with the expected header. The transfer got out of sync.",
        (false, 0x22) => "A block had an invalid block number. The transfer got out of sync.",
        (false, 0x23 or 0x24) => "A block failed its checksum. The data got corrupted on the serial connection.",
        (false, 0x25) => "A block arrived out of order. A block got lost on the serial connection.",
        (false, 0x27) => "A block arrived twice.",
        (false, 0x18) => "The transfer was canceled, or the file ended before it held a complete and verified image.",
        (true, 0x41) => "The firmware file uses a GBL format version this bootloader does not support.",
        (true, 0x43) => "The firmware file failed its checksum. It is corrupt or incomplete.",
        (true, 0x44) => "The bootloader found data it cannot parse. For an encrypted file, the file was encrypted with a key that does not match this controller, or the controller's encryption key is blank.",
        (true, 0x45) => "The signature of the firmware file does not match the signing key of this controller. The file is not meant for this controller.",
        (true, 0x4F) => "The firmware file is not a valid upgrade image for this bootloader. It may lack a signature or encryption the bootloader requires, be truncated, or not be a GBL file.",
        (true, 0x50) => "The bootloader has no valid key for this file.",
        (true, 0x18) => "The bootloader rejected the image for another reason, like a downgrade blocked by rollback protection or an image that overlaps the bootloader.",
        _ => null,
    };
}
