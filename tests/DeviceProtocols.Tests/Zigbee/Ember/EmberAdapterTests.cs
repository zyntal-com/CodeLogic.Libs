using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.Zigbee;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests.Zigbee.Ember;

/// <summary>The adapter for Silicon Labs sticks with a stick in memory, for the oldest version, the first with the new layouts, and the newest.</summary>
public class EmberAdapterTests
{
    private static readonly EmberTimings Fast = new()
    {
        Reset = TimeSpan.FromMilliseconds(500), ResetAttempts = 6, Network = TimeSpan.FromSeconds(1), Settle = TimeSpan.FromMilliseconds(1), Delivery = TimeSpan.FromSeconds(1), Answer = TimeSpan.FromSeconds(10),
        Busy = TimeSpan.FromMilliseconds(20), NetworkDown = TimeSpan.FromMilliseconds(20),
    };

    private readonly TestLogger _log = new();

    private EmberAdapter Make(FakeNcp ncp, EmberTimings? timings = null) => new(ncp, _log, timings ?? Fast);

    private async Task<EmberAdapter> RunningAsync(FakeNcp ncp, EmberTimings? timings = null)
    {
        var adapter = Make(ncp, timings);
        (await adapter.OpenAsync(default)).ValueOrThrow();
        (await adapter.ResumeAsync(default)).ThrowIfFailure();
        return adapter;
    }

    private static byte[] Last(FakeNcp ncp, EzspId id) => ncp.Commands.Last(c => c.Id == id).Data;

