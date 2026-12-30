using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

/// <summary>
/// The language of Silicon Labs sticks (EZSP, UG100): one command at a time, each with an answer, and callbacks in between. The layout of some frames depends on the
/// version of the protocol, which <see cref="NegotiateAsync"/> finds out.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/ember/ezsp/ezsp.ts</c>.</remarks>
internal sealed class EzspClient : IAsyncDisposable
{
    /// <summary>The versions of the protocol that are known: EmberZNet 7.4 up to 9.</summary>
    public const int OldestVersion = 13, NewestVersion = 19;

    private const byte ZigbeePro = 2;
    private readonly AshLink _line;
    private readonly ILogger _log;
    private readonly EmberTimings _timings;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Lock _gate = new();
    private TaskCompletionSource<Result<ZigbeeReader>>? _answer;
    private bool _versionSent;
    private byte _sequence;

    public EzspClient(AshLink line, ILogger log, EmberTimings timings)
    {
        (_line, _log, _timings) = (line, log, timings);
        line.Received += OnFrame;
        line.Failed += OnFailed;
    }

    /// <summary>The version of the protocol that is spoken.</summary>
    public int Version { get; private set; }

    /// <summary>A callback came in. Raised by the loop that reads, so it must not wait for a command.</summary>
    public event Action<EzspId, ZigbeeReader>? Callback;

    /// <summary>The stick is gone. Every command that waits has failed already. Raised once.</summary>
    public event Action<string>? Lost;

    /// <summary>Agrees on a version of the protocol. It must be the first command.</summary>
    public async Task<Result> NegotiateAsync(CancellationToken ct)
    {
        var asked = await AskVersionAsync(NewestVersion, ct).ConfigureAwait(false);
        if (asked.IsFailure) return asked.Error!;
        var (version, type) = asked.Value;
        if (version < OldestVersion)
            return Error.Validation(ZigbeeErrors.FirmwareNotSupported, $"The firmware of the stick is too old: it speaks version {version} of EZSP, and {OldestVersion} is the oldest that works. Update it to EmberZNet 7.4 or later.");
        if (version > NewestVersion)
            return Error.Validation(ZigbeeErrors.FirmwareNotSupported, $"The firmware of the stick is newer than this library: it speaks version {version} of EZSP, and {NewestVersion} is the newest that is known. Update the library, or put an older firmware on the stick.");
        if (type != ZigbeePro) return Error.Validation(ZigbeeErrors.FirmwareNotSupported, $"The stick has a firmware for something else than Zigbee (stack type {type}).");
        if (version != NewestVersion)
        {
            asked = await AskVersionAsync(version, ct).ConfigureAwait(false);
            if (asked.IsFailure) return asked.Error!;
        }
        Version = version;
        return Result.Success();
    }

    private Task<Result<(byte Version, byte Type)>> AskVersionAsync(int version, CancellationToken ct) => AskAsync(EzspId.Version, w => w.Byte((byte)version), r =>
    {
        var answer = (r.ReadByte(), r.ReadByte());
        r.Skip(2); // the version of the stack, which GetValue tells better
        return answer;
    }, ct);

    /// <summary>Sends a command, and reads its answer.</summary>
    /// <param name="id">The command.</param>
    /// <param name="write">Writes its parameters, or null.</param>
    /// <param name="read">Reads the answer.</param>
    /// <param name="ct">Stops waiting.</param>
    public async Task<Result<T>> AskAsync<T>(EzspId id, Action<ZigbeeWriter>? write, Func<ZigbeeReader, T> read, CancellationToken ct)
    {
        try
        {
            await _turn.WaitAsync(ct).ConfigureAwait(false);
            // From here on the stick answers, whether the caller still waits or not. The next command has to wait for that.
            var answer = await ExchangeAsync(id, write).WaitAsync(ct).ConfigureAwait(false);
            return answer.IsFailure ? answer.Error! : Result<T>.Success(read(answer.Value!)); // also when that is null
        }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
        catch (ZigbeeFormatException ex) { return Error.Validation(ZigbeeErrors.FrameInvalid, $"The answer of the stick to {id} cannot be read: {ex.Message}"); }
    }

