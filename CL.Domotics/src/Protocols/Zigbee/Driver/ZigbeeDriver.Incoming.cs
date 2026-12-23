using System.Collections.Concurrent;
using System.Globalization;
using CL.Domotics.Protocols.Zigbee.Adapters;
using CL.Domotics.Protocols.Zigbee.Core;
using CL.Domotics.Protocols.Zigbee.Zcl;
using CL.Domotics.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.Zigbee.Driver;

// What devices say by themselves, and what they want to know from the coordinator.
public sealed partial class ZigbeeDriver
{
    private const ushort Basic = 0x0000, Time = 0x000A, PollControl = 0x0020, GreenPower = 0x0021, IasZone = 0x0500, Touchlink = 0x1000;
    private readonly ConcurrentDictionary<ushort, byte> _unknown = new();

    private void OnZdo(ZdoMessage message)
    {
        if (Offer(new(null, 0, 0, null, message))) { if (Node(message.Node) is { } asked) Heard(asked); return; }
        try
        {
            switch (message.ClusterId)
            {
                case ZdoClusters.DeviceAnnounce:
                    var (node, device, listens) = ZdoMessages.ReadAnnounce(message.Data);
                    if (Node(device) is not { } known) { _log.Debug($"Zigbee: {device} is there, but it is not known"); return; }
                    Move(known, node);
                    known.ListensAlways ??= listens;
                    Heard(known);
                    Raise("telling that a device is there", () => Announced?.Invoke(known));
                    break;
                case ZdoClusters.NetworkAddress | ZdoClusters.Response or ZdoClusters.IeeeAddress | ZdoClusters.Response when ZdoMessages.StatusOf(message.Data) == 0:
                    var (who, where) = ZdoMessages.ReadAddresses(message.Data);
                    if (Node(who) is { } moved) { Move(moved, where); Heard(moved); }
                    break;
            }
        }
        catch (ZigbeeFormatException ex) { _log.Debug($"Zigbee: a message 0x{message.ClusterId:X4} of 0x{message.Node:X4} cannot be read: {ex.Message}"); }
    }

    private void OnMessage(ApsMessage message)
    {
        // Both have a way of their own to say who sent it, and are not supported yet.
        if (message.ClusterId is GreenPower or Touchlink || message.Source == ZigbeeIds.Coordinator) return;
        var node = Node(message.Source);
        // Some routers of Xiaomi pass on messages with their own address; the group is the one of the device that sent it.
        if (node is { Product.Manufacturer: "LUMI", Kind: NodeKind.Router } && message.GroupId is { } real and not 0) node = Node(real);
        if (node is null)
        {
            if (_unknown.TryAdd(message.Source, 0)) _ = IdentifyAsync(message.Source);
            return;
        }
        node.LinkQuality = message.LinkQuality;
        node.Signal = message.Signal;
        if (ZclFrame.Read(message.Data) is not { } frame) { _log.Debug($"Zigbee: {node} sent something that is no frame"); return; }
        var answered = Offer(new(node, message.SourceEndpoint, message.ClusterId, frame, null));
        // After the answer was handed on, so that what waits for its turn comes after it.
        Heard(node);
        if (frame.Header.IsGeneral) OnGeneral(node, message, frame);
        else if (!answered) OnCommand(node, message, frame);
    }

    // It has a message for us and is not in the list, e.g. because it was added while the program was off.
    private async Task IdentifyAsync(ushort node)
    {
        try
        {
            var answer = await ZdoAsync(node, IeeeAddress.Unknown, ZdoClusters.IeeeAddress, ZdoMessages.IeeeAddressOf(node), _stop.Token).ConfigureAwait(false);
            if (answer.IsFailure) { _log.Debug($"Zigbee: 0x{node:X4} did not say who it is: {answer.Error!.Message}"); return; }
            var (device, where) = ZdoMessages.ReadAddresses(answer.Value!);
            if (Node(device) is { } known) { Move(known, where); Heard(known); }
            else OnJoined(device, where);
            _unknown.TryRemove(node, out _);
        }
        catch (Exception ex) when (ex is ZigbeeFormatException or OperationCanceledException) { _log.Debug($"Zigbee: 0x{node:X4} did not say who it is: {ex.Message}"); }
    }