    // ── Versions ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(16)]
    [InlineData(19)]
    public async Task It_agrees_on_the_version_of_the_stick(int version)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = Make(ncp);
        var info = (await adapter.OpenAsync(default)).ValueOrThrow();
        Assert.Equal(version, adapter.ProtocolVersion);
        Assert.Equal("EmberZNet 7.4.3", info.Firmware);
        Assert.Equal("SkyConnect v1.0", info.Board);
        Assert.Equal(FakeNcp.Address, info.Address);
        Assert.Equal(new StoredNetwork(0x1A62, new IeeeAddress(0xDDDDDDDDDDDDDD01), 15, 3), info.Network);
        // Asks with the newest that it knows, and again with the one of the stick when that is another one.
        var asked = ncp.Commands.TakeWhile(c => c.Id == EzspId.Version).Select(c => (int)c.Data[0]);
        Assert.Equal(version == 19 ? [19] : [19, version], asked);
    }

    [Theory]
    [InlineData(8, "too old")]
    [InlineData(12, "too old")]
    [InlineData(20, "newer")]
    public async Task Other_versions_are_refused_and_nothing_more_is_sent(int version, string why)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = Make(ncp);
        var r = await adapter.OpenAsync(default);
        Assert.Equal(ZigbeeErrors.FirmwareNotSupported, r.Error!.Code);
        Assert.Contains(why, r.Error.Message);
        Assert.Single(ncp.Commands);
    }

    [Fact]
    public async Task Something_that_is_no_stick_is_an_error()
    {
        await using var adapter = Make(new FakeNcp { IgnoredResets = 99 }, Fast with { Reset = TimeSpan.FromMilliseconds(30) });
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await adapter.OpenAsync(default)).Error!.Code);
        Assert.False(adapter.IsRunning);
        using var stop = new CancellationTokenSource(20);
        await using var other = Make(new FakeNcp { IgnoredResets = 99 });
        Assert.Equal(DeviceProtocolsErrors.Cancelled, (await other.OpenAsync(stop.Token)).Error!.Code);
    }

    // ── Opening and continuing ──────────────────────────────────────────────

    [Fact]
    public async Task Opening_changes_nothing_that_is_stored()
    {
        var ncp = new FakeNcp();
        await using var adapter = Make(ncp);
        await adapter.OpenAsync(default);
        EzspId[] changing = [EzspId.LeaveNetwork, EzspId.FormNetwork, EzspId.SetInitialSecurityState, EzspId.ClearKeyTable, EzspId.EraseKeyTableEntry, EzspId.ImportLinkKey, EzspId.PermitJoining];
        Assert.DoesNotContain(ncp.Commands, c => changing.Contains(c.Id));
        Assert.DoesNotContain(ncp.Commands, c => c.Id == EzspId.SetValue && c.Data[0] is (byte)EzspValue.NwkFrameCounter or (byte)EzspValue.StackTokenWriting);
        // Sizes can only be set before the network starts, and the endpoints as well.
        var order = ncp.Commands.Select(c => c.Id).ToList();
        Assert.True(order.LastIndexOf(EzspId.SetConfiguration) < order.IndexOf(EzspId.NetworkInit) && order.LastIndexOf(EzspId.AddEndpoint) < order.IndexOf(EzspId.NetworkInit));
    }

    [Fact]
    public async Task It_has_an_endpoint_for_devices_and_one_for_green_power()
    {
        var ncp = new FakeNcp();
        await using var adapter = Make(ncp);
        await adapter.OpenAsync(default);
        var endpoints = ncp.Commands.Where(c => c.Id == EzspId.AddEndpoint).Select(c => c.Data).ToList();
        Assert.Equal([1, 242], endpoints.Select(e => (int)e[0]));
        // number, profile 0x0104, device 0x0065, version, 7 in and 18 out, and the first cluster
        Assert.Equal([1, 0x04, 0x01, 0x65, 0, 1, 7, 18, 0, 0], endpoints[0][..10]);
        Assert.Equal(8 + 2 * 25, endpoints[0].Length);
        Assert.Equal([0, 901, 0x0B84], ncp.Commands.Where(c => c.Id == EzspId.SetMulticastTableEntry).Select(c => c.Data[1] | c.Data[2] << 8));
    }

    [Fact]
    public async Task An_empty_stick_has_no_network_to_continue()
    {
        await using var adapter = Make(new FakeNcp { HasNetwork = false });
        Assert.Null((await adapter.OpenAsync(default)).ValueOrThrow().Network);
        Assert.Equal(DeviceProtocolsErrors.NetworkNotFound, (await adapter.ResumeAsync(default)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.NetworkNotFound, (await adapter.BackupAsync([], default)).Error!.Code);
    }

    [Fact]
    public async Task Continuing_twice_does_no_harm_and_a_router_cannot()
    {
        await using var adapter = await RunningAsync(new FakeNcp());
        Assert.True((await adapter.ResumeAsync(default)).IsSuccess);
        await using var router = Make(new FakeNcp { NodeType = 2 });
        await router.OpenAsync(default);
        Assert.Equal(DeviceProtocolsErrors.Refused, (await router.ResumeAsync(default)).Error!.Code);
    }

    // ── Forming and saving ──────────────────────────────────────────────────

    private static CoordinatorBackup Network(params BackupDevice[] devices) => new()
    {
        Coordinator = FakeNcp.Address, PanId = 0x2B3C, ExtendedPanId = new IeeeAddress(0x1122334455667788), Channel = 20, NetworkKey = [.. Enumerable.Repeat((byte)0xAB, 16)], Devices = devices,
    };

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public async Task A_new_network_takes_the_place_of_the_old_one(int version)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = Make(ncp);
        await adapter.OpenAsync(default);
        (await adapter.FormAsync(Network(), default)).ThrowIfFailure();
        Assert.Equal((0x2B3C, 0x1122334455667788ul, 20), (ncp.Pan, ncp.ExtendedPan, ncp.RadioChannel));
        Assert.Equal(Network().NetworkKey, ncp.NetworkKey);
        // trust centre with hashed link keys, both keys given, encrypted key needed, and the counter starts anew
        Assert.Equal(0x0B84, ncp.SecurityBits);
        Assert.Equal(0u, ncp.FrameCounter);
        var order = ncp.Commands.Select(c => c.Id).ToList();
        Assert.True(order.IndexOf(EzspId.LeaveNetwork) < order.IndexOf(EzspId.SetInitialSecurityState) && order.Contains(EzspId.ClearKeyTable));
        // The network survives without power.
        Assert.Equal([(byte)EzspValue.StackTokenWriting, 1, 1], Last(ncp, EzspId.SetValue));
        // Every new network has another key to make the others from.
        var first = ncp.LinkKey;
        (await adapter.FormAsync(Network(), default)).ThrowIfFailure();
        Assert.NotEqual(first, ncp.LinkKey);
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public async Task A_backup_goes_into_another_stick_with_everything(int version)
    {
        var device = new BackupDevice(new IeeeAddress(0x00158D0001020304)) { LinkKey = [.. Enumerable.Repeat((byte)0x5C, 16)] };
        var old = new FakeNcp(version) { KeyTable = { [2] = (device.Address.Value, device.LinkKey!) } };
        await using var from = await RunningAsync(old);
        var backup = (await from.BackupAsync([device.Address], default)).ValueOrThrow();
        Assert.Equal((0x1A62, 15, 3, 1, 123_456u), (backup.PanId, backup.Channel, backup.UpdateId, backup.KeySequence, backup.FrameCounter));
        Assert.Equal(new IeeeAddress(0xDDDDDDDDDDDDDD01), backup.ExtendedPanId);
        Assert.Equal(FakeNcp.Address, backup.Coordinator);
        Assert.Equal(old.NetworkKey, backup.NetworkKey);
        Assert.Equal(old.LinkKey, backup.EmberHashedLinkKey);
        var saved = Assert.Single(backup.Devices);
        Assert.Equal((device.Address, 77u, 88u), (saved.Address, saved.SendCounter, saved.ReceiveCounter));
        Assert.Equal(device.LinkKey, saved.LinkKey);

        var empty = new FakeNcp(version) { HasNetwork = false, NetworkKey = new byte[16], LinkKey = new byte[16], KeyTable = { [3] = (1, new byte[16]) } };
        await using var to = Make(empty);
        await to.OpenAsync(default);
        (await to.FormAsync(backup, default)).ThrowIfFailure();
        Assert.Equal(old.NetworkKey, empty.NetworkKey);
        Assert.Equal(old.LinkKey, empty.LinkKey);
        Assert.Equal((old.Pan, old.ExtendedPan, old.RadioChannel, old.UpdateId, old.KeySequence), (empty.Pan, empty.ExtendedPan, empty.RadioChannel, empty.UpdateId, empty.KeySequence));
        Assert.Equal(123_456u + 10_000, empty.FrameCounter); // the network went on since the backup
        Assert.Equal(0x1B84, empty.SecurityBits); // and it keeps that counter
        Assert.Equal(device.Address.Value, Assert.Single(empty.KeyTable).Value.Address);
        Assert.DoesNotContain(empty.Commands, c => c.Id is EzspId.LeaveNetwork or EzspId.ClearKeyTable);
    }

    [Fact]
    public async Task More_keys_than_the_stick_has_room_for_do_not_stop_a_restore()
    {
        var ncp = new FakeNcp { HasNetwork = false };
        await using var adapter = Make(ncp);
        await adapter.OpenAsync(default);
        var devices = Enumerable.Range(1, 6).Select(i => new BackupDevice(new IeeeAddress((ulong)i)) { LinkKey = new byte[16] }).ToArray();
        (await adapter.FormAsync(Network(devices) with { FrameCounter = uint.MaxValue - 5 }, default)).ThrowIfFailure();
        Assert.Equal(4, ncp.KeyTable.Count);
        Assert.Equal(uint.MaxValue, ncp.FrameCounter);
        Assert.Contains("room for 4", _log.All);
    }

    [Fact]
    public async Task A_stick_that_refuses_to_form_is_an_error()
    {
        var ncp = new FakeNcp { HasNetwork = false };
        ncp.Answers[EzspId.FormNetwork] = _ => ncp.Refuse(SlStatus.InvalidParameter, 0x02);
        await using var adapter = Make(ncp);
        await adapter.OpenAsync(default);
        var r = await adapter.FormAsync(Network(), default);
        Assert.Equal(ZigbeeErrors.AdapterRefused, r.Error!.Code);
        Assert.Contains("InvalidParameter", r.Error.Message);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await adapter.FormAsync(Network() with { Channel = 27 }, default)).Error!.Code);
    }

    [Fact]
    public async Task Keys_are_never_in_the_log()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        var backup = (await adapter.BackupAsync([], default)).ValueOrThrow();
        await adapter.FormAsync(backup, default);
        await adapter.AddJoinKeyAsync(new IeeeAddress(5), backup.NetworkKey, default);
        foreach (var key in new[] { backup.NetworkKey, backup.EmberHashedLinkKey! })
        {
            Assert.DoesNotContain(Convert.ToHexString(key)[..12], _log.All, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(string.Join(",", key[..4]), _log.All);
        }
    }

    // ── Sending ─────────────────────────────────────────────────────────────

    private static readonly ApsRequest Toggle = new(Delivery.Device, 51678, 6, [0x01, 0x04, 0x02]) { DestinationEndpoint = 1 };

    [Fact]
    public async Task A_message_has_the_recorded_layout()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        for (var i = 0; i < 3; i++) (await adapter.SendAsync(Toggle with { Data = [0x01, 0x04, 0x00] }, default)).ThrowIfFailure();
        // herdsman's SEND_UNICAST_ASH_RAW: the third message, "off" to device 51678
        var recorded = new AshParser();
        AshFrame frame = default;
        foreach (var b in Convert.FromHexString("706521a9602a156c90904b23aa5493098d4e27abeece648af9c677b97e")) recorded.Push(b, out frame, out _);
        Assert.Equal(AshFrame.Mix(frame.Data)[5..], Last(ncp, EzspId.SendUnicast));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public async Task Sending_tells_whether_the_message_arrived(int version)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = await RunningAsync(ncp);
        Assert.True((await adapter.SendAsync(Toggle, default)).IsSuccess);
        ncp.Answers[EzspId.SendUnicast] = d => { _ = Task.Run(() => ncp.Delivered(d, false)); return [.. ncp.Ok, 1]; };
        Assert.Equal(DeviceProtocolsErrors.Unreachable, (await adapter.SendAsync(Toggle, default)).Error!.Code);
        ncp.Answers[EzspId.SendUnicast] = _ => [.. ncp.Ok, 1]; // and never tells
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await adapter.SendAsync(Toggle, default)).Error!.Code);
        using var stop = new CancellationTokenSource(30);
        Assert.Equal(DeviceProtocolsErrors.Cancelled, (await adapter.SendAsync(Toggle, stop.Token)).Error!.Code);
    }

    [Fact]
    public async Task Many_messages_at_once_do_not_get_mixed_up()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        // Those to even addresses do not arrive, and the news come late and in another order.
        ncp.Answers[EzspId.SendUnicast] = d => { _ = Task.Run(async () => { await Task.Delay(Random.Shared.Next(40)); ncp.Delivered(d, d[1] % 2 == 1); }); return [.. ncp.Ok, 1]; };
        var results = await Task.WhenAll(Enumerable.Range(1, 40).Select(async i => (i, Result: await adapter.SendAsync(Toggle with { Destination = (ushort)i }, default))));
        Assert.All(results, r => Assert.Equal(r.i % 2 == 1, r.Result.IsSuccess));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public async Task A_busy_stick_is_asked_again(int version)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = await RunningAsync(ncp);
        var tries = 0;
        ncp.Answers[EzspId.SendUnicast] = d =>
        {
            if (++tries < 3) return [.. tries == 1 ? ncp.Refuse(SlStatus.AllocationFailed, 0x18) : ncp.Refuse(SlStatus.Busy, 0xA1), 0];
            _ = Task.Run(() => ncp.Delivered(d, true));
            return [.. ncp.Ok, 1];
        };
        Assert.True((await adapter.SendAsync(Toggle, default)).IsSuccess);
        Assert.Equal(3, tries);
        ncp.Answers[EzspId.SendUnicast] = _ => { tries++; return [.. ncp.Refuse(SlStatus.MaxMessageLimitReached, 0x72), 0]; };
        Assert.Equal(DeviceProtocolsErrors.Busy, (await adapter.SendAsync(Toggle, default)).Error!.Code);
        Assert.Equal(6, tries);
        ncp.Answers[EzspId.SendUnicast] = _ => { tries++; return [.. ncp.Refuse(SlStatus.MessageTooLong, 0x74), 0]; };
        Assert.Equal(ZigbeeErrors.AdapterRefused, (await adapter.SendAsync(Toggle, default)).Error!.Code);
        Assert.Equal(7, tries); // that does not get better
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public async Task Groups_and_broadcasts_go_out_without_waiting_for_anyone(int version)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = await RunningAsync(ncp);
        (await adapter.SendAsync(Toggle with { Delivery = Delivery.Group, Destination = 7 }, default)).ThrowIfFailure();
        (await adapter.SendAsync(Toggle with { Delivery = Delivery.Broadcast, Destination = ZigbeeIds.AllAwake, DestinationEndpoint = 0xFF }, default)).ThrowIfFailure();
        byte[] aps = [0x04, 0x01, 6, 0, 1, 0xFF, 0x40, 0x11];
        Assert.Equal(version == 13 ? [.. aps, 7, 0, 0, 12, 12, 0, 3, 1, 4, 2] : [.. aps, 7, 0, 0, 12, 0, 0, 0xFF, 0xFF, 0, 0, 0, 3, 1, 4, 2], Last(ncp, EzspId.SendMulticast));
        Assert.Equal(version == 13 ? [0xFD, 0xFF, .. aps, 0xFD, 0xFF, 0, 12, 0, 3, 1, 4, 2] : [0xFF, 0xFF, 0xFD, 0xFF, 0, .. aps, 0xFD, 0xFF, 0, 12, 0, 0, 3, 1, 4, 2], Last(ncp, EzspId.SendBroadcast));
    }

    // ── Coming in ───────────────────────────────────────────────────────────

    private static BlockingCollection<T> Listen<T>(Action<Action<T>> add)
    {
        var all = new BlockingCollection<T>();
        add(all.Add);
        return all;
    }

    private static T Take<T>(BlockingCollection<T> all) => all.TryTake(out var item, 3000) ? item : throw new TimeoutException("Nothing came.");

    [Fact]
    public async Task A_recorded_message_comes_in()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        var messages = Listen<ApsMessage>(a => adapter.MessageReceived += a);
        // herdsman's INCOMING_MESSAGE_HANDLER_FN2_EZSP, without its five header bytes
        ncp.Tell(EzspId.IncomingMessage, w => w.Bytes(Convert.FromHexString("000401060001010001000070dec90000000000000000ffff0300060000000518040b000002")));
        var m = Take(messages);
        Assert.Equal((51678, 6, 260, 1, 1, 3), (m.Source, m.ClusterId, m.ProfileId, m.SourceEndpoint, m.DestinationEndpoint, m.LinkQuality));
        Assert.Equal("18040b0000", Convert.ToHexStringLower(m.Data));
        Assert.Null(m.GroupId);
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public async Task Messages_and_answers_of_device_objects_come_in(int version)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = await RunningAsync(ncp);
        var messages = Listen<ApsMessage>(a => adapter.MessageReceived += a);
        var zdo = Listen<ZdoMessage>(a => adapter.ZdoReceived += a);
        ncp.Message(5, 0x0104, 6, 1, 1, 0, 0, [1]); // our own broadcast comes back, and does not count
        ncp.Message(2, 0x0104, 0x0402, 2, 1, 901, 0x1234, [0x18, 1, 0x0A]);
        var m = Take(messages);
        Assert.Equal((0x1234, 0x0402, 2, (ushort?)901, 200, (int?)-61, false), (m.Source, m.ClusterId, m.SourceEndpoint, m.GroupId, m.LinkQuality, m.Signal, m.WasBroadcast));
        (await adapter.SendZdoAsync(new ZdoMessage(0x1234, 0x0005, [0x34, 0x12]), default)).ThrowIfFailure();
        var sent = Last(ncp, EzspId.SendUnicast);
        Assert.Equal([3, 1, 0x34, 0x12], sent[^4..]); // three bytes: the sequence number, and what was given
        ncp.Message(0, 0, 0x8005, 0, 0, 0, 0x1234, [1, 0, 0x34, 0x12, 1, 1]);
        var answer = Take(zdo);
        Assert.Equal((0x1234, 0x8005), (answer.Node, answer.ClusterId));
        Assert.Equal([0, 0x34, 0x12, 1, 1], answer.Data);
        (await adapter.SendZdoAsync(new ZdoMessage(ZigbeeIds.AllRouters, 0x0036, [60, 1]), default)).ThrowIfFailure();
        Assert.Equal([3, 2, 60, 1], Last(ncp, EzspId.SendBroadcast)[^4..]);
    }

    [Fact]
    public async Task A_green_power_switch_comes_in_as_from_a_router()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        var messages = Listen<ApsMessage>(a => adapter.MessageReceived += a);
        // status, link, sequence, by source ID, 0x0171F886, filler, endpoint, security level 2, key type 4, no, one way, counter 7, command 0x22 (toggle), check sum, table, nothing
        ncp.Tell(EzspId.GreenPowerMessage, w => w.Byte(0).Byte(180).Byte(9).Byte(0).UInt32(0x0171F886).UInt32(0).Byte(0).Byte(2).Byte(4).Byte(0).Byte(0).UInt32(7).Byte(0x22).UInt32(0).Byte(0xFF).Byte(0));
        var m = Take(messages);
        Assert.Equal((0xF886, 0x0021, 242, 180), (m.Source, m.ClusterId, m.DestinationEndpoint, m.LinkQuality));
        Assert.Equal("01" + "09" + "00" + "8004" + "86f87101" + "07000000" + "22" + "00", Convert.ToHexStringLower(m.Data));
    }

    // ── Joining ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Opening_the_network_gives_devices_the_key_that_all_know()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        (await adapter.PermitJoinAsync(60, default)).ThrowIfFailure();
        Assert.Equal([.. Enumerable.Repeat((byte)0xFF, 8), .. "ZigBeeAlliance09"u8], Last(ncp, EzspId.ImportTransientKey));
        Assert.Equal([0, 0x03], Last(ncp, EzspId.SetPolicy)); // new ones, and those that come back
        Assert.Equal([60], Last(ncp, EzspId.PermitJoining));
        (await adapter.PermitJoinAsync(0, default)).ThrowIfFailure();
        Assert.Contains(ncp.Commands, c => c.Id == EzspId.ClearTransientLinkKeys);
        Assert.Equal([0, 0x02], Last(ncp, EzspId.SetPolicy)); // only those that come back
        Assert.Equal([0], Last(ncp, EzspId.PermitJoining));
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await adapter.PermitJoinAsync(255, default)).Error!.Code);
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public async Task An_install_code_is_for_one_device(int version)
    {
        var ncp = new FakeNcp(version);
        await using var adapter = await RunningAsync(ncp);
        byte[] key = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
        (await adapter.AddJoinKeyAsync(new IeeeAddress(0x0102030405060708), key, default)).ThrowIfFailure();
        Assert.Equal([8, 7, 6, 5, 4, 3, 2, 1, .. key, .. version == 13 ? new byte[] { 0 } : []], Last(ncp, EzspId.ImportTransientKey));
    }

    [Fact]
    public async Task Devices_join_and_leave()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        var joined = Listen<(IeeeAddress, ushort)>(a => adapter.DeviceJoined += (i, n) => a((i, n)));
        var left = Listen<(IeeeAddress, ushort)>(a => adapter.DeviceLeft += (i, n) => a((i, n)));
        ncp.Join(0x1111, 0x00158D00AABBCCDD, 1, 2); // was not let in
        ncp.Join(0x2222, 0x00158D00AABBCCDE, 1, 0);
        Assert.Equal((new IeeeAddress(0x00158D00AABBCCDE), 0x2222), Take(joined));
        ncp.Join(0x2222, 0x00158D00AABBCCDE, 2, 3);
        Assert.Equal((new IeeeAddress(0x00158D00AABBCCDE), 0x2222), Take(left));
        Assert.Contains("was not let in", _log.All);
    }

    [Fact]
    public async Task For_a_device_of_Aqara_the_coordinator_has_its_maker_until_the_network_closes()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp);
        var joined = Listen<ushort>(a => adapter.DeviceJoined += (_, n) => a(n));
        var before = ncp.Commands.Count(c => c.Id == EzspId.SetManufacturerCode);
        adapter.ManufacturerCodeFor = d => d.Value >> 40 == 0x54EF44 ? (ushort)0x115F : null;
        ncp.Join(1, 0x54EF441000000001, 1, 0);
        Take(joined);
        Assert.Equal([0x5F, 0x11], Last(ncp, EzspId.SetManufacturerCode)); // it is set when the device is told about
        ncp.TellStatus(SlStatus.NetworkClosed, 0x9D);
        for (var i = 0; i < 200 && ncp.Commands.Count(c => c.Id == EzspId.SetManufacturerCode) < before + 2; i++) await Task.Delay(10);
        Assert.Equal([0x49, 0x10], Last(ncp, EzspId.SetManufacturerCode));
    }

    // ── The end ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stick_that_is_gone_is_told_once_and_nobody_waits(bool unplugged)
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp, Fast with { Delivery = TimeSpan.FromSeconds(30) });
        var lost = Listen<string>(a => adapter.Lost += a);
        ncp.Answers[EzspId.SendUnicast] = _ => [.. ncp.Ok, 1];
        var waiting = adapter.SendAsync(Toggle, default);
        ncp.Answers[EzspId.SetRadioPower] = _ => null; // it does not come to the answer any more
        var command = adapter.SetTransmitPowerAsync(8, default);
        await Task.Delay(50);
        if (unplugged) ncp.Unplug();
        else ncp.Raw("1ac1020b0a527e");
        Assert.Equal(DeviceProtocolsErrors.NotConnected, (await waiting.WaitAsync(TimeSpan.FromSeconds(1))).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.NotConnected, (await command.WaitAsync(TimeSpan.FromSeconds(1))).Error!.Code);
        Take(lost);
        Assert.False(lost.TryTake(out _, 100));
        Assert.False(adapter.IsRunning);
        Assert.Equal(DeviceProtocolsErrors.NotConnected, (await adapter.SendAsync(Toggle, default)).Error!.Code);
    }

    [Fact]
    public async Task A_command_without_an_answer_means_that_the_stick_is_gone()
    {
        var ncp = new FakeNcp();
        await using var adapter = await RunningAsync(ncp, Fast with { Answer = TimeSpan.FromMilliseconds(200) });
        var lost = Listen<string>(a => adapter.Lost += a);
        ncp.Answers[EzspId.SetRadioPower] = _ => null;
        Assert.True((await adapter.SetTransmitPowerAsync(8, default)).IsFailure);
        Assert.Contains("did not answer", Take(lost));
    }

    [Fact]
    public async Task Closing_it_is_not_told_as_a_loss()
    {
        var ncp = new FakeNcp();
        var adapter = await RunningAsync(ncp);
        var lost = Listen<string>(a => adapter.Lost += a);
        await adapter.DisposeAsync();
        await adapter.DisposeAsync();
        Assert.False(lost.TryTake(out _, 100));
        Assert.False(ncp.IsOpen);
    }
}