    /// <summary>Sends a command whose answer is only a status.</summary>
    /// <param name="id">The command.</param>
    /// <param name="write">Writes its parameters, or null.</param>
    /// <param name="isEzsp">Whether older firmware answers with a status of the protocol and not of the stack.</param>
    /// <param name="ct">Stops waiting.</param>
    public Task<Result<SlStatus>> StatusAsync(EzspId id, Action<ZigbeeWriter>? write, bool isEzsp, CancellationToken ct) => AskAsync(id, write, r => ReadStatus(r, isEzsp), ct);

    /// <summary>Reads a status: one byte before version 14, and four since.</summary>
    public SlStatus ReadStatus(ZigbeeReader reader, bool isEzsp = false)
    {
        if (Version >= 14) return (SlStatus)reader.ReadUInt32();
        var status = reader.ReadByte();
        return status == 0 ? SlStatus.Ok : isEzsp ? SlStatus.EzspError : SlStatusExtensions.FromEmber(status);
    }

    private async Task<Result<ZigbeeReader>> ExchangeAsync(EzspId id, Action<ZigbeeWriter>? write)
    {
        try
        {
            var frame = new ZigbeeWriter().Byte(++_sequence).Byte(0);
            // The very first command has the old short header, which every version understands.
            if (_versionSent) frame.Byte(1).UInt16((ushort)id);
            else frame.Byte((byte)id);
            _versionSent = true;
            write?.Invoke(frame);
            var answer = new TaskCompletionSource<Result<ZigbeeReader>>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) _answer = answer;
            var sent = _line.Send(frame.ToArray());
            if (sent.IsFailure) return sent.Error!;
            return await answer.Task.WaitAsync(_timings.Answer).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _line.Fail($"The stick did not answer the command {id}.");
            return Error.Timeout(DeviceProtocolsErrors.Timeout, $"The stick did not answer the command {id}.");
        }
        finally
        {
            lock (_gate) _answer = null;
            _turn.Release();
        }
    }

    private void OnFrame(byte[] bytes)
    {
        try
        {
            var reader = new ZigbeeReader(bytes);
            reader.ReadByte(); // the sequence number
            var control = reader.ReadByte();
            // The long header has its format in the next byte; only the answer to the first command has the short one.
            EzspId id;
            if ((reader.Peek() & 3) == 1)
            {
                reader.Skip(1);
                id = (EzspId)reader.ReadUInt16();
            }
            else id = (EzspId)reader.ReadByte();
            if ((control & 0x80) == 0 || (control & 0x02) != 0) throw new ZigbeeFormatException($"The frame {id} was cut off, or is no answer.");
            if ((control & 0x01) != 0) _log.Warning("Zigbee: the stick has no memory left for more messages; the network is too busy");
            if ((control & 0x10) != 0)
            {
                Callback?.Invoke(id, reader);
                return;
            }
            Finish(id == EzspId.InvalidCommand ? Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick does not know the command, or not now (0x{reader.ReadByte():X2}).") : reader);
        }
        catch (ZigbeeFormatException ex)
        {
            _log.Debug($"Zigbee: a frame of the stick cannot be read: {ex.Message}");
        }
    }

    private void Finish(Result<ZigbeeReader> answer)
    {
        TaskCompletionSource<Result<ZigbeeReader>>? waiting;
        lock (_gate) waiting = _answer;
        waiting?.TrySetResult(answer);
    }

    private void OnFailed(string reason)
    {
        Finish(Error.Unavailable(DeviceProtocolsErrors.NotConnected, reason));
        Lost?.Invoke(reason);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _line.DisposeAsync().ConfigureAwait(false);
        Finish(Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The stick was closed."));
    }
}
