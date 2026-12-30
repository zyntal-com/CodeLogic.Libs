using CL.DeviceProtocols.Protocols.ZWave.Nvm;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// NVM restore with conversion, and changes to single values. Ported from zwave-js controller/Controller.ts (restoreNVM, nvm).
public sealed partial class ZWaveDriver
{
    /// <summary>
    /// <b>DESTRUCTIVE.</b> Restores a backup from any 500, 700 or 800-series controller on this one. The controller's present
    /// NVM is read first; when the backup has another format, it is converted to the controller's own
    /// (<see cref="NvmConverter.Migrate"/>). Then it is written and the controller restarted, which replaces the
    /// controller's network (home ID, node list, routes, its own node ID) with the one in the backup.
    /// <para>
    /// Nothing is written when the present NVM cannot be read or the backup cannot be converted: 500-series controllers need
    /// SDK 6.61 or newer, and the firmware's NVM format must be known. <b>Warning:</b> when both the backup and the present
    /// NVM have an unknown format, the backup is written without any check but that of its size. A failure or power loss part
    /// way through writing leaves the NVM half written and can make the controller unusable: keep a backup of its own NVM
    /// (<see cref="BackupNvmRawAsync"/>).
    /// </para>
    /// <para>
    /// The security keys are not in the NVM; the application needs the keys of the backed up network. The radio is off and
    /// the watchdog stopped meanwhile, and no other transaction or network operation runs. Afterwards every known node is
    /// forgotten, as with <see cref="RestoreNvmRawAsync"/>. Two controllers with the same network must not run at once.
    /// </para>
    /// </summary>
    /// <param name="nvmData">The backup, as from <see cref="BackupNvmRawAsync"/>.</param>
    /// <param name="convertProgress">Bytes of the present NVM read so far and its size. Called on the reading task.</param>
    /// <param name="restoreProgress">Bytes written so far and the total, after every chunk. Called on the writing task.</param>
    /// <param name="options">What to take over from the backup; by default everything.</param>
    /// <param name="maxChunkSize">Largest chunk to request when reading, and on the 500 series also when writing; see <see cref="BackupNvmRawAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the restore. Once writing has started, that leaves the NVM half written.</param>
    public async Task<Result> RestoreNvmAsync(ReadOnlyMemory<byte> nvmData, IProgress<(int Read, int Total)>? convertProgress = null,
        IProgress<(int Written, int Total)>? restoreProgress = null, NvmMigrateOptions? options = null, int? maxChunkSize = null,
        CancellationToken cancellationToken = default)
    {
        if (maxChunkSize is <= 0) throw new ArgumentOutOfRangeException(nameof(maxChunkSize), "The chunk size must be positive.");
        if (nvmData.IsEmpty) return Error.Validation(ZWaveErrors.NvmSizeMismatch, "The NVM data is empty.");
        return await ChangeNvmAsync("restore", convertProgress, maxChunkSize, present =>
        {
            _log.Info("Z-Wave: converting the NVM backup to the format of the controller");
            var converted = NvmConverter.Migrate(nvmData, present, options);
            if (converted.IsFailure) return converted.Error!;
            var data = converted.Value!;
            // The 500 series takes a shorter image; RestoreNvmRaw500Async checks that one.
            if (NvmAccess != NvmAccessKind.Legacy500 && data.Length != present.Length)
                return Error.Validation(ZWaveErrors.NvmSizeMismatch, $"The converted NVM has {data.Length} bytes, but the NVM has {present.Length} - cannot restore.");
            return Result<Func<CancellationToken, Task<Result>>?>.Success(ct =>
            {
                _log.Warning("Z-Wave: restoring the NVM; the controller's network will be replaced");
                return NvmAccess == NvmAccessKind.Legacy500
                    ? RestoreNvmRaw500Async(data, restoreProgress, maxChunkSize, ct)
                    : RestoreNvmRaw700Async(data, restoreProgress, ct);
            });
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <b>Can be destructive.</b> Changes single values or files in the controller's NVM: reads the whole NVM, lets
    /// <paramref name="edit"/> change it, then writes only what changed and restarts the controller, so it uses the new
    /// values. Wrong values can break the network or make the controller unusable; make a backup first
    /// (<see cref="BackupNvmRawAsync"/>). To only read values, open a backup with <see cref="NvmEditor.Open"/>.
    /// <para>
    /// Nothing is written when <paramref name="edit"/> fails or throws, or changes nothing. The radio is off and the watchdog
    /// stopped meanwhile, and no other transaction or network operation runs. After a change every known node is
    /// forgotten, as with <see cref="RestoreNvmRawAsync"/>.
    /// </para>
    /// </summary>
    /// <param name="edit">Makes the changes. <see cref="NvmEditor.Commit"/> is called afterwards; do not send commands from here.</param>
    /// <param name="progress">Bytes of the NVM read so far and its size. Called on the reading task.</param>
    /// <param name="maxChunkSize">Largest chunk to request; see <see cref="BackupNvmRawAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the edit. Once writing has started, that leaves the changes half written.</param>
    public async Task<Result> EditNvmAsync(Func<NvmEditor, Result> edit, IProgress<(int Read, int Total)>? progress = null, int? maxChunkSize = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (maxChunkSize is <= 0) throw new ArgumentOutOfRangeException(nameof(maxChunkSize), "The chunk size must be positive.");
        return await ChangeNvmAsync("change", progress, maxChunkSize, present =>
        {
            var opened = NvmEditor.Open(present);
            if (opened.IsFailure) return opened.Error!;
            var editor = opened.Value!;
            var edited = edit(editor);
            if (edited.IsFailure) return edited.Error!;
            var committed = editor.Commit();
            if (committed.IsFailure) return committed.Error!;
            return editor.Writes.Count == 0
                ? Result<Func<CancellationToken, Task<Result>>?>.Success(null)
                : Result<Func<CancellationToken, Task<Result>>?>.Success(ct => WriteNvmChangesAsync(editor, maxChunkSize, ct));
        }, cancellationToken).ConfigureAwait(false);
    }

    // Reads the present NVM with the radio off, lets prepare work out what to write (null: nothing), writes it and restarts
    // the controller. When anything fails before writing, the controller keeps its NVM.
    private async Task<Result> ChangeNvmAsync(string action, IProgress<(int Read, int Total)>? progress, int? maxChunkSize,
        Func<byte[], Result<Func<CancellationToken, Task<Result>>?>> prepare, CancellationToken cancellationToken)
    {
        var r = await RunNvmExclusiveAsync<bool>(async ct =>
        {
            if (!await SetRadioAsync(false, ct).ConfigureAwait(false))
                return Error.Conflict(DeviceProtocolsErrors.Refused, $"Could not turn off the Z-Wave radio to {action} the NVM.");
            await PauseWatchdogAsync(ct).ConfigureAwait(false);

            var read = false;
            var written = false;
            Error? failure = null;
            try
            {
                var present = NvmAccess == NvmAccessKind.Legacy500
                    ? await BackupNvmRaw500Async(progress, maxChunkSize, ct).ConfigureAwait(false)
                    : await BackupNvmRaw700Async(progress, maxChunkSize, ct).ConfigureAwait(false);
                if (present.IsFailure)
                {
                    failure = present.Error;
                }
                else
                {
                    read = true;
                    var prepared = prepare(present.Value!);
                    if (prepared.IsFailure)
                    {
                        failure = prepared.Error;
                    }
                    else if (prepared.Value is { } write && !ct.IsCancellationRequested)
                    {
                        written = true;
                        var result = await write(ct).ConfigureAwait(false);
                        if (result.IsFailure) failure = result.Error;
                    }
                    else if (ct.IsCancellationRequested)
                    {
                        failure = Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The NVM operation was cancelled; nothing was written.");
                    }
                }
            }
            finally
            {
                // 7.x SDKs do not close the NVM properly after reading: restart the stick when nothing was written. After a
                // write that failed it keeps running, so the restore can be tried again before it starts from that NVM.
                if (NvmAccess != NvmAccessKind.Legacy500 && read && !written)
                {
                    var reset = await SoftResetControllerAsync(CancellationToken.None).ConfigureAwait(false);
                    if (reset.IsFailure) _log.Warning($"Z-Wave: soft reset after reading the NVM failed: {reset.Error!.Message}");
                }
                await SetRadioAsync(true, CancellationToken.None).ConfigureAwait(false);
                await RestartWatchdogAsync().ConfigureAwait(false);
            }
            if (failure is not null)
            {
                _log.Error($"Z-Wave: failed to {action} the NVM{(written ? "" : " (nothing was written)")}: {failure.Message}");
                return failure;
            }
            if (!written) return true;

            _log.Info("Z-Wave: NVM written; restarting the controller to activate it");
            var restart = await RestartControllerAsync().ConfigureAwait(false);
            return restart.IsFailure ? restart.Error! : Result<bool>.Success(true);
        }, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    // Repeats the writes of an edit on the controller, in the same order.
    private async Task<Result> WriteNvmChangesAsync(NvmEditor editor, int? maxChunkSize, CancellationToken ct)
    {
        if (NvmAccess == NvmAccessKind.Legacy500)
        {
            var probe = await ProbeWriteChunkSize500Async(maxChunkSize, ct).ConfigureAwait(false);
            if (probe.IsFailure) return probe.Error!;
            return await WriteChunksAsync(probe.Value, (offset, chunk) => ExternalNvmWriteBufferAsync((uint)offset, chunk, ct)).ConfigureAwait(false);
        }

        // Some firmware erases the next flash page when a write ends exactly at the end of a page (see TrimNvmWriteAtEnd). The
        // unused end of a page can be left out, but when a file reaches it, only writing everything in order is safe.
        if (editor.Writes.Any(w => EndsPage(w.Offset + w.Data.Length) && w.Data[^1] != 0xFF))
            return await RestoreNvmRaw700Async(editor.ToArray(), null, ct).ConfigureAwait(false);

        var ext = NvmAccess == NvmAccessKind.Extended700;
        var opened = await OpenNvm700Async(ext, ct).ConfigureAwait(false);
        if (opened.IsFailure) return opened.Error!;
        Result result;
        Error? closeError;
        try
        {
            result = await WriteAsync().ConfigureAwait(false);
        }
        finally
        {
            closeError = await CloseNvm700Async(ext).ConfigureAwait(false);
        }
        return result.IsSuccess && closeError is not null ? closeError : result;

        bool EndsPage(int offset) => offset % editor.PageSize == 0;

        async Task<Result> WriteAsync()
        {
            var chunkSize = await ProbeWriteChunkSize700Async(ext, ct).ConfigureAwait(false);
            if (chunkSize.IsFailure) return chunkSize.Error!;
            // Close the NVM and open it again for writing.
            if (await CloseNvm700Async(ext).ConfigureAwait(false) is { } error) return error;
            var reopened = await OpenNvm700Async(ext, ct).ConfigureAwait(false);
            if (reopened.IsFailure) return reopened.Error!;

            // The flash is written in words of 4 bytes. All writes start at one; what they do not fill stays 0xFF.
            return await WriteChunksAsync(Math.Max(4, chunkSize.Value & ~3), async (offset, chunk) =>
            {
                var words = new byte[(chunk.Length + 3) & ~3];
                words.AsSpan().Fill(0xFF);
                chunk.CopyTo(words);
                // Trimming is safe: the page was erased before, or the bytes were never written.
                var end = offset + words.Length;
                var data = EndsPage(end) ? TrimNvmWriteAtEnd(offset, words, end) : words;
                var written = ext
                    ? await ExternalNvmWriteBufferExtAsync((uint)offset, data, ct).ConfigureAwait(false)
                    : await ExternalNvmWriteBuffer700Async((ushort)offset, data, ct).ConfigureAwait(false);
                return written.IsFailure ? written.Error! : Result.Success();
            }).ConfigureAwait(false);
        }

        async Task<Result> WriteChunksAsync(int chunkSize, Func<int, ReadOnlyMemory<byte>, Task<Result>> write)
        {
            foreach (var (start, data) in editor.Writes)
            {
                for (var offset = 0; offset < data.Length; offset += chunkSize)
                {
                    var written = await write(start + offset, data.AsMemory(offset, Math.Min(chunkSize, data.Length - offset))).ConfigureAwait(false);
                    if (written.IsFailure) return written;
                }
            }
            return Result.Success();
        }
    }
}