    private void OnGeneral(ZigbeeNode node, ApsMessage message, ZclFrame frame)
    {
        var command = (ZclGeneral)frame.Header.Command;
        switch (command)
        {
            case ZclGeneral.ReportAttributes or ZclGeneral.ReadAttributesResponse:
                var all = ZclPayloads.ReadAttributes(frame.Payload, command, node.Cluster(message.ClusterId), frame.Header.Manufacturer, out var problem);
                if (problem is not null) _log.Debug($"Zigbee: {node}: the end of a report of {node.Cluster(message.ClusterId).Name} cannot be read: {problem}");
                var good = all.Where(a => a.Status == ZclStatus.Success).ToList();
                if (message.ClusterId == Basic) node.Product = With(node.Product, good);
                Store(node, good.Select(a => (ValueKey.Of(message.SourceEndpoint, message.ClusterId, a.Id, frame.Header.Manufacturer), a.Value)), true);
                if (command == ZclGeneral.ReportAttributes) AnswerDefault(node, message, frame, ZclStatus.Success);
                break;
            case ZclGeneral.ReadAttributes:
                _ = AnswerReadAsync(node, message, frame);
                break;
            case ZclGeneral.WriteAttributes:
                // Nothing of the coordinator can be written.
                AnswerDefault(node, message, frame, ZclStatus.UnsupportedGeneralCommand);
                break;
        }
    }

    private void OnCommand(ZigbeeNode node, ApsMessage message, ZclFrame frame)
    {
        var command = Decode(node, message.SourceEndpoint, message.ClusterId, frame) with { GroupId = message.GroupId };
        var answers = command.Command?.Response is not null;
        switch (message.ClusterId)
        {
            case ValueKey.TuyaCluster:
                OnTuya(node, command);
                break;
            case IasZone when command.Command?.Name == "enrollReq":
                answers = true;
                _ = EnrollAsync(node, message.SourceEndpoint, frame.Header.Sequence);
                break;
            case IasZone when command.Number("zonestatus") is { } status:
                // The same thing as the attribute, told in another way.
                Store(node, [(new ValueKey(message.SourceEndpoint, IasZone, 0x0002), status)], true);
                break;
            case PollControl when command.Command?.Name == "checkin":
                answers = true;
                _ = CheckInAsync(node, message.SourceEndpoint, frame.Header.Sequence);
                break;
        }
        Raise("handling a command", () => CommandReceived?.Invoke(command));
        if (!answers) AnswerDefault(node, message, frame, ZclStatus.Success);
    }

    private void AnswerDefault(ZigbeeNode node, ApsMessage message, ZclFrame frame, ZclStatus status)
    {
        if (message.WasBroadcast || message.GroupId is not null || (frame.Header.NoDefaultResponse && status == ZclStatus.Success)) return;
        // Some send every message twice, and must be answered only once; but one that goes on asking gets another answer.
        var now = Now;
        if (node.LastAnswered is { } last && last.Sequence == frame.Header.Sequence && now - last.At < TimeSpan.FromSeconds(5)) return;
        node.LastAnswered = (frame.Header.Sequence, now);
        _ = AnswerAsync(node, message.SourceEndpoint, message.ClusterId, true, (byte)ZclGeneral.DefaultResponse, ZclPayloads.DefaultResponse(frame.Header.Command, status), frame.Header);
    }

