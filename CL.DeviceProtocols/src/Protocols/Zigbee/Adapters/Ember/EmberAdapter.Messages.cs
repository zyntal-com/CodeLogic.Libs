using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

// Sending, and what comes in.
public sealed partial class EmberAdapter
{
    private const int SendAttempts = 3;
    private const byte Radius = 12, ZdoRadius = 0xFF;
    private const ushort Retry = 0x0040, FindRoute = 0x0100, FindAddress = 0x1000, Encrypt = 0x0020;
    private const ushort GreenPowerCluster = 0x0021, ZigbeeDirectCluster = 0x003D;

    // Messages to one device whose fate is not known yet, by their tag.
    private readonly ConcurrentDictionary<byte, TaskCompletionSource<Result>> _pending = new();
    private readonly SemaphoreSlim _broadcasts = new(1, 1);
    private readonly Lock _tagGate = new();
    private byte _tag, _zdoSequence;

    private sealed record Aps(ushort Profile, ushort Cluster, byte Source, byte Destination, ushort Options, ushort Group, byte Sequence = 0)
    {
        public void Write(ZigbeeWriter w) => w.UInt16(Profile).UInt16(Cluster).Byte(Source).Byte(Destination).UInt16(Options).UInt16(Group).Byte(Sequence);
        public static Aps Read(ZigbeeReader r) => new(r.ReadUInt16(), r.ReadUInt16(), r.ReadByte(), r.ReadByte(), r.ReadUInt16(), r.ReadUInt16(), r.ReadByte());
    }

