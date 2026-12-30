using CL.DeviceProtocols.Protocols.Zigbee;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests.Zigbee.ZStack;

public sealed class ZStackAdapterTests : IAsyncDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly IeeeAddress Device = IeeeAddress.Parse("0x00124b0012345678");
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan Late = TimeSpan.FromMilliseconds(250);

    private static readonly ZStackTimings Fast = new()
    {
        BootloaderPing = Late, BootloaderStart = Short, Ping = Late, Request = TimeSpan.FromSeconds(2), Light = Late, StoreCheck = Short, StoreSettle = Short, Start = TimeSpan.FromSeconds(2), Commissioning = TimeSpan.FromSeconds(2),
        Reset = TimeSpan.FromSeconds(2), Confirm = Late, GroupConfirm = Late, ZdoAnswer = Late, Retry = Short, RouteSettle = Short, ManySettle = Short,
    };

    private readonly TestLogger _log = new();
    private FakeZStack _stick = null!;
    private ZStackAdapter _adapter = null!;

    private ZStackAdapter Make(FakeZStack stick)
    {
        _stick = stick;
        return _adapter = new ZStackAdapter(stick, _log, Fast);
    }

    public ValueTask DisposeAsync() => _adapter is null ? ValueTask.CompletedTask : _adapter.DisposeAsync();

    private static CoordinatorBackup New(ushort pan = 0x1A62, int channel = 15) => new()
    {
        Coordinator = IeeeAddress.Parse("0x00124b0009d69f77"), PanId = pan, ExtendedPanId = IeeeAddress.Parse("0x1122334455667788"), Channel = channel,
        NetworkKey = Convert.FromHexString("AB0102030405060708090A0B0C0D0E0F"),
    };

    private static CoordinatorBackup Old() => CoordinatorBackup.Read(ZStackVectors.Backup).ValueOrThrow();

    private async Task<ZStackAdapter> RunningAsync(FakeZStack? stick = null)
    {
        var a = Make(stick ?? new FakeZStack());
        (await a.OpenAsync(None)).ValueOrThrow();
        (await a.FormAsync(New(), None)).ThrowIfFailure();
        return a;
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 400; i++) { if (done()) return; await Task.Delay(5); }
        Assert.Fail(what);
    }

    // ── Opening ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("3.x.0", "Z-Stack 3.x.0, 20240710", 16)]
    [InlineData("3.0.x aligned", "Z-Stack 3.0.x, 20240710", 2)]
    [InlineData("3.0.x packed", "Z-Stack 3.0.x, 20240710", 2)]
    public async Task An_empty_stick_tells_what_it_is_and_is_not_changed(string memory, string firmware, int concurrent)
    {
        var a = Make(new FakeZStack(memory));
        var before = Snapshot();
        var info = (await a.OpenAsync(None)).ValueOrThrow();
        Assert.Equal((firmware, "0x00124b0009d69f77", null), (info.Firmware, info.Address.ToString(), info.Network));
        Assert.Equal(concurrent, a.MaxConcurrent);
        Assert.Equal(before, Snapshot());
        Assert.Equal(0, _stick.Resets);
        Assert.Equal(DeviceProtocolsErrors.Refused, CodeOf(await a.ResumeAsync(None)));
    }

    private string Snapshot() => string.Join('\n', _stick.Items.OrderBy(i => i.Key).Select(i => $"{i.Key} {Convert.ToHexString(i.Value)}").Concat(_stick.Tables.OrderBy(t => t.Key).Select(t => $"{t.Key} {Convert.ToHexString(t.Value)}")));
    private static string? CodeOf(Result r) => r.IsFailure ? r.Error!.Code : null;

    [Fact]
    public async Task A_stick_with_a_network_goes_on_with_it()
    {
        await RunningAsync();
        var (items, tables) = (_stick.Items, _stick.Tables);
        await _adapter.DisposeAsync();

        var again = new FakeZStack { Runs = false };
        foreach (var i in items) again.Items[i.Key] = i.Value;
        foreach (var t in tables) again.Tables[t.Key] = t.Value;
        var a = Make(again);
        var before = Snapshot();
        Assert.Equal(new StoredNetwork(0x1A62, IeeeAddress.Parse("0x1122334455667788"), 15), (await a.OpenAsync(None)).ValueOrThrow().Network);
        Assert.Equal(before, Snapshot());
        (await a.ResumeAsync(None)).ThrowIfFailure();
        Assert.True(again.Runs);
        Assert.Equal(before, Snapshot());
        Assert.Equal((byte[])[1, 2, 3, 4, 5, 6, 8, 10, 11, 12, 13, 47, 110, 239, 242], again.Endpoints.Order());
        foreach (var e in again.Endpoints) Assert.Contains(ZStackVectors.Command($"register{e}"), again.Requests);
        foreach (var c in new[] { "ping", "version", "address", "deviceInfo", "startup", "findGroup", "addGroup" }) Assert.Contains(ZStackVectors.Command(c), again.Requests);
        Assert.Equal(0, again.Resets);
    }

    [Fact]
    public async Task It_leaves_the_bootloader()
    {
        var a = Make(new FakeZStack { InBootloader = true });
        Assert.StartsWith("Z-Stack 3.x.0", (await a.OpenAsync(None)).ValueOrThrow().Firmware);
    }

    [Fact]
    public async Task Something_else_is_recognised_as_such()
    {
        var stick = new FakeZStack();
        stick.Silent.Add((1, 1));
        var r = await Make(stick).OpenAsync(None);
        Assert.Equal(DeviceProtocolsErrors.Unreachable, r.Error!.Code);
    }

    [Fact]
    public async Task Old_firmware_without_a_version_is_1_2()
    {
        var stick = new FakeZStack("3.0.x packed") { Product = FakeZStack.V12 };
        stick.Unknown.Add((1, 2));
        Assert.Equal("Z-Stack 1.2", (await Make(stick).OpenAsync(None)).ValueOrThrow().Firmware);
    }

    [Fact]
    public async Task An_unknown_kind_of_firmware_is_refused()
    {
        Assert.Equal(ZigbeeErrors.FirmwareNotSupported, (await Make(new FakeZStack { Product = 7 }).OpenAsync(None)).Error!.Code);
    }

    // ── Making a network ────────────────────────────────────────────────────

    [Theory]
    [InlineData("3.x.0")]
    [InlineData("3.0.x aligned")]
    [InlineData("3.0.x packed")]
    public async Task A_new_network_is_made(string memory)
    {
        var a = Make(new FakeZStack(memory));
        (await a.OpenAsync(None)).ValueOrThrow();
        (await a.FormAsync(New(channel: 21), None)).ThrowIfFailure();
        Assert.True(_stick.Runs);
        Assert.Equal([0x55], _stick.Items[96]);
        Assert.Equal([0], _stick.Items[3]);
        foreach (var c in new[] { "reset", "channel", "noSecondChannel", "form", "networkInfo" }) Assert.Contains(ZStackVectors.Command(c), _stick.Requests);
        var b = (await a.BackupAsync([], None)).ValueOrThrow();
        Assert.True(b.IsSameNetwork(New(channel: 21)));
        Assert.Equal((21, 1250u, 0), (b.Channel, b.FrameCounter, b.Devices.Count)); // it did not count yet
        Assert.DoesNotContain("AB0102030405", _log.All, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Another_network_with_the_number_is_told()
    {
        var a = Make(new FakeZStack { OtherPanId = 0x1A63 });
        (await a.OpenAsync(None)).ValueOrThrow();
        Assert.Equal(DeviceProtocolsErrors.Refused, CodeOf(await a.FormAsync(New(), None)));
        // Halfway is not a network of somebody.
        Assert.False(_stick.Items.ContainsKey(96));
    }

    [Fact]
    public async Task Z_Stack_1_2_makes_networks_but_takes_none_over()
    {
        var stick = new FakeZStack("3.0.x packed") { Product = FakeZStack.V12, Revision = 20190425 };
        foreach (var i in stick.Items.Keys.Where(k => k is 58 or 59 or 76 or >= 117 and < 130 or >= 257).ToList()) stick.Items.Remove(i);
        var a = Make(stick);
        (await a.OpenAsync(None)).ValueOrThrow();
        Assert.Equal(ZigbeeErrors.FirmwareNotSupported, CodeOf(await a.FormAsync(Old(), None)));
        (await a.FormAsync(New(), None)).ThrowIfFailure();
        Assert.Equal([0x55], stick.Items[3840]);
        Assert.Equal("FFFFFFFFFFFFFFFF5A6967426565416C6C69616E636530390000000000000000", Convert.ToHexString(stick.Items[257]));
        var b = (await a.BackupAsync([], None)).ValueOrThrow();
        Assert.True(b.IsSameNetwork(New()));
        Assert.Equal((0u, null), (b.FrameCounter, b.ZStackLinkKeySeed));
        Assert.Equal(DeviceProtocolsErrors.NotSupported, CodeOf(await a.AddJoinKeyAsync(Device, new byte[16], None)));
    }

    // ── Taking a network over: the memory must be the same as after zigbee-herdsman ─────────────

    [Theory]
    [InlineData("3.x.0")]
    [InlineData("3.0.x aligned")]
    [InlineData("3.0.x packed")]
    public async Task A_backup_leaves_the_memory_that_herdsman_leaves(string memory)
    {
        var a = Make(new FakeZStack(memory));
        (await a.OpenAsync(None)).ValueOrThrow();
        (await a.FormAsync(Old(), None)).ThrowIfFailure();
        var after = ZStackVectors.Restore(memory)["after"]!;
        foreach (var (id, expected) in ZStackVectors.Items(after))
        {
            if (id is 98 or 132) continue; // the settings, which herdsman writes in a later step
            // Behind a key can be a filler, which stays as the firmware made it.
            Range compared = id is 58 or 59 ? ..17 : ..;
            Assert.True(expected[compared].AsSpan().SequenceEqual(_stick.Items[id][compared]), $"item {id}: {Convert.ToHexString(expected)} but {Convert.ToHexString(_stick.Items[id])}");
        }
        foreach (var (id, expected) in ZStackVectors.Tables(after)) Assert.True(expected.AsSpan().SequenceEqual(_stick.Tables[id]), $"table {id}");
        Assert.Equal("01030507090B0D0F00020406080A0C0D", Convert.ToHexString(_stick.Items[98]));
        Assert.Equal([0, 0, 0x20, 0], _stick.Items[132]);
        Assert.Equal(2, _stick.Resets);
        Assert.True(_stick.Runs);

        // And read again, it is what herdsman reads.
        var mine = (await a.BackupAsync([], None)).ValueOrThrow();
        var theirs = CoordinatorBackup.Read(ZStackVectors.Restore(memory)["readAgain"]!.ToJsonString()).ValueOrThrow();
        Assert.Equal(theirs.ToJson("", default).ToJsonString(), mine.ToJson("", default).ToJsonString());
        Assert.Equal(Old().FrameCounter + 2500, mine.FrameCounter);
        Assert.DoesNotContain("0e768569dd935d8e", _log.All, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("01030507090b0d0f", _log.All, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_network_that_is_too_big_is_refused()
    {
        var a = Make(new FakeZStack());
        (await a.OpenAsync(None)).ValueOrThrow();
        var many = Old() with { Devices = [.. Enumerable.Range(1, 17).Select(i => new BackupDevice(new IeeeAddress((ulong)i)) { NetworkAddress = (ushort)i, IsChild = true })] };
        var r = await a.FormAsync(many, None);
        Assert.Equal(DeviceProtocolsErrors.Refused, CodeOf(r));
        Assert.False(_stick.Items.ContainsKey(96));
    }

    // ── Sending ─────────────────────────────────────────────────────────────

    private static ApsRequest Message(Delivery delivery = Delivery.Device, ushort to = 0x1234) => new(delivery, to, 6, [0x10, 1, 2, 3, 4]) { Address = Device, DestinationEndpoint = delivery == Delivery.Device ? (byte)3 : (byte)0xFF };

    // The transaction number depends on what was sent before.
    private static string Without(byte[] frame, int transactionAt) => Convert.ToHexString([.. frame[4..transactionAt], .. frame[(transactionAt + 1)..^1]]);

    [Fact]
    public async Task Messages_have_the_form_that_herdsman_gives_them()
    {
        var a = await RunningAsync();
        (await a.SendAsync(Message(), None)).ThrowIfFailure();
        Assert.Equal(Without(ZStackVectors.Command("send"), 10), Without(_stick.Requests[^1], 10));
        (await a.SendAsync(Message(Delivery.Group, 0x0ABC), None)).ThrowIfFailure();
        Assert.Equal(Without(ZStackVectors.Command("sendToGroup"), 19), Without(_stick.Requests[^1], 19));
        (await a.SendAsync(Message(Delivery.Broadcast, 0xFFFD), None)).ThrowIfFailure();
        Assert.Equal(Without(ZStackVectors.Command("sendToAll"), 19), Without(_stick.Requests[^1], 19));
        (await a.SendAsync(Message() with { ProfileId = ZigbeeIds.GreenPowerProfile }, None)).ThrowIfFailure();
        Assert.Equal(242, _stick.Sent(4, 1)[^1][3]);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, CodeOf(await a.SendAsync(Message() with { ProfileId = 0x7777 }, None)));
        Assert.Equal(DeviceProtocolsErrors.Invalid, CodeOf(await a.SendAsync(Message() with { Data = new byte[240] }, None)));
    }

    [Theory]
    [InlineData(0xE1)] // the channel is busy
    [InlineData(0x11)] // the buffer is full
    [InlineData(0xE9)] // not acknowledged
    public async Task A_message_is_sent_again(int first)
    {
        var a = await RunningAsync();
        _stick.Confirmations.Enqueue((byte)first);
        (await a.SendAsync(Message(), None)).ThrowIfFailure();
        Assert.Equal(2, _stick.Sent(4, 1).Count);
    }

    [Fact]
    public async Task A_device_that_does_not_answer_is_unreachable_after_five_attempts()
    {
        var a = await RunningAsync();
        for (var i = 0; i < 5; i++) _stick.Confirmations.Enqueue(0xE9);
        _stick.NodeNow = 0x4321;
        var r = await a.SendAsync(Message(), None);
        Assert.Equal(DeviceProtocolsErrors.Unreachable, CodeOf(r));
        Assert.Contains("MacNoAcknowledge", r.Error!.Message);
        // As in herdsman: another route after the second time, and after the third it is asked for its short address, which is a new one here.
        Assert.Equal([0x1234, 0x1234, 0x1234, 0x4321, 0x4321], _stick.Sent(4, 1).Select(d => d[0] | d[1] << 8));
        Assert.Equal([0x1234, 0x4321], _stick.Sent(5, 0x45).Select(d => d[0] | d[1] << 8));
        Assert.Contains(ZStackVectors.Command("route"), _stick.Requests);
    }

    [Theory]
    [InlineData(0xB7)] // the device itself did not confirm
    [InlineData(null)]
    public async Task Other_failures_are_not_tried_again(int? status)
    {
        var a = await RunningAsync();
        _stick.Confirmations.Enqueue((byte?)status);
        Assert.Equal(DeviceProtocolsErrors.Unreachable, CodeOf(await a.SendAsync(Message(), None)));
        Assert.Single(_stick.Sent(4, 1));
    }

    [Fact]
    public async Task A_child_that_moved_is_taken_out_of_the_table_and_put_back_when_that_does_not_help()
    {
        var a = await RunningAsync();
        for (var i = 0; i < 3; i++) _stick.Confirmations.Enqueue(0xF0);
        (await a.SendAsync(Message(), None)).ThrowIfFailure();
        foreach (var c in new[] { "findChild", "removeChild", "addChild" }) Assert.Contains(ZStackVectors.Command(c), _stick.Requests);
        // Older firmware cannot do that.
        await _adapter.DisposeAsync();
        a = await RunningAsync(new FakeZStack("3.0.x aligned"));
        for (var i = 0; i < 2; i++) _stick.Confirmations.Enqueue(0xF0);
        (await a.SendAsync(Message(), None)).ThrowIfFailure();
        Assert.Empty(_stick.Sent(7, 0x4A));
    }

    [Fact]
    public async Task A_group_is_tried_again_and_told_when_it_fails()
    {
        var a = await RunningAsync();
        _stick.Confirmations.Enqueue(0xE1);
        (await a.SendAsync(Message(Delivery.Group, 0x0ABC), None)).ThrowIfFailure();
        Assert.Equal(2, _stick.Sent(4, 2).Count);
        _stick.Confirmations.Enqueue(0xC2);
        Assert.Equal(DeviceProtocolsErrors.Unreachable, CodeOf(await a.SendAsync(Message(Delivery.Group, 0x0ABC), None)));
    }

    [Fact]
    public async Task Many_messages_at_once_are_not_mixed_up()
    {
        var a = await RunningAsync();
        var all = await Task.WhenAll(Enumerable.Range(0, 300).Select(i => a.SendAsync(Message(to: (ushort)(i + 1)), None)));
        Assert.All(all, r => Assert.True(r.IsSuccess));
        Assert.DoesNotContain(_stick.Sent(4, 1), d => d[6] == 0);
    }

    [Fact]
    public async Task Waiting_can_be_stopped()
    {
        var a = await RunningAsync();
        _stick.Confirmations.Enqueue(null);
        using var stop = new CancellationTokenSource(20);
        Assert.Equal(DeviceProtocolsErrors.Cancelled, CodeOf(await a.SendAsync(Message(), stop.Token)));
        (await a.SendAsync(Message(), None)).ThrowIfFailure();
    }

    // ── What comes in ───────────────────────────────────────────────────────

    private async Task<T> ReceiveAsync<T>(Action<Action<T>> listen, params byte[] bytes)
    {
        var got = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        listen(x => got.TrySetResult(x));
        _stick.Send(bytes);
        return await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Messages_come_in()
    {
        var a = await RunningAsync();
        var m = await ReceiveAsync<ApsMessage>(h => a.MessageReceived += h, ZStackVectors.Received("message"));
        Assert.Equal((0x1234, 6, 3, 1, 127, null, false, 0x0104, "180A0001FF"), (m.Source, m.ClusterId, m.SourceEndpoint, m.DestinationEndpoint, m.LinkQuality, m.GroupId, m.WasBroadcast, m.ProfileId, Convert.ToHexString(m.Data)));
    }

    [Fact]
    public async Task Messages_to_a_group_and_long_ones_come_in()
    {
        var a = await RunningAsync();
        List<ApsMessage> all = [];
        a.MessageReceived += m => { lock (all) all.Add(m); };
        // Rubbish and a broken frame before it, and the frame in two pieces.
        var group = ZStackVectors.Received("groupMessage");
        _stick.Send([1, 2, 0xFE, 3, 0x44, 0x81, 9, 9, 9, 0, .. group[..7]]);
        _stick.Send(group[7..]);
        _stick.Send(ZStackVectors.Received("longMessage"));
        // One of 500 bytes stays in the stick until it is fetched.
        _stick.LongMessage = [.. Enumerable.Range(0, 500).Select(i => (byte)i)];
        var f = ZStackVectors.Received("longMessage")[4..^1];
        _stick.Tell(4, 0x82, [.. f[..^7], 0xF4, 0x01]);
        _stick.Send(ZStackVectors.Received("message"));
        await Until(() => { lock (all) return all.Count == 4; }, "four messages");
        Assert.Equal((0x0ABC, true, "01020304"), ((int)all[0].GroupId!, all[0].WasBroadcast, Convert.ToHexString(all[0].Data)));
        Assert.Equal((0x5678, 0x0100, 20, 1, 101, "1801020304"), (all[1].Source, all[1].ClusterId, all[1].SourceEndpoint, all[1].DestinationEndpoint, all[1].LinkQuality, Convert.ToHexString(all[1].Data)));
        Assert.Equal(_stick.LongMessage, all[2].Data);
        Assert.Equal([240, 240, 20, 0], _stick.Sent(4, 0x12).Select(d => (int)d[6]));
        Assert.Equal(0x1234, all[3].Source); // still in order
    }

    [Fact]
    public async Task Devices_join_and_leave()
    {
        var a = await RunningAsync();
        List<string> told = [];
        a.DeviceJoined += (d, n) => { lock (told) told.Add($"joined {d} {n:X4}"); };
        a.DeviceLeft += (d, n) => { lock (told) told.Add($"left {d} {n:X4}"); };
        a.ZdoReceived += z => { lock (told) told.Add($"zdo {z.ClusterId:X4} {z.Node:X4} {z.Address} {Convert.ToHexString(z.Data)}"); };
        foreach (var f in new[] { "joined", "announced", "announced", "leftToComeBack", "left", "concentrator" }) _stick.Send(ZStackVectors.Received(f));
        await Until(() => { lock (told) return told.Count == 5; }, "five events");
        const string announced = "zdo 0013 1234 0x00124b0012345678 341278563412004B120080";
        Assert.Equal(["joined 0x00124b0012345678 1234", announced, announced, "left 0x00124b0012345678 1234", "zdo 8000 1234 0x00124b0012345678 0078563412004B12003412"], told);
        // An end device that announced itself gets a route, once.
        await Until(() => _stick.Sent(5, 0x45).Count > 0, "a route");
        await Task.Delay(30);
        Assert.Single(_stick.Sent(5, 0x45));
    }

    // ── Device objects ──────────────────────────────────────────────────────

    public static TheoryData<string> ZdoNames => [.. ZStackVectors.ZdoNames];

    [Theory]
    [MemberData(nameof(ZdoNames))]
    public async Task Requests_to_device_objects_have_the_form_that_herdsman_gives_them(string name)
    {
        var a = await RunningAsync();
        var v = ZStackVectors.Zdo(name);
        (await a.SendZdoAsync(new ZdoMessage((ushort)(int)v["node"]!, (ushort)(int)v["cluster"]!, Convert.FromHexString((string)v["data"]!)), None)).ThrowIfFailure();
        Assert.Equal((string)v["frame"]!, Convert.ToHexStringLower(_stick.Requests[^1]));
    }

    [Fact]
    public async Task A_channel_change_with_a_number_does_not_put_it_in_a_wrong_place()
    {
        var a = await RunningAsync();
        (await a.SendZdoAsync(new ZdoMessage(0xFFFF, 0x0038, [0, 0, 0, 2, 0xFE, 7]), None)).ThrowIfFailure();
        Assert.Equal((string)ZStackVectors.Zdo("channelChange")["frame"]!, Convert.ToHexStringLower(_stick.Requests[^1]));
    }

    [Theory]
    [InlineData("nodeDescriptor", 0x8002, "0034120240 8E5F1150A000002CA00000")]
    [InlineData("simpleDescriptor", 0x8004, "0034121003040151000103000006000500011900")]
    [InlineData("activeEndpoints", 0x8005, "003412020103")]
    [InlineData("neighbors", 0x8031, "00030001779FD609004B120078563412004B1200341225020FFF")]
    [InlineData("bind", 0x8021, "00")]
    [InlineData("networkAddress", 0x8000, "0078563412004B12003412020001000200")] // the count and the index change places
    public async Task Answers_of_device_objects_are_as_on_the_air(string name, int cluster, string data)
    {
        var a = await RunningAsync();
        var z = await ReceiveAsync<ZdoMessage>(h => a.ZdoReceived += h, ZStackVectors.Received(name));
        Assert.Equal((cluster, 0x1234, data.Replace(" ", "")), (z.ClusterId, z.Node, Convert.ToHexString(z.Data)));
        if (name == "networkAddress") Assert.Equal(Device, z.Address);
    }

    [Theory]
    [InlineData(0xA2, 0x8022)]
    [InlineData(0xB2, 0x8032)]
    [InlineData(0xB3, 0x8033)]
    [InlineData(0xB4, 0x8034)]
    [InlineData(0xB6, 0x8036)]
    [InlineData(0xB8, 0x8038)]
    public async Task Every_other_answer_has_its_cluster(int command, int cluster)
    {
        var a = await RunningAsync();
        var z = await ReceiveAsync<ZdoMessage>(h => a.ZdoReceived += h, new MtFrame(MtType.Event, MtSystem.Zdo, (byte)command, [0x34, 0x12, 0x84]).ToBytes());
        Assert.Equal((cluster, 0x1234, "84"), (z.ClusterId, z.Node, Convert.ToHexString(z.Data)));
    }

    [Fact]
    public async Task The_first_question_to_a_device_is_tried_with_another_route()
    {
        var a = await RunningAsync();
        _stick.ZdoStatuses.Enqueue(0xCD);
        (await a.SendZdoAsync(new ZdoMessage(0x1234, 2, [0x34, 0x12]), None)).ThrowIfFailure();
        Assert.Contains(ZStackVectors.Command("route"), _stick.Requests);
        _stick.ZdoStatuses.Enqueue(0xCD);
        Assert.Equal(ZigbeeErrors.AdapterRefused, CodeOf(await a.SendZdoAsync(new ZdoMessage(0x1234, 5, [0x34, 0x12]), None)));
        Assert.Equal(DeviceProtocolsErrors.NotSupported, CodeOf(await a.SendZdoAsync(new ZdoMessage(0x1234, 0x0045, []), None)));
    }

    // ── Other things ────────────────────────────────────────────────────────

    [Fact]
    public async Task Devices_can_join_at_the_stick_with_the_light_on_where_there_is_one()
    {
        var a = await RunningAsync();
        (await a.PermitJoinAsync(180, None)).ThrowIfFailure();
        Assert.Equal([2, 0, 0, 180, 1], _stick.Sent(5, 0x36)[^1]);
        Assert.Empty(_stick.Sent(7, 0x0A)); // this firmware does it itself
        await _adapter.DisposeAsync();

        a = await RunningAsync(new FakeZStack("3.0.x aligned", 20201026));
        (await a.PermitJoinAsync(180, None)).ThrowIfFailure();
        Assert.Contains(ZStackVectors.Command("lightOn"), _stick.Requests);
        _stick.Silent.Add((7, 0x0A));
        (await a.PermitJoinAsync(0, None)).ThrowIfFailure();
        (await a.PermitJoinAsync(1, None)).ThrowIfFailure();
        Assert.Equal(2, _stick.Sent(7, 0x0A).Count); // not asked again
    }

    [Fact]
    public async Task Keys_for_joining_and_the_strength_are_set()
    {
        var a = await RunningAsync();
        (await a.AddJoinKeyAsync(Device, [.. Enumerable.Range(0, 16).Select(i => (byte)i)], None)).ThrowIfFailure();
        Assert.Equal(ZStackVectors.Command("installCode"), _stick.Requests[^1]);
        (await a.SetTransmitPowerAsync(-5, None)).ThrowIfFailure();
        Assert.Equal(ZStackVectors.Command("power"), _stick.Requests[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stick_that_is_gone_or_started_again_is_told_once_and_ends_what_waits(bool unplugged)
    {
        var a = await RunningAsync();
        List<string> lost = [];
        a.Lost += r => { lock (lost) lost.Add(r); };
        _stick.Confirmations.Enqueue(null);
        var sending = a.SendAsync(Message(), None);
        await Until(() => _stick.Sent(4, 1).Count == 1, "the message");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (unplugged) _stick.Unplug();
        else { _stick.Tell(1, 0x80, 2, 2, 1, 2, 7, 1); _stick.Tell(1, 0x80, 2, 2, 1, 2, 7, 1); }
        Assert.Equal(DeviceProtocolsErrors.NotConnected, CodeOf(await sending));
        Assert.True(clock.Elapsed < Late, $"it took {clock.Elapsed}");
        await Until(() => { lock (lost) return lost.Count == 1; }, "lost");
        if (!unplugged) _stick.Unplug();
        await Task.Delay(30);
        Assert.Single(lost);
        Assert.False(a.IsRunning);
        Assert.Equal(DeviceProtocolsErrors.NotConnected, CodeOf(await a.SendAsync(Message(), None)));
    }

    [Fact]
    public async Task Closing_is_not_losing()
    {
        var a = await RunningAsync();
        var lost = 0;
        a.Lost += _ => lost++;
        await a.DisposeAsync();
        await Task.Delay(30);
        Assert.Equal(0, lost);
        Assert.Equal(DeviceProtocolsErrors.NotConnected, CodeOf(await a.PermitJoinAsync(1, None)));
    }
}
