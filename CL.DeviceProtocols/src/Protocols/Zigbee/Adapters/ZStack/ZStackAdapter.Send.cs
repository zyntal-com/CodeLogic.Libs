using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

// Sending, and the answers of device objects.
public sealed partial class ZStackAdapter
{
    private const int MostData = 235; // what fits into a frame next to the addresses
    private const ushort ZigbeeDirect = 0x003D;
    private int _transaction;

    // 1 to 255, over and over: the confirmation of the stick has it.
    private byte NextTransaction() => (byte)((uint)Interlocked.Increment(ref _transaction) % 255 + 1);

    /// <inheritdoc/>
    public override async Task<Result> SendAsync(ApsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Data.Length > MostData) return Error.Validation(DeviceProtocolsErrors.Invalid, $"A message can have up to {MostData} bytes, this one has {request.Data.Length}.");
        // The stick sends with the profile of the endpoint.
        var from = Endpoints.FirstOrDefault(e => e.Number == request.SourceEndpoint && e.Profile == request.ProfileId) ?? Endpoints.FirstOrDefault(e => e.Profile == request.ProfileId);
        if (from is null) return Error.Validation(DeviceProtocolsErrors.NotSupported, $"The stick has no endpoint with the profile 0x{request.ProfileId:X4}.");
        request = request with { SourceEndpoint = from.Number };
        return await TryAsync(() => request.Delivery switch
        {
            Delivery.Device => SendToDeviceAsync(request, cancellationToken),
            Delivery.Group => SendToGroupAsync(request, cancellationToken),
            Delivery.Broadcast => SendToManyAsync(request, NextTransaction(), Mt.ToShort, request.DestinationEndpoint, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        }, cancellationToken).ConfigureAwait(false);
    }

    // ── To one device ───────────────────────────────────────────────────────

    // It is tried up to five times, and before each one something else that can be wrong is put right: the route, the short address, or that the stick takes the device
    // for its own child although it went to another router.
    private async Task SendToDeviceAsync(ApsRequest request, CancellationToken ct)
    {
        var (routed, addressChecked, childChecked) = (false, !request.Address.IsKnown, !request.Address.IsKnown);
        byte? removedAs = null;
        for (var attempt = 0; ; attempt++)
        {
            var status = await SendOnceAsync(request, ct).ConfigureAwait(false);
            if (status == ZnpStatus.Success) return;
            Log.Debug($"Z-Stack: a message to 0x{request.Destination:X4} did not arrive ({(status is { } s ? Znp.Describe(s) : "no confirmation")}), attempt {attempt + 1}");
            if (removedAs is { } relation)
            {
                // It did not help, so the stick is its parent after all. Without the entry it could never be reached again.
                removedAs = null;
                if (CanAddChild) await _znp.CommandAsync(MtSystem.Util, Mt.UtilAssociationAdd, new ZigbeeWriter().Ieee(request.Address).UInt16(request.Destination).Byte(relation).ToArray(), ct).ConfigureAwait(false);
            }
            var busy = status is ZnpStatus.MacChannelBusy or ZnpStatus.BufferFull or ZnpStatus.MacNoResources;
            var away = status is ZnpStatus.NetworkNoRoute or ZnpStatus.MacNoAcknowledge or ZnpStatus.MacTransactionExpired;
            if (attempt >= 4 || !(busy || away))
                throw new ZnpException(Error.Unavailable(DeviceProtocolsErrors.Unreachable, status is { } why ? $"The device did not get the message: {Znp.Describe(why)}." : "The device did not get the message: nothing was confirmed."));

            if (busy || attempt == 0) await Task.Delay(_times.Retry, ct).ConfigureAwait(false);
            else if (!childChecked && status == ZnpStatus.MacTransactionExpired && CanRemoveChild && (childChecked = true) && await RelationAsync(request, ct).ConfigureAwait(false) is { } child)
            {
                removedAs = child;
                await _znp.CommandAsync(MtSystem.Util, Mt.UtilAssociationRemove, request.Address.ToWire(), ct).ConfigureAwait(false);
            }
            else if (!routed)
            {
                routed = true;
                await FindRouteAsync(request.Destination, ct).ConfigureAwait(false);
            }
            else if (!addressChecked)
            {
                addressChecked = true;
                if (await AskNodeAsync(request.Address, ct).ConfigureAwait(false) is not { } now || now == request.Destination) continue;
                Log.Debug($"Z-Stack: {request.Address} has the short address 0x{now:X4} now");
                request = request with { Destination = now };
                await FindRouteAsync(now, ct).ConfigureAwait(false);
            }
            else await Task.Delay(_times.Retry, ct).ConfigureAwait(false);
        }
    }

    // Both are additions of the firmware that everybody uses (Koenkk/Z-Stack-firmware).
    private bool CanRemoveChild => _product == V3x0 && _revision >= 20200805;
    private bool CanAddChild => _product == V3x0 && _revision >= 20201026;