    // ── Sending ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override Task<Result> SendAsync(ApsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = (ushort)(Retry | FindRoute | FindAddress | (request.ClusterId == ZigbeeDirectCluster ? Encrypt : 0));
        var endpoint = request.Delivery == Delivery.Group ? (byte)0xFF : request.DestinationEndpoint;
        var aps = new Aps(request.ProfileId, request.ClusterId, request.SourceEndpoint, endpoint, options, request.Delivery == Delivery.Device ? (ushort)0 : request.Destination);
        return request.Delivery == Delivery.Device ? SendToDeviceAsync(request.Destination, aps, request.Data, cancellationToken)
            : SendToManyAsync(request.Delivery == Delivery.Group ? EmberOutgoing.Multicast : EmberOutgoing.Broadcast, request.Destination, aps, Radius, request.Data, cancellationToken);
    }

    /// <inheritdoc/>
    public override Task<Result> SendZdoAsync(ZdoMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        byte sequence;
        lock (_tagGate) sequence = _zdoSequence = (byte)(_zdoSequence + 1 & 0x7F); // the stack has those from 128 on for itself
        var aps = new Aps(ZigbeeIds.ZdoProfile, request.ClusterId, 0, 0, Retry | FindRoute | FindAddress, 0);
        byte[] data = [sequence, .. request.Data];
        return request.Node >= ZigbeeIds.FirstBroadcast ? SendToManyAsync(EmberOutgoing.Broadcast, request.Node, aps, ZdoRadius, data, cancellationToken) : SendToDeviceAsync(request.Node, aps, data, cancellationToken);
    }

    private async Task<Result> SendToDeviceAsync(ushort node, Aps aps, byte[] data, CancellationToken ct)
    {
        if (TakeTag() is not { } tag) return Error.Conflict(DeviceProtocolsErrors.Busy, "Too many messages are on their way.");
        // Listens before it is sent: the stick can tell that it arrived before it answers the command.
        var arrived = _pending[tag];
        try
        {
            var sent = await SendAsync(() => _ezsp.AskAsync(EzspId.SendUnicast, w =>
            {
                w.Byte((byte)EmberOutgoing.Direct).UInt16(node);
                aps.Write(w);
                Payload(Tag(w, tag), data);
            }, r => _ezsp.ReadStatus(r), ct), ct).ConfigureAwait(false);
            return sent.IsFailure ? sent : await arrived.Task.WaitAsync(_timings.Delivery, ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { return Error.Timeout(DeviceProtocolsErrors.Timeout, $"The stick did not tell whether the message to 0x{node:X4} arrived."); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
        finally { _pending.TryRemove(tag, out _); }
    }

    // Broadcasts are passed on by every router, so there is some time between two of them.
    private async Task<Result> SendToManyAsync(EmberOutgoing kind, ushort destination, Aps aps, byte radius, byte[] data, CancellationToken ct)
    {
        const ushort noAlias = 0xFFFF;
        try { await _broadcasts.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
        try
        {
            return await SendAsync(() => _ezsp.AskAsync(kind == EmberOutgoing.Multicast ? EzspId.SendMulticast : EzspId.SendBroadcast, w =>
            {
                if (kind == EmberOutgoing.Multicast)
                {
                    aps.Write(w);
                    w.Byte(radius);
                    if (_ezsp.Version < 14) w.Byte(radius); // for routers that are not in the group
                    else w.UInt16(0).UInt16(noAlias).Byte(0);
                }
                else if (_ezsp.Version < 14)
                {
                    w.UInt16(destination);
                    aps.Write(w);
                    w.Byte(radius);
                }
                else
                {
                    w.UInt16(noAlias).UInt16(destination).Byte(0);
                    aps.Write(w);
                    w.Byte(radius);
                }
                Payload(Tag(w, 0), data);
            }, r => _ezsp.ReadStatus(r), ct), ct).ConfigureAwait(false);
        }
        finally { _ = ReleaseLaterAsync(); }

        async Task ReleaseLaterAsync()
        {
            try
            {
                await Task.Delay(_timings.Busy, _stop.Token).ConfigureAwait(false);
                _broadcasts.Release();
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { } // it is closed
        }
    }

    private ZigbeeWriter Tag(ZigbeeWriter w, byte tag) => _ezsp.Version < 14 ? w.Byte(tag) : w.UInt16(tag);
    private static void Payload(ZigbeeWriter w, byte[] data) => w.Byte((byte)data.Length).Bytes(data);

    // Tries again when the stick only had no room for it.
    private async Task<Result> SendAsync(Func<Task<Result<SlStatus>>> send, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var sent = await send().ConfigureAwait(false);
            if (sent.IsFailure) return sent.Error!;
            var status = sent.Value;
            if (status == SlStatus.Ok) return Result.Success();
            var isBusy = status is SlStatus.Busy or SlStatus.MaxMessageLimitReached or SlStatus.AllocationFailed or SlStatus.NoMoreResource or SlStatus.MacTransmitQueueFull;
            if (attempt == SendAttempts || !(isBusy || status == SlStatus.NetworkDown))
            {
                return isBusy ? Error.Conflict(DeviceProtocolsErrors.Busy, $"The stick has too much to do: {status.Text()}.")
                    : status is SlStatus.NetworkDown or SlStatus.NotJoined ? Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The network of the stick is not running.")
                    : status is SlStatus.DeliveryFailed or SlStatus.SendFailure or SlStatus.NoRoute or SlStatus.SourceRouteFailure or SlStatus.ManyToOneRouteFailure ? NotArrived(status)
                    : Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick did not send the message: {status.Text()}.");
            }
            try { await Task.Delay(isBusy ? _timings.Busy : _timings.NetworkDown, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
        }
    }

    private static Error NotArrived(SlStatus status) => Error.Unavailable(DeviceProtocolsErrors.Unreachable, $"The device did not confirm the message: {status.Text()}.");

    // 0 stands for messages nobody waits for.
    private byte? TakeTag()
    {
        lock (_tagGate)
        {
            for (var i = 0; i < 255; i++)
            {
                _tag = _tag == 255 ? (byte)1 : (byte)(_tag + 1);
                if (_pending.TryAdd(_tag, new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously))) return _tag;
            }
            return null;
        }
    }

    private void FailPending(string reason)
    {
        foreach (var p in _pending.Values) p.TrySetResult(Error.Unavailable(DeviceProtocolsErrors.NotConnected, reason));
        foreach (var w in _statusWaits.Values) w.TrySetResult();
    }

    // ── What comes in ───────────────────────────────────────────────────────

    // In the loop that reads: nothing in here waits.
    private void OnCallback(EzspId id, ZigbeeReader r)
    {
        switch (id)
        {
            case EzspId.StackStatus: OnStackStatus(_ezsp.ReadStatus(r)); break;
            case EzspId.MessageSent: OnMessageSent(r); break;
            case EzspId.IncomingMessage: OnIncomingMessage(r); break;
            case EzspId.GreenPowerMessage: OnGreenPower(r); break;
            case EzspId.TrustCenterJoin: OnTrustCenterJoin(r); break;
            case EzspId.IdConflict: Log.Warning($"Zigbee: two devices had the short address 0x{r.ReadUInt16():X4}; they look for a new one now"); break;
            case EzspId.IncomingRouteError: Log.Debug($"Zigbee: {_ezsp.ReadStatus(r).Text()} on the way to 0x{r.ReadUInt16():X4}"); break;
        }
    }

    private void OnStackStatus(SlStatus status)
    {
        Log.Debug($"Zigbee: {Transport.Name}: {status.Text()}");
        if (_statusWaits.TryGetValue(status, out var waiting)) waiting.TrySetResult();
        if (status == SlStatus.NetworkClosed) Tell(() => _manufacturer == SiliconLabs ? Task.CompletedTask : SetManufacturerAsync(SiliconLabs, _stop.Token));
    }

    private void OnMessageSent(ZigbeeReader r)
    {
        var status = _ezsp.Version >= 14 ? (SlStatus)r.ReadUInt32() : SlStatus.Ok;
        var kind = (EmberOutgoing)r.ReadByte();
        r.Skip(2); // to whom
        var aps = Aps.Read(r);
        var tag = _ezsp.Version >= 14 ? r.ReadUInt16() : r.ReadByte();
        if (_ezsp.Version < 14) status = _ezsp.ReadStatus(r);
        if (kind == EmberOutgoing.Direct)
        {
            if (tag <= 255 && _pending.TryGetValue((byte)tag, out var waiting)) waiting.TrySetResult(status == SlStatus.Ok ? Result.Success() : NotArrived(status));
        }
        else if (status != SlStatus.Ok) Log.Debug($"Zigbee: a message to many was not sent: {status.Text()}");
        // Some devices tell their state to the group they were controlled with, so listen to it as well.
        else if (kind == EmberOutgoing.Multicast && aps is { Destination: 0xFF, Group: < ZigbeeIds.FirstBroadcast }) Tell(async () =>
        {
            var registered = await RegisterGroupAsync(aps.Group, ZigbeeIds.HomeAutomationEndpoint, _stop.Token).ConfigureAwait(false);
            if (registered.IsFailure) Log.Debug($"Zigbee: {registered.Error!.Message}");
        });
    }

    private void OnIncomingMessage(ZigbeeReader r)
    {
        var kind = (EmberIncoming)r.ReadByte();
        var aps = Aps.Read(r);
        byte quality;
        sbyte signal;
        ushort sender;
        if (_ezsp.Version < 14)
        {
            (quality, signal, sender) = (r.ReadByte(), r.ReadSByte(), r.ReadUInt16());
            r.Skip(2); // indexes of tables
        }
        else (sender, quality, signal) = ReadPacketInfo(r);
        var data = r.ReadBytes(r.ReadByte());
        if (kind is EmberIncoming.MulticastLoopback or EmberIncoming.BroadcastLoopback) return; // our own
        if (aps.Profile == ZigbeeIds.ZdoProfile)
        {
            if (data.Length > 0) Tell(() => OnZdo(new ZdoMessage(sender, aps.Cluster, data[1..])));
            return;
        }
        Tell(() => OnMessage(new ApsMessage(sender, aps.Cluster, data)
        {
            ProfileId = aps.Profile, SourceEndpoint = aps.Source, DestinationEndpoint = aps.Destination, GroupId = aps.Group == 0 ? null : aps.Group,
            WasBroadcast = kind == EmberIncoming.Broadcast, LinkQuality = quality, Signal = signal,
        }));
    }

    private static (ushort Sender, byte Quality, sbyte Signal) ReadPacketInfo(ZigbeeReader r)
    {
        var sender = r.ReadUInt16();
        r.Skip(10); // the long address, which is rarely there, and indexes of tables
        var info = (sender, r.ReadByte(), r.ReadSByte());
        r.Skip(4); // when
        return info;
    }

    // The stick takes these messages apart; they are put together again as if they came from a router.
    private void OnGreenPower(ZigbeeReader r)
    {
        const byte bySource = 0, commissioning = 0xE0, notification = 0x00, commissioningNotification = 0x04;
        r.Skip(1); // status
        var link = r.ReadByte();
        var sequence = r.ReadByte();
        if (r.ReadByte() != bySource) return; // devices with a long address are not known above either
        var source = r.ReadUInt32();
        r.Skip(5); // nothing, and the endpoint
        var (level, keyType) = (r.ReadByte(), r.ReadByte());
        r.Skip(1); // whether it adds itself
        var isTwoWay = r.ReadByte();
        var counter = r.ReadUInt32();
        var command = r.ReadByte();
        r.Skip(5); // check sum, and index of a table
        var payload = r.ReadBytes(r.ReadByte());
        var (quality, signal) = _ezsp.Version >= 16 && ReadPacketInfo(r) is var info ? (info.Quality, (int?)info.Signal) : (link, null);
        if (command == commissioning && payload.Length == 0) return; // some send a second one with nothing in it
        var options = command == commissioning ? (isTwoWay & 1) << 3 | (level & 3) << 4 | (keyType & 7) << 6 : (level & 3) << 6 | (keyType & 7) << 8 | (isTwoWay & 1) << 11;
        var data = new ZigbeeWriter().Byte(0x01).Byte(sequence).Byte(command == commissioning ? commissioningNotification : notification).UInt16((ushort)options).UInt32(source).UInt32(counter)
            .Byte(command).Byte((byte)payload.Length).Bytes(payload).ToArray();
        Tell(() => OnMessage(new ApsMessage((ushort)source, GreenPowerCluster, data)
        {
            ProfileId = ZigbeeIds.GreenPowerProfile, SourceEndpoint = ZigbeeIds.GreenPowerEndpoint, DestinationEndpoint = ZigbeeIds.GreenPowerEndpoint, GroupId = 0x0B84, LinkQuality = quality, Signal = signal,
        }));
    }

    private void OnTrustCenterJoin(ZigbeeReader r)
    {
        const byte left = 2, denied = 2;
        var (node, address, what, decision) = (r.ReadUInt16(), r.ReadIeee(), r.ReadByte(), r.ReadByte());
        if (what == left) Tell(() => OnLeft(address, node));
        else if (decision == denied) Log.Warning($"Zigbee: {address} wanted to join, but was not let in");
        else Tell(async () =>
        {
            // Some devices leave again when the coordinator is not one of their own maker.
            var wanted = ManufacturerCodeFor?.Invoke(address) ?? SiliconLabs;
            if (_manufacturer != wanted && await SetManufacturerAsync(wanted, _stop.Token).ConfigureAwait(false) is { IsFailure: true } failed) Log.Debug($"Zigbee: {failed.Error!.Message}");
            OnJoined(address, node);
        });
    }
}
