using System.Buffers.Binary;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Misc;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>Which set of Serial API commands reaches the controller's NVM.</summary>
public enum NvmAccessKind
{
    /// <summary>500 series: <c>GetNVMId</c> and the <c>ExtNVM*LongBuffer/Byte</c> commands (24-bit offsets, no open/close).</summary>
    Legacy500,
    /// <summary>700/800 series: <c>NVMOperations</c> (16-bit offsets, NVMs up to 64 KiB).</summary>
    Nvm700,
    /// <summary>700/800 series with <c>ExtendedNVMOperations</c> (32-bit offsets).</summary>
    Extended700,
}

/// <summary>Data read from a 700/800-series NVM.</summary>
/// <param name="Data">The bytes (may be fewer than requested).</param>
/// <param name="EndOfFile">Whether the end of the NVM was reached.</param>
public sealed record NvmReadResult(ReadOnlyMemory<byte> Data, bool EndOfFile);

/// <summary>Result of opening the NVM with <c>ExtendedNVMOperations</c>.</summary>
/// <param name="Size">NVM size in bytes.</param>
/// <param name="SupportedCommands">Sub-commands the controller supports.</param>
public sealed record ExtendedNvmOpenResult(uint Size, IReadOnlySet<NvmOperationsCommand> SupportedCommands);

/// <summary>Controller NVM access, raw NVM backup and restore, and the 500-series controller firmware update (OTW).</summary>
/// <remarks>
/// Ported from zwave-js <c>controller/Controller.ts</c> (<c>getNVMId</c>, <c>externalNVM*</c>, <c>firmwareUpdateNVM*</c>,
/// <c>backupNVMRaw</c>/<c>backupNVMRaw500</c>/<c>backupNVMRaw700</c>, <c>restoreNVMRaw</c>/<c>restoreNVMRaw500</c>/
/// <c>restoreNVMRaw700</c>, <c>toggleRF</c>, <c>stopWatchdog</c>), <c>controller/NVMIO.ts</c> (<c>trimNVMWriteAtEnd</c>)
/// and <c>driver/Driver.ts</c> (<c>firmwareUpdateOTW500</c>, <c>softReset</c>, <c>ensureSerialAPI</c>).
/// <para>
/// Not ported: the NVM content parsers and converters (zwave-js <c>nvmedit</c>, <c>restoreNVM</c> with migration, the
/// <c>nvm</c> adapter property). The 700/800-series OTW update through the bootloader is in <c>ZWaveDriver.ControllerFirmware.cs</c>.
/// <c>restoreNVM</c> and the <c>nvm</c> property are in <c>ZWaveDriver.NvmConvert.cs</c>.
/// zwave-js picks a smaller first 500-series chunk size for a few sticks by manufacturer/product ID; here no quirk
/// depends on the device, so pass <c>maxChunkSize: 48</c> for sticks that misbehave with large reads (zwave-js lists
/// the Aeotec Z-Stick Gen5 and the Z-Wave.me UZB). zwave-js also skips the soft reset on some 500-series sticks by
/// device; here the soft reset after a restore or OTW update always runs.
/// </para>
/// </remarks>
public sealed partial class ZWaveDriver
{
    /// <summary>The first chunk size for 500-series NVM reads (the largest the Z-Wave stack supports).</summary>
    public const int DefaultNvmChunkSize500 = 168;

    private const int FallbackNvmChunkSize = 48;
    private const int MaxNvmChunkSize700 = 0xFF;
    private const int OtwBlockSize = 64;
    private static readonly Version NvmSdk700 = new(7, 0);
    private static readonly Version OtwMinSdk500 = new(6, 50);

    /// <summary>
    /// The NVM commands this controller uses: by SDK version (7.0 and newer is 700/800 series) as zwave-js does, then
    /// <c>ExtendedNVMOperations</c> when the controller lists it. While the SDK version is unknown, the supported
    /// function list decides.
    /// </summary>
    public NvmAccessKind NvmAccess
    {
        get
        {
            var ctx = Host.Context;
            var functions = ctx.SupportedFunctions;
            var is700 = ctx.SdkVersion is { } sdk
                ? sdk >= NvmSdk700
                : functions is not null && (functions.Contains(FunctionType.NvmOperations) || functions.Contains(FunctionType.ExtendedNvmOperations));
            if (!is700) return NvmAccessKind.Legacy500;
            return functions?.Contains(FunctionType.ExtendedNvmOperations) == true ? NvmAccessKind.Extended700 : NvmAccessKind.Nvm700;
        }
    }

    // ── 500 series: external NVM ────────────────────────────────────────────

    /// <summary>
    /// <b>500 series only.</b> Reads the external NVM's manufacturer, type and size
    /// (<see cref="GetNvmIdResponse.ByteCount"/>).
    /// </summary>
    public Task<Result<GetNvmIdResponse>> GetNvmIdAsync(CancellationToken cancellationToken = default) =>
        Host.SendAsync(new GetNvmIdRequest(), cancellationToken);