    // How the stick sees the device, or null when it does not know it.
    private async Task<byte?> RelationAsync(ApsRequest request, CancellationToken ct)
    {
        var r = new ZigbeeReader(await _znp.RequestAsync(MtSystem.Util, Mt.UtilAssociationFind, new ZigbeeWriter().Ieee(request.Address).UInt16(request.Destination).ToArray(), ct).ConfigureAwait(false));
        var node = r.ReadUInt16();
        r.Skip(2);
        return r.ReadByte() is not 0xFF and var relation && node != 0xFFFE ? relation : null;
    }

    private async Task<ZnpStatus?> SendOnceAsync(ApsRequest request, CancellationToken ct)
    {
        var id = NextTransaction();
        using var confirmed = _znp.WaitFor(f => f.Is(MtSystem.Af, Mt.AfDataConfirm) && f.Data[2] == id);
        await _znp.CommandAsync(MtSystem.Af, Mt.AfDataRequest, new ZigbeeWriter().UInt16(request.Destination).Byte(request.DestinationEndpoint).Byte(request.SourceEndpoint).UInt16(request.ClusterId)
            .Byte(id).Byte(request.ClusterId == ZigbeeDirect ? (byte)0x40 : (byte)0).Byte(Mt.Radius).Byte((byte)request.Data.Length).Bytes(request.Data).ToArray(), ct).ConfigureAwait(false);
        try { return (ZnpStatus)(await confirmed.WaitAsync(_times.Confirm, "Nothing was confirmed.", ct).ConfigureAwait(false)).Data[0]; }
        catch (ZnpException ex) when (ex.Error.Code == DeviceProtocolsErrors.Timeout) { return null; }
    }

    private async Task FindRouteAsync(ushort node, CancellationToken ct)
    {
        await AskRouteAsync(node, ct).ConfigureAwait(false);
        await Task.Delay(_times.RouteSettle, ct).ConfigureAwait(false);
    }

    private Task AskRouteAsync(ushort node, CancellationToken ct) => _znp.CommandAsync(MtSystem.Zdo, Mt.ZdoRouteDiscovery, new ZigbeeWriter().UInt16(node).Byte(0).Byte(Mt.Radius).ToArray(), ct);

    // The short address that a device has now, or null when it does not tell. The answer also goes to the driver.
    private async Task<ushort?> AskNodeAsync(IeeeAddress device, CancellationToken ct)
    {
        using var answer = _znp.WaitFor(f => f.Is(MtSystem.Zdo, Mt.ZdoNetworkAddressAnswer) && f.Data[0] == 0 && IeeeAddress.FromWire(f.Data.AsSpan(1, 8)) == device);
        try
        {
            await SendZdoCoreAsync(ZigbeeIds.AllAwake, 0x0000, [.. device.ToWire(), 0, 0], ct).ConfigureAwait(false);
            var r = (await answer.WaitAsync(_times.ZdoAnswer, "The device did not tell its short address.", ct).ConfigureAwait(false)).Reader();
            r.Skip(9);
            return r.ReadUInt16();
        }
        catch (ZnpException ex) when (ex.Error.Code != DeviceProtocolsErrors.NotConnected) { return null; }
    }

    // ── To many ─────────────────────────────────────────────────────────────

    private async Task SendToManyAsync(ApsRequest request, byte id, byte mode, byte endpoint, CancellationToken ct, bool settle = true)
    {
        await _znp.CommandAsync(MtSystem.Af, Mt.AfDataRequestExt, new ZigbeeWriter().Byte(mode).UInt(request.Destination, 8).Byte(endpoint).UInt16(0).Byte(request.SourceEndpoint).UInt16(request.ClusterId)
            .Byte(id).Byte(0).Byte(Mt.Radius).UInt16((ushort)request.Data.Length).Bytes(request.Data).ToArray(), ct).ConfigureAwait(false);
        // Nobody confirms it: it gets some time to go around before the next one.
        if (settle) await Task.Delay(_times.ManySettle, ct).ConfigureAwait(false);
    }

