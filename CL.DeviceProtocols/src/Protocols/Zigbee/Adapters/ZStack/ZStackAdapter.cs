using System.Collections.Concurrent;
using System.Globalization;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

/// <summary>
/// A stick with a chip of Texas Instruments and the firmware Z-Stack: 3.x.0 (CC1352, CC2652), 3.0.x (CC2530, CC2531, CC2538) or the old 1.2.
/// </summary>
/// <remarks>
/// <para>Ported from zigbee-herdsman <c>adapter/z-stack</c>.</para>
/// <para>
/// A few sticks (e.g. the zzh-p) only leave their bootloader when DTR and RTS are switched in a certain order. That is not possible over <see cref="IByteTransport"/>:
/// such a stick has to be plugged in again.
/// </para>
/// </remarks>
public sealed partial class ZStackAdapter : ZigbeeAdapter
{
    // What the version command calls the three.
    private const byte V12 = 0, V3x0 = 1, V30x = 2;

    private readonly Znp _znp;
    private readonly ZStackMemory _memory;
    private readonly ZStackTimings _times;
    private readonly ConcurrentDictionary<ushort, DateTimeOffset> _routesLookedFor = new();
    private byte _product;
    private uint _revision;
    private IeeeAddress _address;
    private StoredNetwork? _stored;
    private bool _hasLight = true;
    private volatile bool _runs;
    private int _lost;

    /// <summary>Creates the adapter. Nothing is opened yet.</summary>
    /// <param name="transport">The connection. The adapter owns it.</param>
    /// <param name="log">The log.</param>
    public ZStackAdapter(IByteTransport transport, ILogger log) : this(transport, log, new ZStackTimings()) { }

    internal ZStackAdapter(IByteTransport transport, ILogger log, ZStackTimings times) : base(transport, log)
    {
        _times = times;
        _znp = new Znp(Transport, times, Log) { Handler = OnEventAsync };
        _znp.Lost += Lose;
        _memory = new ZStackMemory(_znp);
    }

    /// <inheritdoc/>
    public override string Kind => AdapterKinds.ZStack;

    /// <inheritdoc/>
    /// <remarks>16 with Z-Stack 3.x.0. The older chips have little memory: 2.</remarks>
    public override int MaxConcurrent => _product == V3x0 ? 16 : 2;

    /// <inheritdoc/>
    public override bool IsRunning => _znp.IsOpen;

    private bool Is3 => _product != V12;

    private ushort ConfiguredItem => Is3 ? NvItem.Configured3 : NvItem.Configured12;

    // The one place where a failed step becomes a result.
    private static async Task<Result<T>> TryAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try { return await action().ConfigureAwait(false); }
        catch (ZnpException ex) { return ex.Error; }
        catch (ZigbeeFormatException ex) { return Error.Validation(ZigbeeErrors.FrameInvalid, $"The stick sent something that cannot be: {ex.Message}"); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
    }