    /// <summary><b>500 series only.</b> Reads one byte from the external NVM.</summary>
    /// <param name="offset">Address (24 bits; larger values throw).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result<byte>> ExternalNvmReadByteAsync(uint offset, CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new ExtNvmReadLongByteRequest(offset), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Value;
    }

    /// <summary>
    /// <b>500 series only.</b> Writes one byte to the external NVM. <b>Warning:</b> the offset is into the whole NVM, not
    /// the application area; a wrong address can overwrite the protocol data and break the network.
    /// </summary>
    /// <param name="offset">Address (24 bits; larger values throw).</param>
    /// <param name="value">The byte.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result> ExternalNvmWriteByteAsync(uint offset, byte value, CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new ExtNvmWriteLongByteRequest(offset, value), "Could not write to the external NVM", cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary><b>500 series only.</b> Reads a buffer from the external NVM. The controller may return fewer bytes, or none when the length is too large.</summary>
    /// <param name="offset">Start address (24 bits; larger values throw).</param>
    /// <param name="length">Bytes to read (at least 1).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result<ReadOnlyMemory<byte>>> ExternalNvmReadBufferAsync(uint offset, ushort length, CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new ExtNvmReadLongBufferRequest(offset, length), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Buffer;
    }

    /// <summary>
    /// <b>500 series only.</b> Writes a buffer to the external NVM. <b>Warning:</b> the offset is into the whole NVM, not
    /// the application area; a wrong address can overwrite the protocol data and break the network.
    /// </summary>
    /// <param name="offset">Start address (24 bits; larger values throw).</param>
    /// <param name="data">The data (must fit into one frame together with 5 header bytes).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result> ExternalNvmWriteBufferAsync(uint offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new ExtNvmWriteLongBufferRequest(offset, data), "Could not write to the external NVM", cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    // ── 700/800 series: NVMOperations ───────────────────────────────────────

    /// <summary>
    /// <b>700/800 series only.</b> Opens the NVM for reading and writing and returns its size. Prefer
    /// <see cref="ExternalNvmOpenExtAsync"/> when supported (<see cref="NvmAccessKind.Extended700"/>).
    /// </summary>
    public async Task<Result<int>> ExternalNvmOpenAsync(CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new NvmOperationsOpenRequest(), "Failed to open the external NVM", cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return (int)r.Value!.OffsetOrSize;
    }

    /// <summary><b>700/800 series only.</b> Reads from the opened NVM.</summary>
    /// <param name="offset">Start address.</param>
    /// <param name="length">Bytes to read; the controller may return fewer.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result<NvmReadResult>> ExternalNvmReadBuffer700Async(ushort offset, byte length, CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new NvmOperationsReadRequest(offset, length), "Could not read from the external NVM", cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return new NvmReadResult(r.Value!.Buffer, r.Value.EndOfFile);
    }

    /// <summary>
    /// <b>700/800 series only.</b> Writes to the opened NVM and returns whether the end of the NVM was reached.
    /// <b>Warning:</b> the offset is into the whole NVM; a wrong write can break the network.
    /// </summary>
    /// <param name="offset">Start address.</param>
    /// <param name="data">The data (1–255 bytes).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result<bool>> ExternalNvmWriteBuffer700Async(ushort offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new NvmOperationsWriteRequest(offset, data), "Could not write to the external NVM", cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.EndOfFile;
    }

    /// <summary><b>700/800 series only.</b> Closes the NVM.</summary>
    public async Task<Result> ExternalNvmCloseAsync(CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new NvmOperationsCloseRequest(), "Failed to close the external NVM", cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    // ── 700/800 series: ExtendedNVMOperations ───────────────────────────────

    /// <summary><b>700/800 series only.</b> Opens the NVM with 32-bit addressing; returns its size and the supported sub-commands.</summary>
    public async Task<Result<ExtendedNvmOpenResult>> ExternalNvmOpenExtAsync(CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new ExtendedNvmOperationsOpenRequest(), "Failed to open the external NVM", cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return new ExtendedNvmOpenResult(r.Value!.OffsetOrSize, r.Value.SupportedCommands);
    }

    /// <summary><b>700/800 series only.</b> Reads from the opened NVM with a 32-bit offset.</summary>
    /// <param name="offset">Start address.</param>
    /// <param name="length">Bytes to read; the controller may return fewer.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result<NvmReadResult>> ExternalNvmReadBufferExtAsync(uint offset, byte length, CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new ExtendedNvmOperationsReadRequest(offset, length), "Could not read from the external NVM", cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return new NvmReadResult(r.Value!.BufferOrBitmask, r.Value.EndOfFile);
    }

    /// <summary>
    /// <b>700/800 series only.</b> Writes to the opened NVM with a 32-bit offset and returns whether the end of the NVM
    /// was reached. <b>Warning:</b> the offset is into the whole NVM; a wrong write can break the network.
    /// </summary>
    /// <param name="offset">Start address.</param>
    /// <param name="data">The data (1–255 bytes).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result<bool>> ExternalNvmWriteBufferExtAsync(uint offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new ExtendedNvmOperationsWriteRequest(offset, data), "Could not write to the external NVM", cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.EndOfFile;
    }

    /// <summary><b>700/800 series only.</b> Closes the NVM opened with <see cref="ExternalNvmOpenExtAsync"/>.</summary>
    public async Task<Result> ExternalNvmCloseExtAsync(CancellationToken cancellationToken = default)
    {
        var r = await SendNvmAsync(new ExtendedNvmOperationsCloseRequest(), "Failed to close the external NVM", cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    // ── 500 series: firmware update region ──────────────────────────────────

    /// <summary><b>500 series only.</b> Initializes the firmware update functionality; returns whether the firmware can be updated.</summary>
    public async Task<Result<bool>> FirmwareUpdateNvmInitAsync(CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new FirmwareUpdateNvmInitRequest(), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Supported;
    }

    /// <summary>
    /// <b>500 series only.</b> Sets the NEWIMAGE marker; when set, the bootloader installs the image in the update region
    /// at the next restart. Only set it for a written image whose CRC is valid.
    /// </summary>
    /// <param name="value">The marker value.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result> FirmwareUpdateNvmSetNewImageAsync(bool value = true, CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new FirmwareUpdateNvmSetNewImageRequest(value), cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary><b>500 series only.</b> Reads the NEWIMAGE marker.</summary>
    public async Task<Result<bool>> FirmwareUpdateNvmGetNewImageAsync(CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new FirmwareUpdateNvmGetNewImageRequest(), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.NewImage;
    }

    /// <summary><b>500 series only.</b> Computes the CRC-16 of a block in the update region.</summary>
    /// <param name="offset">Start of the block (24 bits; larger values throw).</param>
    /// <param name="blockLength">Length of the block.</param>
    /// <param name="crcSeed">Seed: the previous block's CRC, or the initial value.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result<ushort>> FirmwareUpdateNvmUpdateCrc16Async(uint offset, ushort blockLength, ushort crcSeed, CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new FirmwareUpdateNvmUpdateCrc16Request(offset, blockLength, crcSeed), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Crc16;
    }

    /// <summary><b>500 series only.</b> Writes data into the firmware update region.</summary>
    /// <param name="offset">Offset in the update region (24 bits; larger values throw).</param>
    /// <param name="data">The data.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<Result> FirmwareUpdateNvmWriteAsync(uint offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new FirmwareUpdateNvmWriteRequest(offset, data), cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary><b>500 series only.</b> Checks whether the image in the update region has a valid CRC-16.</summary>
    public async Task<Result<bool>> FirmwareUpdateNvmIsValidCrc16Async(CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new FirmwareUpdateNvmIsValidCrc16Request(), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.IsValid;
    }

    // ── Raw backup ──────────────────────────────────────────────────────────

    /// <summary>
    /// Reads the controller's whole NVM. The radio is off meanwhile (so the protocol does not write to the NVM while it
    /// is read) and the hardware watchdog is stopped; no other transaction or network operation runs. On 700/800-series
    /// controllers the controller is soft-reset afterwards, because every 7.x SDK so far leaves the NVM in a bad state
    /// after reading. Takes from seconds to a few minutes, depending on the NVM size.
    /// </summary>
    /// <param name="progress">Bytes read so far and the NVM size, after every chunk. Called on the reading task.</param>
    /// <param name="maxChunkSize">
    /// Largest chunk to request; defaults to <see cref="DefaultNvmChunkSize500"/> (500 series) or 255 (700/800 series).
    /// The size shrinks to what the controller actually returns, and falls back to 48 when it returns nothing.
    /// </param>
    /// <param name="cancellationToken">Cancels the backup (the radio is still turned back on).</param>
    /// <returns>
    /// The raw NVM. <see cref="RestoreNvmAsync"/> restores it on any controller, <see cref="RestoreNvmRawAsync"/> on the same
    /// controller type.
    /// </returns>
    public async Task<Result<byte[]>> BackupNvmRawAsync(IProgress<(int Read, int Total)>? progress = null, int? maxChunkSize = null,
        CancellationToken cancellationToken = default)
    {
        if (maxChunkSize is <= 0) throw new ArgumentOutOfRangeException(nameof(maxChunkSize), "The chunk size must be positive.");
        return await RunNvmExclusiveAsync<byte[]>(async ct =>
        {
            _log.Info("Z-Wave: backing up the NVM");
            if (!await SetRadioAsync(false, ct).ConfigureAwait(false))
                return Error.Conflict(DeviceProtocolsErrors.Refused, "Could not turn off the Z-Wave radio before creating the NVM backup.");
            await PauseWatchdogAsync(ct).ConfigureAwait(false);

            Result<byte[]> backup;
            try
            {
                if (NvmAccess == NvmAccessKind.Legacy500)
                {
                    backup = await BackupNvmRaw500Async(progress, maxChunkSize, ct).ConfigureAwait(false);
                }
                else
                {
                    backup = await BackupNvmRaw700Async(progress, maxChunkSize, ct).ConfigureAwait(false);
                    // zwave-js: 7.x SDKs do not close the NVM properly after reading; restart the stick.
                    if (backup.IsSuccess)
                    {
                        var reset = await SoftResetControllerAsync(CancellationToken.None).ConfigureAwait(false);
                        if (reset.IsFailure) _log.Warning($"Z-Wave: soft reset after the NVM backup failed: {reset.Error!.Message}");
                    }
                }
            }
            finally
            {
                await SetRadioAsync(true, CancellationToken.None).ConfigureAwait(false);
                await RestartWatchdogAsync().ConfigureAwait(false);
            }
            if (backup.IsSuccess) _log.Info($"Z-Wave: NVM backup completed ({backup.Value!.Length} bytes)");
            return backup;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<byte[]>> BackupNvmRaw500Async(IProgress<(int Read, int Total)>? progress, int? maxChunkSize, CancellationToken ct)
    {
        var id = await GetNvmIdAsync(ct).ConfigureAwait(false);
        if (id.IsFailure) return id.Error!;
        if (id.Value!.ByteCount is not { } size)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, "Unknown NVM size - cannot back up the NVM.");

        var ret = new byte[size];
        var offset = 0;
        // Ask for the maximum at first: the Serial API returns chunks in a size it supports.
        var chunkSize = Math.Min(Math.Min(maxChunkSize ?? DefaultNvmChunkSize500, ushort.MaxValue), size);
        while (offset < size)
        {
            var read = await ExternalNvmReadBufferAsync((uint)offset, (ushort)Math.Min(chunkSize, size - offset), ct).ConfigureAwait(false);
            if (read.IsFailure) return read.Error!;
            var chunk = read.Value;
            if (chunk.IsEmpty)
            {
                // Some SDK versions return nothing when the requested length is too large.
                if (chunkSize > FallbackNvmChunkSize)
                {
                    chunkSize = FallbackNvmChunkSize;
                    continue;
                }
                return EmptyNvmChunk(offset);
            }
            offset += CopyChunk(chunk, ret, offset, ref chunkSize);
            progress?.Report((offset, size));
        }
        return ret;
    }

    private async Task<Result<byte[]>> BackupNvmRaw700Async(IProgress<(int Read, int Total)>? progress, int? maxChunkSize, CancellationToken ct)
    {
        var ext = NvmAccess == NvmAccessKind.Extended700;
        var opened = await OpenNvm700Async(ext, ct).ConfigureAwait(false);
        if (opened.IsFailure) return opened.Error!;
        var size = opened.Value;

        Result<byte[]> result;
        Error? closeError;
        try
        {
            result = await ReadNvm700Async(ext, size, progress, maxChunkSize, ct).ConfigureAwait(false);
        }
        finally
        {
            // Whatever happens, close the NVM.
            closeError = await CloseNvm700Async(ext).ConfigureAwait(false);
        }
        return result.IsSuccess && closeError is not null ? closeError : result;
    }

    private async Task<Result<byte[]>> ReadNvm700Async(bool ext, int size, IProgress<(int Read, int Total)>? progress, int? maxChunkSize, CancellationToken ct)
    {
        if (!ext && size > 0x1_0000)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"The NVM has {size} bytes, more than NVMOperations can address.");
        var ret = new byte[size];
        var offset = 0;
        var chunkSize = Math.Min(Math.Min(maxChunkSize ?? MaxNvmChunkSize700, MaxNvmChunkSize700), size);
        while (offset < size)
        {
            var read = await ReadNvm700ChunkAsync(ext, offset, (byte)Math.Min(chunkSize, size - offset), ct).ConfigureAwait(false);
            if (read.IsFailure) return read.Error!;
            var (chunk, endOfFile) = read.Value!;
            if (chunk.IsEmpty)
            {
                if (chunkSize > FallbackNvmChunkSize)
                {
                    chunkSize = FallbackNvmChunkSize;
                    continue;
                }
                // A read may end exactly at the end of the NVM.
                if (endOfFile) break;
                return EmptyNvmChunk(offset);
            }
            offset += CopyChunk(chunk, ret, offset, ref chunkSize);
            progress?.Report((offset, size));
            if (endOfFile) break;
        }
        return ret;
    }

    // Copies what fits (a controller may return more than asked), and shrinks the chunk size to what it returned.
    private static int CopyChunk(ReadOnlyMemory<byte> chunk, byte[] target, int offset, ref int chunkSize)
    {
        var usable = chunk.Span[..Math.Min(chunk.Length, target.Length - offset)];
        usable.CopyTo(target.AsSpan(offset));
        if (chunkSize > usable.Length) chunkSize = usable.Length;
        return usable.Length;
    }

    private static Error EmptyNvmChunk(int offset) =>
        Error.Conflict(ZWaveErrors.NvmFailed, $"Cannot back up the NVM: the controller returned no data at offset {offset}.");

    // ── Raw restore ─────────────────────────────────────────────────────────

    /// <summary>
    /// <b>DESTRUCTIVE.</b> Overwrites the controller's whole NVM with <paramref name="nvmData"/> (a backup from
    /// <see cref="BackupNvmRawAsync"/>), then soft-resets the controller so it runs on the restored data. This replaces
    /// the controller's network (home ID, node list, routes, its own node ID) with the one in the backup.
    /// <para>
    /// The data is <b>not</b> checked for compatibility beyond its size: restoring a backup from a different controller
    /// type, SDK version or a corrupt file can leave the controller unusable ("bricked"). A failure or power loss part
    /// way through leaves the NVM half written. Use at your own risk; <see cref="RestoreNvmAsync"/> checks the data and
    /// converts it to the controller's own format.
    /// </para>
    /// <para>
    /// The radio is off and the watchdog stopped during the write; no other transaction or network operation runs.
    /// Afterwards the controller is soft-reset and identified again (<see cref="Identity"/>, home ID, own node ID), and
    /// every known node is forgotten: interview the nodes again (or load the matching network cache). zwave-js restarts
    /// the whole driver at this point instead.
    /// </para>
    /// </summary>
    /// <param name="nvmData">
    /// The raw NVM. It must have the NVM's size; on 500-series controllers it may also be a shortened buffer whose first
    /// two bytes point to its last byte (the rest is filled with 0xFF).
    /// </param>
    /// <param name="progress">Bytes written so far and the total, after every chunk. Called on the writing task.</param>
    /// <param name="maxChunkSize">500 series: the first chunk size to probe; defaults to <see cref="DefaultNvmChunkSize500"/>.</param>
    /// <param name="cancellationToken">Cancels the restore between chunks, which leaves the NVM half written.</param>
    public async Task<Result> RestoreNvmRawAsync(ReadOnlyMemory<byte> nvmData, IProgress<(int Written, int Total)>? progress = null,
        int? maxChunkSize = null, CancellationToken cancellationToken = default)
    {
        if (maxChunkSize is <= 0) throw new ArgumentOutOfRangeException(nameof(maxChunkSize), "The chunk size must be positive.");
        if (nvmData.IsEmpty) return Error.Validation(ZWaveErrors.NvmSizeMismatch, "The NVM data is empty.");
        var r = await RunNvmExclusiveAsync<bool>(async ct =>
        {
            _log.Warning("Z-Wave: restoring the NVM; the controller's network will be replaced");
            if (!await SetRadioAsync(false, ct).ConfigureAwait(false))
                return Error.Conflict(DeviceProtocolsErrors.Refused, "Could not turn off the Z-Wave radio before restoring the NVM backup.");
            await PauseWatchdogAsync(ct).ConfigureAwait(false);

            Result restored;
            try
            {
                restored = NvmAccess == NvmAccessKind.Legacy500
                    ? await RestoreNvmRaw500Async(nvmData, progress, maxChunkSize, ct).ConfigureAwait(false)
                    : await RestoreNvmRaw700Async(nvmData, progress, ct).ConfigureAwait(false);
            }
            finally
            {
                await SetRadioAsync(true, CancellationToken.None).ConfigureAwait(false);
                await RestartWatchdogAsync().ConfigureAwait(false);
            }
            if (restored.IsFailure)
            {
                _log.Error($"Z-Wave: failed to restore the NVM backup: {restored.Error!.Message}");
                return restored.Error!;
            }

            _log.Info("Z-Wave: NVM backup restored; restarting the controller to activate it");
            var restart = await RestartControllerAsync().ConfigureAwait(false);
            return restart.IsFailure ? restart.Error! : Result<bool>.Success(true);
        }, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    private async Task<Result> RestoreNvmRaw500Async(ReadOnlyMemory<byte> nvmData, IProgress<(int Written, int Total)>? progress, int? maxChunkSize,
        CancellationToken ct)
    {
        var id = await GetNvmIdAsync(ct).ConfigureAwait(false);
        if (id.IsFailure) return id.Error!;
        if (id.Value!.ByteCount is not { } size)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, "Unknown NVM size - cannot restore the NVM.");

        if (size != nvmData.Length)
        {
            // A converted NVM may hold only the first, relevant part. Then its first two bytes point to its last byte.
            var actualSize = nvmData.Length >= 2 ? 1 + BinaryPrimitives.ReadUInt16BigEndian(nvmData.Span) : -1;
            if (actualSize != nvmData.Length)
                return Error.Validation(ZWaveErrors.NvmSizeMismatch, $"The NVM data has {nvmData.Length} bytes, but the NVM has {size} - cannot restore.");

            // Overwrite the part the current NVM uses as well: pad with 0xFF.
            var head = await ExternalNvmReadBufferAsync(0, 2, ct).ConfigureAwait(false);
            if (head.IsFailure) return head.Error!;
            if (head.Value.Length < 2) return Error.Conflict(ZWaveErrors.NvmFailed, "Could not read the NVM header.");
            var oldSize = 1 + BinaryPrimitives.ReadUInt16BigEndian(head.Value.Span);
            if (oldSize > actualSize)
            {
                var padded = new byte[oldSize];
                nvmData.Span.CopyTo(padded);
                padded.AsSpan(actualSize).Fill(0xFF);
                nvmData = padded;
            }
        }

        var probe = await ProbeWriteChunkSize500Async(maxChunkSize, ct).ConfigureAwait(false);
        if (probe.IsFailure) return probe.Error!;
        var chunkSize = probe.Value;

        var total = nvmData.Length;
        for (var offset = 0; offset < total; offset += chunkSize)
        {
            var chunk = nvmData.Slice(offset, Math.Min(chunkSize, total - offset));
            var written = await ExternalNvmWriteBufferAsync((uint)offset, chunk, ct).ConfigureAwait(false);
            if (written.IsFailure) return written;
            progress?.Report((offset + chunk.Length, total));
        }
        return Result.Success();
    }

    private async Task<Result<int>> ProbeWriteChunkSize500Async(int? maxChunkSize, CancellationToken ct)
    {
        // There is no command for the largest chunk the Serial API supports: read the maximum and see what comes back.
        // A write needs 5 bytes more than a read response, so subtract 5.
        var initialChunkSize = Math.Min(maxChunkSize ?? DefaultNvmChunkSize500, ushort.MaxValue);
        var probe = await ExternalNvmReadBufferAsync(0, (ushort)initialChunkSize, ct).ConfigureAwait(false);
        if (probe.IsFailure) return probe.Error!;
        var chunkSize = probe.Value.Length - 5;
        if (chunkSize <= 0 && initialChunkSize > FallbackNvmChunkSize)
        {
            // Some SDK versions return nothing when the requested length is too large.
            probe = await ExternalNvmReadBufferAsync(0, FallbackNvmChunkSize, ct).ConfigureAwait(false);
            if (probe.IsFailure) return probe.Error!;
            chunkSize = probe.Value.Length - 5;
        }
        if (chunkSize <= 0)
            return Error.Conflict(ZWaveErrors.NvmFailed, "Cannot restore the NVM: the controller did not return a usable chunk size.");
        return chunkSize;
    }

    private async Task<Result> RestoreNvmRaw700Async(ReadOnlyMemory<byte> nvmData, IProgress<(int Written, int Total)>? progress, CancellationToken ct)
    {
        var ext = NvmAccess == NvmAccessKind.Extended700;
        var opened = await OpenNvm700Async(ext, ct).ConfigureAwait(false);
        if (opened.IsFailure) return opened.Error!;
        var size = opened.Value;

        Result result;
        Error? closeError;
        try
        {
            result = await WriteNvm700Async(ext, size, nvmData, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            closeError = await CloseNvm700Async(ext).ConfigureAwait(false);
        }
        return result.IsSuccess && closeError is not null ? closeError : result;
    }

    private async Task<Result<int>> ProbeWriteChunkSize700Async(bool ext, CancellationToken ct)
    {
        // There is no command for the largest chunk the Serial API supports. Writes take as much as a read returns;
        // when a read returns nothing, fall back to a safe (but slow) size.
        var probe = await ReadNvm700ChunkAsync(ext, 0, MaxNvmChunkSize700, ct).ConfigureAwait(false);
        if (probe.IsFailure) return probe.Error!;
        return probe.Value!.Data.Length is > 0 and var n ? n : FallbackNvmChunkSize;
    }

    // Runs between open and the final close.
    private async Task<Result> WriteNvm700Async(bool ext, int size, ReadOnlyMemory<byte> nvmData, IProgress<(int Written, int Total)>? progress,
        CancellationToken ct)
    {
        if (size != nvmData.Length)
            return Error.Validation(ZWaveErrors.NvmSizeMismatch, $"The NVM data has {nvmData.Length} bytes, but the NVM has {size} - cannot restore.");
        if (!ext && size > 0x1_0000)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"The NVM has {size} bytes, more than NVMOperations can address.");

        var probe = await ProbeWriteChunkSize700Async(ext, ct).ConfigureAwait(false);
        if (probe.IsFailure) return probe.Error!;
        var chunkSize = probe.Value;

        if (nvmData.Span[^1] != 0xFF)
            _log.Warning("Z-Wave: the last byte of the NVM backup is not 0xFF. On some controllers, restoring it erases the flash page after the NVM, which can hold the bootloader keys.");

        // Close the NVM and open it again for writing.
        if (await CloseNvm700Async(ext).ConfigureAwait(false) is { } closeError) return closeError;
        var reopened = await OpenNvm700Async(ext, ct).ConfigureAwait(false);
        if (reopened.IsFailure) return reopened.Error!;

        for (var offset = 0; offset < size; offset += chunkSize)
        {
            var chunk = nvmData.Slice(offset, Math.Min(chunkSize, size - offset));
            // Trimming the last chunk is safe: the earlier chunks already erased the last NVM page.
            var trimmed = TrimNvmWriteAtEnd(offset, chunk, size);
            var written = ext
                ? await ExternalNvmWriteBufferExtAsync((uint)offset, trimmed, ct).ConfigureAwait(false)
                : await ExternalNvmWriteBuffer700Async((ushort)offset, trimmed, ct).ConfigureAwait(false);
            if (written.IsFailure) return written.Error!;
            progress?.Report((offset + chunk.Length, size));
            if (written.Value) break;
        }
        return Result.Success();
    }

    /// <summary>
    /// Some versions of Silicon Labs' ZPAL erase the next flash page when a write ends exactly on a page boundary; for
    /// the last write that is the page after the NVM, which can hold the manufacturing tokens and bootloader keys. So
    /// trailing 0xFF bytes of the last write are dropped (at least one byte stays).
    /// </summary>
    /// <remarks>Ported from zwave-js <c>trimNVMWriteAtEnd</c> (controller/NVMIO.ts).</remarks>
    internal static ReadOnlyMemory<byte> TrimNvmWriteAtEnd(int offset, ReadOnlyMemory<byte> data, int nvmSize)
    {
        if (offset + data.Length != nvmSize) return data;
        var span = data.Span;
        var end = data.Length;
        while (end > 1 && span[end - 1] == 0xFF) end--;
        return data[..end];
    }

    // ── 500-series controller firmware update (OTW) ─────────────────────────

    /// <summary>
    /// <b>500 series only.</b> Updates the controller's own firmware: writes <paramref name="image"/> into the NVM's
    /// firmware update region in 64-byte blocks, lets the controller check its CRC-16, sets the NEWIMAGE marker and
    /// soft-resets the controller, whose bootloader then installs the image. Afterwards the controller is identified
    /// again. The radio is off while the image is written; no other transaction or network operation runs.
    /// <para>
    /// <b>Warning:</b> a wrong image (another chip, region or controller type) can make the controller unusable. The
    /// image is not checked here beyond the controller's CRC check. 700/800-series controllers are updated through
    /// their bootloader: they get <c>zwave.not_supported</c> here. <c>UpdateControllerFirmwareAsync</c> picks the method.
    /// </para>
    /// </summary>
    /// <param name="image">The firmware image (the raw bytes from the update file).</param>
    /// <param name="progress">
    /// Blocks written and the number of blocks; as in zwave-js the count stays one block behind until the CRC check
    /// succeeded, so (total, total) means the image was accepted.
    /// </param>
    /// <param name="cancellationToken">Cancels the update between blocks (the marker is not set then).</param>
    public async Task<Result> FirmwareUpdateOtw500Async(ReadOnlyMemory<byte> image, IProgress<(int Sent, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (image.IsEmpty) throw new ArgumentException("The firmware image is empty.", nameof(image));
        var ctx = Host.Context;
        if (NvmAccess != NvmAccessKind.Legacy500)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, "OTW updates of 700/800-series controllers go through the bootloader; use UpdateControllerFirmwareAsync.");
        if (ctx.SdkVersion is { } sdk && sdk < OtwMinSdk500)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"OTW updates need SDK 6.50 or newer; the controller runs {sdk}.");
        if (ctx.SupportedFunctions is { } functions && !functions.Contains(FunctionType.FirmwareUpdateNvm))
            return Error.Validation(DeviceProtocolsErrors.NotSupported, "The controller does not support FirmwareUpdateNVM.");

        var r = await RunNvmExclusiveAsync<bool>(async ct =>
        {
            _log.Info("Z-Wave: beginning the controller firmware update");
            var init = await FirmwareUpdateNvmInitAsync(ct).ConfigureAwait(false);
            if (init.IsFailure) return init.Error!;
            if (!init.Value) return Error.Validation(DeviceProtocolsErrors.NotSupported, "This controller does not support firmware updates.");

            // Avoid interruption by incoming messages.
            var turnedRadioOff = await SetRadioAsync(false, ct).ConfigureAwait(false);
            try
            {
                var numFragments = (image.Length + OtwBlockSize - 1) / OtwBlockSize;
                for (var fragment = 0; fragment < numFragments; fragment++)
                {
                    var offset = fragment * OtwBlockSize;
                    var data = image.Slice(offset, Math.Min(OtwBlockSize, image.Length - offset));
                    var written = await FirmwareUpdateNvmWriteAsync((uint)offset, data, ct).ConfigureAwait(false);
                    if (written.IsFailure) return written.Error!;
                    progress?.Report((fragment, numFragments));
                }

                var valid = await FirmwareUpdateNvmIsValidCrc16Async(ct).ConfigureAwait(false);
                if (valid.IsFailure) return valid.Error!;
                if (!valid.Value) return Error.Conflict(ZWaveErrors.OtwFailed, "The firmware image is invalid (CRC check failed).");
                progress?.Report((numFragments, numFragments));

                var marked = await FirmwareUpdateNvmSetNewImageAsync(true, ct).ConfigureAwait(false);
                if (marked.IsFailure) return marked.Error!;
            }
            finally
            {
                if (turnedRadioOff) await SetRadioAsync(true, CancellationToken.None).ConfigureAwait(false);
            }

            // 500-series sticks MUST be soft-reset to activate the new firmware.
            _log.Info("Z-Wave: firmware written; restarting the controller to activate it");
            var restart = await RestartControllerAsync().ConfigureAwait(false);
            return restart.IsFailure ? restart.Error! : Result<bool>.Success(true);
        }, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    // Runs work with no network operation and no other transaction (the controller-exclusive task group in zwave-js).
    private async Task<Result<T>> RunNvmExclusiveAsync<T>(Func<CancellationToken, Task<Result<T>>> work, CancellationToken ct)
    {
        if (!await _networkLock.WaitAsync(0, ct).ConfigureAwait(false))
            return Error.Conflict(DeviceProtocolsErrors.Busy, "Another network operation is running.");
        try
        {
            IDisposable slot;
            try
            {
                slot = await _gate.AcquireAsync(MessagePriority.Controller, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The NVM operation was cancelled while queued.");
            }
            using (slot)
                return await work(ct).ConfigureAwait(false);
        }
        finally
        {
            _networkLock.Release();
        }
    }

    // Sends a command whose failure status means "NVM operation failed", with the reason zwave-js gives.
    private async Task<Result<TResponse>> SendNvmAsync<TResponse>(SerialApiRequest<TResponse> request, string failure, CancellationToken ct)
        where TResponse : class, ISerialApiMessage
    {
        var executed = await Host.ExecuteAsync(request, ct).ConfigureAwait(false);
        if (executed.IsFailure) return executed.Error!;
        var result = executed.Value!;
        if (result.Response is not TResponse response)
            return Error.Validation(DeviceProtocolsErrors.Invalid, $"{request} returned no {typeof(TResponse).Name}.");
        if (result.Status == SerialCommandStatus.Ok) return response;
        var status = response switch
        {
            NvmOperationsResponse n => n.Status,
            ExtendedNvmOperationsResponse e => e.Status,
            _ => NvmOperationStatus.Error,
        };
        var reason = status switch
        {
            NvmOperationStatus.OperationInterference => ": interference between read and write operation.",
            NvmOperationStatus.OperationMismatch => ": wrong operation requested.",
            NvmOperationStatus.SubCommandNotSupported => ": sub-command not supported.",
            _ => ".",
        };
        return Error.Conflict(ZWaveErrors.NvmFailed, failure + reason);
    }

    private async Task<Result<int>> OpenNvm700Async(bool ext, CancellationToken ct)
    {
        if (!ext) return await ExternalNvmOpenAsync(ct).ConfigureAwait(false);
        var r = await ExternalNvmOpenExtAsync(ct).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Size <= int.MaxValue
            ? (int)r.Value.Size
            : Error.Validation(DeviceProtocolsErrors.NotSupported, $"The NVM reports {r.Value.Size} bytes, more than can be backed up.");
    }

    private Task<Result<NvmReadResult>> ReadNvm700ChunkAsync(bool ext, int offset, byte length, CancellationToken ct) =>
        ext ? ExternalNvmReadBufferExtAsync((uint)offset, length, ct) : ExternalNvmReadBuffer700Async((ushort)offset, length, ct);

    // Closes without cancellation, so a cancelled operation still leaves the NVM closed. Returns the error, if any.
    private async Task<Error?> CloseNvm700Async(bool ext)
    {
        var closed = ext
            ? await ExternalNvmCloseExtAsync(CancellationToken.None).ConfigureAwait(false)
            : await ExternalNvmCloseAsync(CancellationToken.None).ConfigureAwait(false);
        if (closed.IsSuccess) return null;
        _log.Warning($"Z-Wave: closing the NVM failed: {closed.Error!.Message}");
        return closed.Error;
    }

    // zwave-js Controller.toggleRF: errors are logged and reported as false.
    private async Task<bool> SetRadioAsync(bool enabled, CancellationToken ct)
    {
        var r = await Host.SendAsync(new NvmSetRfReceiveModeRequest(enabled), ct).ConfigureAwait(false);
        if (r.IsSuccess) return true;
        _log.Warning($"Z-Wave: turning the radio {(enabled ? "on" : "off")} failed: {r.Error!.Message}");
        return false;
    }

    // zwave-js Controller.stopWatchdog: only when the controller lists the function; errors are logged. It is started again
    // afterwards when the application wants it.
    private async Task PauseWatchdogAsync(CancellationToken ct)
    {
        if (Host.Context.SupportedFunctions?.Contains(FunctionType.StopWatchdog) != true) return;
        var r = await Host.ExecuteAsync(new StopWatchdogRequest(), ct).ConfigureAwait(false);
        if (r.IsFailure) _log.Warning($"Z-Wave: stopping the hardware watchdog failed: {r.Error!.Message}");
    }

    /// <summary>
    /// Soft-resets the controller and waits until it talks Serial API again (zwave-js <c>softResetInternal</c> +
    /// <c>ensureSerialAPI</c>): <c>SerialApiStarted</c>, else polling <c>GetControllerVersion</c>. The node ID type
    /// falls back to 8 bit; 16-bit node IDs are switched on again when they were on.
    /// </summary>
    internal async Task<Result> SoftResetControllerAsync(CancellationToken ct)
    {
        var wasLong = Host.Context.NodeIdType == NodeIdType.Long;
        using var started = Host.Subscribe(m => m.Type == MessageType.Request && m.Function == FunctionType.SerialApiStarted);
        var reset = await Host.ExecuteAsync(new SoftResetRequest(), ct).ConfigureAwait(false);
        if (reset.IsFailure)
        {
            // An unresponsive controller is fatal; anything else may still have restarted it.
            if (reset.Error!.Code == ZWaveErrors.AckTimeout) return reset.Error;
            _log.Warning($"Z-Wave: soft reset failed: {reset.Error.Message}");
        }
        Host.Context.NodeIdType = NodeIdType.Short;
        Context.NodeIdType = NodeIdType.Short;

        if (await started.ReadAsync(Host.Timeouts.SerialApiStarted, ct).ConfigureAwait(false) is null)
        {
            var alive = false;
            for (var attempt = 0; attempt < 3 && !alive; attempt++)
                alive = (await Host.SendAsync(new GetControllerVersionRequest(), ct).ConfigureAwait(false)).IsSuccess;
            if (!alive) return Error.Unavailable(ZWaveErrors.ControllerRestartFailed, "The Serial API did not respond after the soft reset.");
        }

        if (wasLong)
        {
            var lr = await Host.SendAsync(new SerialApiSetupSetNodeIdTypeRequest(NodeIdType.Long), ct).ConfigureAwait(false);
            if (lr.IsSuccess)
            {
                Host.Context.NodeIdType = NodeIdType.Long;
                Context.NodeIdType = NodeIdType.Long;
            }
            else
            {
                _log.Warning($"Z-Wave: could not switch back to 16-bit node IDs after the soft reset: {lr.Error!.Message}");
            }
        }
        await ConfigureControllerAsync(ct).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// After the NVM or firmware changed: soft reset, then read the controller again and forget the known nodes
    /// (zwave-js <c>softResetAndRestart</c>, which re-creates the controller and re-interviews everything).
    /// </summary>
    private async Task<Result> RestartControllerAsync()
    {
        var reset = await SoftResetControllerAsync(CancellationToken.None).ConfigureAwait(false);
        if (reset.IsFailure) return reset;

        ushort ownNodeId;
        if (Identity is not null)
        {
            var id = await ControllerIdentity.QueryAsync(Host, CancellationToken.None).ConfigureAwait(false);
            if (id.IsFailure) return id.Error!;
            Identity = id.Value!;
            ownNodeId = Identity.OwnNodeId;
            Context.HomeId = Identity.HomeId;
        }
        else
        {
            var id = await Host.SendAsync(new GetControllerIdRequest(), CancellationToken.None).ConfigureAwait(false);
            if (id.IsFailure) return id.Error!;
            Host.Context.HomeId = id.Value!.HomeId;
            Host.Context.OwnNodeId = id.Value.OwnNodeId;
            ownNodeId = id.Value.OwnNodeId;
            Context.HomeId = id.Value.HomeId;
        }
        Context.OwnNodeId = ownNodeId;
        if (Context.SecurityManagerS0 is { } s0) s0.OwnNodeId = ownNodeId;
        Context.NodeIdType = Host.Context.NodeIdType;

        _nodes.Clear();
        if (Identity is not null)
            foreach (var n in Identity.AllNodeIds) GetOrAddNode(n);
        return Result.Success();
    }
}