    private async Task SendToGroupAsync(ApsRequest request, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var id = NextTransaction();
            using var confirmed = _znp.WaitFor(f => f.Is(MtSystem.Af, Mt.AfDataConfirm) && f.Data[2] == id);
            await SendToManyAsync(request, id, Mt.ToGroup, 0xFF, ct, settle: false).ConfigureAwait(false);
            var status = (ZnpStatus)(await confirmed.WaitAsync(_times.GroupConfirm, "The stick did not tell whether it sent the message.", ct).ConfigureAwait(false)).Data[0];
            if (status == ZnpStatus.Success) break;
            if (attempt >= 5 || status is not (ZnpStatus.MacChannelBusy or ZnpStatus.BufferFull))
                throw new ZnpException(Error.Unavailable(DeviceProtocolsErrors.Unreachable, $"The message to the group {request.Destination} was not sent: {Znp.Describe(status)}."));
            await Task.Delay(_times.Retry, ct).ConfigureAwait(false);
        }
        await Task.Delay(_times.ManySettle, ct).ConfigureAwait(false);
    }

    // ── Device objects ──────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override Task<Result> SendZdoAsync(ZdoMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return TryAsync(async () =>
        {
            try { await SendZdoCoreAsync(request.Node, request.ClusterId, request.Data, cancellationToken).ConfigureAwait(false); }
            // The first question to a new device: often only the route is missing. https://github.com/Koenkk/zigbee2mqtt/issues/3276
            catch (ZnpException ex) when (request.ClusterId == 0x0002 && ex.Error.Code == ZigbeeErrors.AdapterRefused)
            {
                await FindRouteAsync(request.Node, cancellationToken).ConfigureAwait(false);
                await SendZdoCoreAsync(request.Node, request.ClusterId, request.Data, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    // The command of the stick for a cluster. The channel change is not where its manual says (https://github.com/Koenkk/zigbee-herdsman/issues/1237).
    private static byte? CommandOf(ushort cluster) => cluster switch
    {
        <= 0x0006 => (byte)cluster,
        0x0015 => 0x0C,
        0x0021 or 0x0022 or 0x0031 or 0x0032 or 0x0033 or 0x0034 or 0x0036 => (byte)cluster,
        0x0038 => 0x37,
        _ => null,
    };

    private Task SendZdoCoreAsync(ushort node, ushort cluster, byte[] data, CancellationToken ct)
    {
        if (CommandOf(cluster) is not { } command) throw new ZnpException(Error.Validation(DeviceProtocolsErrors.NotSupported, $"The stick cannot send the device request 0x{cluster:X4}."));
        var mode = node >= 0xFFFB ? Mt.ToBroadcast : Mt.ToShort;
        var w = new ZigbeeWriter();
        switch (cluster)
        {
            case 0x0000 or 0x0001: // the stick knows where these go
                w.Bytes(data);
                break;
            case 0x0021 or 0x0022: // a target that is a group is filled up to the size of one that is a device
                w.UInt16(node).Bytes(data).Bytes(new byte[Math.Max(0, 21 - data.Length)]);
                break;
            case 0x0036:
                w.Byte(mode).UInt16(node).Bytes(data);
                break;
            case 0x0038:
                // Channels and duration, then how often it scans, or the manager. The stick counts the changes of the channel itself.
                var r = new ZigbeeReader(data);
                w.UInt16(node).Byte(mode).Bytes(r.ReadBytes(4));
                var duration = r.ReadByte();
                w.Byte(duration).Byte(duration <= 5 && r.HasMore ? r.ReadByte() : (byte)0);
                if (duration == 0xFF && r.HasMore) r.Skip(1);
                w.UInt16(duration == 0xFF && r.Remaining >= 2 ? r.ReadUInt16() : (ushort)0);
                break;
            default:
                w.UInt16(node).Bytes(data);
                break;
        }
        return _znp.CommandAsync(MtSystem.Zdo, command, w.ToArray(), ct);
    }

    private static ushort? ClusterOf(byte answer) => answer switch
    {
        >= 0x80 and <= 0x86 => (ushort)(0x8000 + (answer - 0x80)),
        0x8A => 0x8015,
        0xA1 or 0xA2 or 0xB1 or 0xB2 or 0xB3 or 0xB4 or 0xB6 => (ushort)(0x8000 + (answer - 0x80)),
        0xB8 => 0x8038,
        Mt.ZdoAnnounce => 0x0013,
        _ => null,
    };

    private void OnZdoAnswer(MtFrame frame)
    {
        if (ClusterOf(frame.Command) is not { } cluster) return;
        var data = frame.Data;
        if (frame.Command is Mt.ZdoNetworkAddressAnswer or Mt.ZdoIeeeAddressAnswer)
        {
            // These two do not tell who answered. The device itself is the best guess, though a router can answer for it.
            if (data.Length < 11) { OnZdo(new ZdoMessage(ZigbeeIds.Everyone, cluster, data)); return; }
            data = [.. data];
            if (data.Length >= 13) (data[11], data[12]) = (data[12], data[11]); // on the air the count comes before the index
            var about = new ZigbeeReader(data);
            about.Skip(1);
            var device = about.ReadIeee();
            OnZdo(new ZdoMessage(about.ReadUInt16(), cluster, data) { Address = device });
            return;
        }
        var r = new ZigbeeReader(data);
        var from = r.ReadUInt16();
        var rest = r.ReadRest();
        if (cluster != 0x0013) { OnZdo(new ZdoMessage(from, cluster, rest)); return; }

        var a = new ZigbeeReader(rest);
        var (node, address) = (a.ReadUInt16(), a.ReadIeee());
        OnZdo(new ZdoMessage(node, cluster, rest) { Address = address });
        // An end device may have another parent now. One that announces itself again and again does not need another route each time.
        if (!_runs || (a.ReadByte() & 2) != 0) return;
        var now = DateTimeOffset.UtcNow;
        if (_routesLookedFor.TryGetValue(node, out var last) && now - last < _times.AnnouncePause) return;
        _routesLookedFor[node] = now;
        _ = Task.Run(async () =>
        {
            try { await AskRouteAsync(node, CancellationToken.None).ConfigureAwait(false); }
            catch (ZnpException ex) { Log.Debug($"Z-Stack: no route to 0x{node:X4} was looked for: {ex.Message}"); }
        });
    }
}