    private static async Task<Result> TryAsync(Func<Task> action, CancellationToken ct)
    {
        var r = await TryAsync(async () => { await action().ConfigureAwait(false); return true; }, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    // ── Opening ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override async Task<Result<AdapterInfo>> OpenAsync(CancellationToken cancellationToken)
    {
        var opened = await _znp.OpenAsync(cancellationToken).ConfigureAwait(false);
        return opened.IsFailure ? opened.Error! : await TryAsync(() => IdentifyAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<AdapterInfo> IdentifyAsync(CancellationToken ct)
    {
        await WakeAsync(ct).ConfigureAwait(false);
        await ReadVersionAsync(ct).ConfigureAwait(false);
        _address = new ZigbeeReader(await _znp.RequestAsync(MtSystem.Sys, Mt.SysGetAddress, [], ct).ConfigureAwait(false)).ReadIeee();
        await _memory.InitializeAsync(_product == V3x0, ct).ConfigureAwait(false);
        _stored = await ReadStoredAsync(ct).ConfigureAwait(false);
        var name = _product switch { V3x0 => "3.x.0", V30x => "3.0.x", _ => "1.2" };
        return new AdapterInfo(_address, _revision == 0 ? $"Z-Stack {name}" : string.Create(CultureInfo.InvariantCulture, $"Z-Stack {name}, {_revision}"), _stored);
    }

    // A CC2530 or CC2531 waits in its bootloader for a while after it got power; this byte ends that.
    private async Task WakeAsync(CancellationToken ct)
    {
        if (await PingAsync(_times.BootloaderPing, ct).ConfigureAwait(false) is null) return;
        await _znp.WriteRawAsync([0xEF]).ConfigureAwait(false);
        await Task.Delay(_times.BootloaderStart, ct).ConfigureAwait(false);
        ZnpException? failed = null;
        for (var i = 0; i < 3; i++) if ((failed = await PingAsync(_times.Ping, ct).ConfigureAwait(false)) is null) return;
        throw new ZnpException(Error.Unavailable(DeviceProtocolsErrors.Unreachable, "The stick does not answer like one with Z-Stack.", failed!.Error.Message));
    }

    private async Task<ZnpException?> PingAsync(TimeSpan timeout, CancellationToken ct)
    {
        try { await _znp.RequestAsync(MtSystem.Sys, Mt.SysPing, [], ct, timeout).ConfigureAwait(false); return null; }
        catch (ZnpException ex) when (ex.Error.Code == DeviceProtocolsErrors.Timeout) { return ex; }
    }

    private async Task ReadVersionAsync(CancellationToken ct)
    {
        byte[] answer;
        // Old firmware does not know the question, and is Z-Stack 1.2.
        try { answer = await _znp.RequestAsync(MtSystem.Sys, Mt.SysVersion, [], ct).ConfigureAwait(false); }
        catch (ZnpException ex) when (ex.Error.Code is DeviceProtocolsErrors.Timeout or DeviceProtocolsErrors.NotSupported) { return; }
        var r = new ZigbeeReader(answer);
        r.Skip(1);
        _product = r.ReadByte();
        r.Skip(3);
        _revision = r.Remaining >= 4 ? r.ReadUInt32() : 0; // the date it was built; not in old ones
        if (_product > V30x) throw new ZnpException(Error.Validation(ZigbeeErrors.FirmwareNotSupported, $"The firmware of the stick is of a kind that is not known: product {_product}."));
    }

    // Other programs (Zigbee2MQTT, Home Assistant) leave the same mark when they are done.
    private async Task<StoredNetwork?> ReadStoredAsync(CancellationToken ct) =>
        await _memory.ReadAsync(ConfiguredItem, ct).ConfigureAwait(false) is [0x55, ..] && await _memory.ReadAsync(NvItem.Network, NvLayout.Network, ct).ConfigureAwait(false) is { } nib && NvFields.IsThere(nib)
            ? NvFields.Network(nib) : null;

    // ── Other things ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override Task<Result> PermitJoinAsync(byte seconds, CancellationToken cancellationToken) => TryAsync(async () =>
    {
        using var answer = _znp.WaitFor(f => f.Is(MtSystem.Zdo, Mt.ZdoPermitJoinAnswer) && f.Reader().ReadUInt16() == ZigbeeIds.Coordinator);
        await SendZdoCoreAsync(ZigbeeIds.Coordinator, 0x0036, [Math.Min(seconds, (byte)254), 1], cancellationToken).ConfigureAwait(false);
        var done = await answer.WaitAsync(_times.ZdoAnswer, "The stick did not tell whether devices can join.", cancellationToken).ConfigureAwait(false);
        if (done.Data[2] != 0) throw new ZnpException(Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick does not let devices join: {Znp.Describe((ZnpStatus)done.Data[2])}."));
        await LightAsync(seconds > 0, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    // The light is on while devices can join. Newer firmware does that itself, and whether an older one can is only known after trying.
    private async Task LightAsync(bool on, CancellationToken ct)
    {
        if (!_hasLight || _revision >= 20211029 || (_product == V3x0 && _revision < 20210430)) return;
        try { await _znp.CommandAsync(MtSystem.Util, Mt.UtilLight, [3, on ? (byte)1 : (byte)0], ct, timeout: _times.Light).ConfigureAwait(false); }
        catch (ZnpException ex) when (ex.Error.Code != DeviceProtocolsErrors.NotConnected) { _hasLight = false; }
    }

    /// <inheritdoc/>
    public override async Task<Result> AddJoinKeyAsync(IeeeAddress device, byte[] key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!Is3) return Error.Validation(DeviceProtocolsErrors.NotSupported, "A stick with Z-Stack 1.2 does not know install codes. It needs a newer firmware.");
        // 2: the key, and not the code that it is made from.
        return await TryAsync((Func<Task>)(() => _znp.CommandAsync(MtSystem.Commissioning, Mt.CommissioningInstallCode, new ZigbeeWriter().Byte(2).Ieee(device).Bytes(key).ToArray(), cancellationToken)), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override Task<Result> SetTransmitPowerAsync(sbyte dBm, CancellationToken cancellationToken) =>
        TryAsync((Func<Task>)(() => _znp.RequestAsync(MtSystem.Sys, Mt.SysStackTune, [0, (byte)dBm], cancellationToken)), cancellationToken); // the answer is the strength, not a status

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        _runs = false;
        Interlocked.Exchange(ref _lost, 1);
        await _znp.DisposeAsync().ConfigureAwait(false);
    }

    // ── What the stick tells ────────────────────────────────────────────────

    private void Lose(string reason)
    {
        _runs = false;
        if (Interlocked.Exchange(ref _lost, 1) == 0) OnLost(reason);
    }

    private async Task OnEventAsync(MtFrame frame)
    {
        var r = frame.Reader();
        switch (frame.System, frame.Command)
        {
            case (MtSystem.Sys, Mt.SysResetIndication):
                // It started again by itself (power, watchdog): its network does not run any more, but the port is still open.
                if (!_runs) return;
                const string why = "The stick started again by itself.";
                Log.Warning($"Z-Stack: {why}");
                _znp.Fail(Error.Unavailable(DeviceProtocolsErrors.NotConnected, why));
                Lose(why);
                break;
            case (MtSystem.Af, Mt.AfIncoming):
                OnMessage(ReadMessage(r, r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16()));
                break;
            case (MtSystem.Af, Mt.AfIncomingExt):
                await OnLongMessageAsync(r).ConfigureAwait(false);
                break;
            case (MtSystem.Zdo, Mt.ZdoJoined):
                var joined = r.ReadUInt16();
                OnJoined(r.ReadIeee(), joined);
                break;
            case (MtSystem.Zdo, Mt.ZdoLeave):
                var left = r.ReadUInt16();
                var device = r.ReadIeee();
                // Two bytes that do not matter, and whether it comes back at once.
                if (r.Remaining >= 3 && r.ReadBytes(3)[2] != 0) return;
                OnLeft(device, left);
                break;
            case (MtSystem.Zdo, Mt.ZdoConcentrator):
                // A router can get another short address while nobody hears its announcement, e.g. after a power cut. This tells both.
                var node = r.ReadUInt16();
                var address = r.ReadIeee();
                OnZdo(new ZdoMessage(node, 0x8000, new ZigbeeWriter().Byte(0).Ieee(address).UInt16(node).ToArray()) { Address = address });
                break;
            case (MtSystem.Zdo, _):
                OnZdoAnswer(frame);
                break;
        }
    }

    // From the endpoint of the sender on, both kinds of messages are the same but for the size of the length.
    private static ApsMessage ReadMessage(ZigbeeReader r, ushort group, ushort cluster, ushort source, bool isLong = false, byte[]? retrieved = null)
    {
        var from = r.ReadByte();
        if (isLong) r.Skip(2); // the PAN of the sender
        var to = r.ReadByte();
        var broadcast = r.ReadByte() != 0;
        var quality = r.ReadByte();
        r.Skip(1 + 4 + 1); // security, time, sequence number
        var length = isLong ? r.ReadUInt16() : r.ReadByte();
        return new ApsMessage(source, cluster, retrieved ?? r.ReadBytes(length))
        {
            ProfileId = Endpoints.FirstOrDefault(e => e.Number == to)?.Profile ?? ZigbeeIds.HomeAutomationProfile, SourceEndpoint = from, DestinationEndpoint = to,
            GroupId = group == 0 ? null : group, WasBroadcast = broadcast, LinkQuality = quality,
        };
    }

    // A message that does not fit into one frame stays in the stick, and is fetched piece by piece.
    private async Task OnLongMessageAsync(ZigbeeReader r)
    {
        var (group, cluster) = (r.ReadUInt16(), r.ReadUInt16());
        if (r.ReadByte() == Mt.ToIeee) return; // from outside of the network (Touchlink), which is not used
        var source = (ushort)r.ReadIeee().Value;
        var rest = r.ReadRest();
        var look = new ZigbeeReader(rest);
        look.Skip(1 + 2 + 1 + 1 + 1 + 1);
        var time = look.ReadUInt32();
        look.Skip(1);
        var length = look.ReadUInt16();
        var data = look.Remaining >= length ? null : await RetrieveAsync(time, length).ConfigureAwait(false);
        OnMessage(ReadMessage(new ZigbeeReader(rest), group, cluster, source, isLong: true, data));
    }

    private async Task<byte[]> RetrieveAsync(uint time, ushort length)
    {
        const int block = 240;
        Task<byte[]> Ask(int at, int count) => _znp.CommandAsync(MtSystem.Af, Mt.AfDataRetrieve, new ZigbeeWriter().UInt32(time).UInt16((ushort)at).Byte((byte)count).ToArray(), CancellationToken.None);
        List<byte> all = [];
        try
        {
            while (all.Count < length)
            {
                var count = Math.Min(block, length - all.Count);
                var part = await Ask(all.Count, count).ConfigureAwait(false);
                if (part.Length < 2 + count || part[1] != count) throw new ZigbeeFormatException($"{count} bytes of a long message were asked for, and others came.");
                all.AddRange(part.AsSpan(2, count));
            }
            return [.. all];
        }
        finally
        {
            // Asking for nothing sets the memory of the stick free.
            try { await Ask(0, 0).ConfigureAwait(false); }
            catch (ZnpException ex) { Log.Debug($"Z-Stack: a long message was not set free: {ex.Message}"); }
        }
    }
}