    // Out of turn: the device waits for it, maybe while it is asked something itself.
    private async Task AnswerAsync(ZigbeeNode node, byte endpoint, ushort cluster, bool isGeneral, byte command, byte[] payload, ZclHeader to)
    {
        try
        {
            var header = new ZclHeader(isGeneral, command, to.Sequence) { FromServer = !to.FromServer, NoDefaultResponse = true, Manufacturer = to.Manufacturer };
            var sent = await SendFrameAsync(node, endpoint, cluster, new ZclFrame(header, payload), null, _stop.Token).ConfigureAwait(false);
            if (sent.IsFailure) _log.Debug($"Zigbee: {node} did not get the answer to its message: {sent.Error!.Message}");
        }
        catch (OperationCanceledException) { }
    }

    // ── What devices ask ────────────────────────────────────────────────────

    private async Task AnswerReadAsync(ZigbeeNode node, ApsMessage message, ZclFrame frame)
    {
        var reader = new ZigbeeReader(frame.Payload);
        List<AttributeRecord> all = [];
        while (reader.Remaining >= 2)
        {
            var id = reader.ReadUInt16();
            all.Add((message.ClusterId switch { Time => TimeAttribute(id), Basic => BasicAttribute(id), _ => null }) ?? new(id, ZclType.None, null, ZclStatus.UnsupportedAttribute));
        }
        await AnswerAsync(node, message.SourceEndpoint, message.ClusterId, true, (byte)ZclGeneral.ReadAttributesResponse, ZclPayloads.ReadResponse(all), frame.Header).ConfigureAwait(false);
    }

    private static readonly DateTimeOffset ZigbeeEpoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Zigbee counts the seconds from the year 2000.
    private AttributeRecord? TimeAttribute(ushort id)
    {
        var now = Now;
        var zone = _options.Time.LocalTimeZone;
        long utc = Seconds(now), standard = (long)zone.BaseUtcOffset.TotalSeconds, local = (long)zone.GetUtcOffset(now).TotalSeconds;
        return id switch
        {
            0x0000 => new(id, ZclType.Utc, utc),
            0x0001 => new(id, ZclType.Bitmap8, 0b1101), // the master of time, zone and daylight saving
            0x0002 => new(id, ZclType.Int32, standard),
            // Summer time from now on, or not at all: devices ask again long before it ends.
            0x0003 => new(id, ZclType.UInt32, local == standard ? 0 : utc),
            0x0004 => new(id, ZclType.UInt32, local == standard ? 0 : utc + 86400),
            0x0005 => new(id, ZclType.Int32, local - standard),
            0x0006 => new(id, ZclType.UInt32, utc + standard),
            0x0007 => new(id, ZclType.UInt32, utc + local),
            0x0008 => new(id, ZclType.Utc, utc),
            0x0009 => new(id, ZclType.Utc, utc + 86400),
            _ => null,
        };
    }

    private static long Seconds(DateTimeOffset at) => (long)(at - ZigbeeEpoch).TotalSeconds;

    private static AttributeRecord? BasicAttribute(ushort id) => id switch
    {
        0x0000 => new(id, ZclType.UInt8, 8),
        0x0001 or 0x0002 or 0x0003 => new(id, ZclType.UInt8, 0),
        0x0004 or 0x0005 => new(id, ZclType.String, ""),
        0x0007 => new(id, ZclType.Enum8, 4),
        _ => null,
    };

    private static ZigbeeProduct With(ZigbeeProduct product, IEnumerable<AttributeRecord> attributes)
    {
        foreach (var a in attributes)
        {
            var text = a.Value is string s && s.Trim().Trim('\0') is { Length: > 0 } t ? t : null;
            var number = a.Value is long n and >= 0 and <= 255 ? (byte?)n : null;
            product = a.Id switch
            {
                0x0000 => product with { ZclVersion = number ?? product.ZclVersion },
                0x0001 => product with { ApplicationVersion = number ?? product.ApplicationVersion },
                0x0002 => product with { StackVersion = number ?? product.StackVersion },
                0x0003 => product with { HardwareVersion = number ?? product.HardwareVersion },
                0x0004 => product with { Manufacturer = text ?? product.Manufacturer },
                0x0005 => product with { Model = text ?? product.Model },
                0x0006 => product with { DateCode = text ?? product.DateCode },
                0x0007 => product with { PowerSource = number ?? product.PowerSource },
                0x4000 => product with { SoftwareBuild = text ?? product.SoftwareBuild },
                _ => product,
            };
        }
        return product;
    }

    private Task EnrollAsync(ZigbeeNode node, byte endpoint, byte sequence)
    {
        var rsp = ZclClusters.SsIasZone.Command("enrollRsp");
        return AnswerAsync(node, endpoint, IasZone, false, rsp.Id, ZclCodec.WriteCommand(rsp, new Dictionary<string, object?> { ["enrollrspcode"] = 0, ["zoneid"] = ZoneNumber }), new ZclHeader(false, 1, sequence) { FromServer = true });
    }

    private const int ZoneNumber = 23; // any number will do: the address says which sensor it is

    // It asks whether something is waiting for it. When there is, it listens until it is told to stop.
    private async Task CheckInAsync(ZigbeeNode node, byte endpoint, byte sequence)
    {
        var waits = _waiting.Keys.Any(k => k.Item1 == node.Address) || node.Reading is { State: ReadingState.WaitingToWake };
        var rsp = ZclClusters.GenPollCtrl.Command("checkinRsp");
        await AnswerAsync(node, endpoint, PollControl, false, rsp.Id, ZclCodec.WriteCommand(rsp, new Dictionary<string, object?> { ["startFastPolling"] = waits, ["fastPollTimeout"] = 0 }), new ZclHeader(false, 0, sequence) { FromServer = true }).ConfigureAwait(false);
        if (!waits) return;
        node.AwakeUntil = Now + TimeSpan.FromSeconds(10);
        try
        {
            // Until nothing waits any more. The device stops by itself, too.
            for (var i = 0; i < 40 && _waiting.Keys.Any(k => k.Item1 == node.Address); i++) await Task.Delay(TimeSpan.FromMilliseconds(250), _options.Time, _stop.Token).ConfigureAwait(false);
            await CommandAsync(node, endpoint, PollControl, ZclClusters.GenPollCtrl.Command("fastPollStop"), null, ZigbeeSendOptions.Now, _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    // ── Tuya ────────────────────────────────────────────────────────────────

    // Its devices have one cluster for everything, with numbered data points in it.
    private void OnTuya(ZigbeeNode node, ZigbeeCommand command)
    {
        switch (command.Command?.Name)
        {
            case "dataResponse" or "dataReport" or "dataReportAlt" or "activeStatusReport" or "activeStatusReportAlt" when command.Values.GetValueOrDefault("dpValues") is IReadOnlyList<TuyaDatapointValue> points:
                Store(node, points.Select(p => (ValueKey.Tuya(p.Id, command.Endpoint), ValueOf(p))), true);
                break;
            case "mcuSyncTime":
                var utc = Seconds(Now) + (node.TuyaTimeFrom1970 ? (long)(ZigbeeEpoch - DateTimeOffset.UnixEpoch).TotalSeconds : 0);
                var local = utc + (long)_options.Time.LocalTimeZone.GetUtcOffset(Now).TotalSeconds;
                // The first two bytes come back as they were: a number of the request in new devices, a length in old ones.
                var payload = new ZigbeeWriter().UInt16(8).UIntBigEndian((ulong)utc, 4).UIntBigEndian((ulong)local, 4).ToArray();
                _ = AnswerAsync(node, command.Endpoint, ValueKey.TuyaCluster, false, 0x24, payload, command.Header with { Sequence = NextSequence() });
                break;
            case "mcuGatewayConnectionStatus":
                // Yes, there is a gateway with a connection. The device repeats the question until it hears that.
                _ = AnswerAsync(node, command.Endpoint, ValueKey.TuyaCluster, false, 0x25, new ZigbeeWriter().UInt16((ushort)(command.Number("payloadSize") ?? 1)).Byte(1).ToArray(), command.Header with { Sequence = NextSequence() });
                break;
        }
    }

    private static object? ValueOf(TuyaDatapointValue p)
    {
        var number = 0L;
        if (p.Data.Length <= 4) foreach (var b in p.Data) number = number << 8 | b;
        return p.Type switch
        {
            TuyaType.Bool => p.Data.Length > 0 && p.Data[0] != 0,
            TuyaType.Number => p.Data.Length == 4 ? (long)(int)number : number,
            TuyaType.Enum or TuyaType.Bitmap => number,
            TuyaType.Text => System.Text.Encoding.UTF8.GetString(p.Data).TrimEnd('\0'),
            _ => p.Data,
        };
    }

    private int _tuyaSequence;

    /// <summary>Sets a data point of a Tuya device.</summary>
    /// <param name="node">The device.</param>
    /// <param name="datapoint">Its number.</param>
    /// <param name="type">Its type.</param>
    /// <param name="value">The value.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result> SetDatapointAsync(ZigbeeNode node, byte datapoint, TuyaType type, object value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(value);
        byte[] data;
        try
        {
            data = type switch
            {
                TuyaType.Bool => [Convert.ToBoolean(value, CultureInfo.InvariantCulture) ? (byte)1 : (byte)0],
                TuyaType.Number => new ZigbeeWriter().UIntBigEndian((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture), 4).ToArray(),
                TuyaType.Enum => [Convert.ToByte(value, CultureInfo.InvariantCulture)],
                TuyaType.Bitmap => Convert.ToInt64(value, CultureInfo.InvariantCulture) is var bits && bits > 0xFFFF ? new ZigbeeWriter().UIntBigEndian((ulong)bits, 4).ToArray() : bits > 0xFF ? new ZigbeeWriter().UIntBigEndian((ulong)bits, 2).ToArray() : [(byte)bits],
                TuyaType.Text => System.Text.Encoding.UTF8.GetBytes((string)value),
                _ => (byte[])value,
            };
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException) { return Error.Validation(DomoticsErrors.Invalid, $"\"{value}\" does not fit data point {datapoint}."); }
        var endpoint = node.EndpointWith(ValueKey.TuyaCluster)?.Id ?? 1;
        // What was sent for this data point before does not matter any more.
        var payload = new Dictionary<string, object?> { ["seq"] = Interlocked.Increment(ref _tuyaSequence) & 0xFFFF, ["dpValues"] = new[] { new TuyaDatapointValue(datapoint, type, data) } };
        var command = ZclClusters.ManuSpecificTuya.Command("dataRequest");
        var sent = await RequestAsync(node, endpoint, ValueKey.TuyaCluster, false, command.Id, ZclCodec.WriteCommand(command, payload), null, new ZigbeeSendOptions { NoAnswer = true }, $"dp:{datapoint}", cancellationToken).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        Store(node, [(ValueKey.Tuya(datapoint, endpoint), type switch { TuyaType.Bool => data[0] != 0, TuyaType.Number or TuyaType.Enum or TuyaType.Bitmap => Convert.ToInt64(value, CultureInfo.InvariantCulture), _ => value })], false);
        return Result.Success();
    }

    /// <summary>Asks a Tuya device to tell all of its data points.</summary>
    public async Task<Result> QueryDatapointsAsync(ZigbeeNode node, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        var r = await CommandAsync(node, node.EndpointWith(ValueKey.TuyaCluster)?.Id ?? 1, ValueKey.TuyaCluster, ZclClusters.ManuSpecificTuya.Command("dataQuery"), null, new ZigbeeSendOptions { NoAnswer = true }, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }
}
