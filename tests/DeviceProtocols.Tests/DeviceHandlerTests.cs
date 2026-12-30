using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Catalog.Danfoss;
using CL.DeviceProtocols.Catalog.Wintop;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>
/// Devices against the mock network: plain handlers, the slots of the Mini Keypad RFID, interview overrides, parameters
/// and wake-up queries.
/// </summary>
public class DeviceHandlerTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

    internal static readonly byte[] Tag = [0x04, 0xA1, 0xB2, 0xC3, 0xD4, 0x5E, 0x80, 0x00, 0x00, 0x00]; // ends in zeros on purpose
    internal static readonly byte[] StoredTag = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA];

    internal sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    internal static async Task<Rig> StartAsync(Func<IReadOnlyList<DeviceEntry>>? devices = null, IReadOnlyList<DeviceEntry>? catalog = null, Network? owner = null)
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromMilliseconds(300),
            NonceTimeout = TimeSpan.FromMilliseconds(300),
            SleepAfterIdle = TimeSpan.FromMilliseconds(200),
            Network = owner,
            Catalog = () => [.. devices?.Invoke() ?? [], .. catalog ?? CL.DeviceProtocols.Catalog.Catalog.All],
        });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
    }

    /// <summary>A sleeping keypad with ten slots; slot 2 holds <see cref="StoredTag"/>.</summary>
    internal static MockNode Keypad(ushort id, Dictionary<int, (UserIdStatus Status, byte[] Code)> memory)
    {
        memory[2] = (UserIdStatus.Enabled, StoredTag);
        return new MockNode(id)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            DeviceClass = new DeviceClass(0x04, 0x40, 0x03),
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.UserCode, CommandClasses.WakeUp, CommandClasses.Battery, CommandClasses.Version],
            Handler = cc => cc switch
            {
                VersionCommandClassGet v => [new VersionCommandClassReport(v.RequestedCc, 1)],
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0097, 0x6131, 0x4501)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
                BatteryGet => [new BatteryReport(90)],
                UserCodeUsersNumberGet => [new UserCodeUsersNumberReport(10)],
                UserCodeGet g => [memory.TryGetValue(g.UserId, out var m)
                    ? new UserCodeReport(g.UserId, m.Status, m.Code)
                    : new UserCodeReport(g.UserId, UserIdStatus.Available, new byte[10])],
                UserCodeSet s => Store(s),
                _ => [],
            },
        };

        IEnumerable<CommandClass> Store(UserCodeSet s)
        {
            memory[s.UserId] = (s.UserIdStatus, UserCodes.ToBytes(s.UserCode));
            return [];
        }
    }

    internal static async Task InterviewSleepingAsync(Rig rig, MockNode mock)
    {
        var interview = rig.Driver.InterviewNodeAsync(mock.Id);
        await WaitUntilAsync(() => interview.IsCompleted || rig.Driver.Nodes.TryGetValue(mock.Id, out var n) && n.InterviewStage == InterviewStage.ProtocolInfo);
        mock.WakeUp();
        (await interview.WaitAsync(TimeSpan.FromSeconds(10))).ThrowIfFailure();
        await WaitUntilAsync(() => !mock.Awake); // sent back to sleep
    }

    private static async Task<CredentialSlots> InterviewKeypadAsync(Rig rig, MockNode mock)
    {
        await InterviewSleepingAsync(rig, mock);
        return Assert.IsType<CredentialSlots>(Assert.IsType<MiniKeypadRfid>(rig.Driver.Nodes[mock.Id].Device).Slots);
    }

    private static byte[]? LastSetFrame(MockNode mock, int slot)
    {
        lock (mock.Frames) return mock.Frames.LastOrDefault(f => f.Length >= 4 && f[0] == 0x63 && f[1] == 0x01 && f[2] == slot);
    }

    [Fact]
    public void User_code_reports_keep_the_raw_bytes_and_raw_sets_send_them_unchanged()
    {
        var context = new CcContext();
        byte[] frame = [0x63, 0x03, 0x00, 0x01, .. Tag];
        var report = (UserCodeReport)CcRegistry.Parse(frame, 7, context);
        Assert.Equal(Tag, report.RawCode);
        Assert.Equal(Tag[..7], Assert.IsType<byte[]>(report.UserCode)); // the generic value drops trailing zeros

        var set = UserCodeSet.Raw(4, UserIdStatus.Available, new byte[10]);
        Assert.Equal([0x63, 0x01, 0x04, 0x00, .. new byte[10]], set.Serialize(context).ToArray());
    }

    [Fact]
    public async Task Keypad_gets_its_device_and_reads_its_slots_during_the_interview()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        var slots = await InterviewKeypadAsync(rig, mock);

        var node = rig.Driver.Nodes[7];
        Assert.Equal("Wintop Mini Keypad RFID", node.Device!.Info.FullName);
        // The first interview must not wipe the codes on the device (zwave-js sends a clear-all here).
        lock (mock.Received) Assert.DoesNotContain(mock.Received, c => c is UserCodeSet);
        Assert.Equal(StoredTag, memory[2].Item2);
        Assert.Equal(10, slots.Slots.Count);
        Assert.Equal("112233445566778899AA", slots.Slots[1].Text);
        Assert.All(slots.Slots.Where(s => s.Number != 2), s => Assert.False(s.IsUsed));
        // Parameter metadata from the device.
        Assert.Equal("Operating Mode", node.GetMetadata(ConfigurationCc.ParamValue(5))!.Label);
    }

    [Fact]
    public async Task Learning_stores_the_read_tag_in_the_slot_at_the_next_wake_up()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        var slots = await InterviewKeypadAsync(rig, mock);
        byte[]? announced = null;
        slots.CredentialRead += c => announced = c;

        var learn = slots.LearnAsync(3, TimeSpan.FromSeconds(5));
        mock.Send(new UserCodeReport(0, UserIdStatus.Enabled, Tag)); // Home + swipe
        await WaitUntilAsync(() => announced is not null);
        Assert.Equal(Tag, announced);
        Assert.Equal(Tag, slots.LastCredential);
        Assert.False(rig.Driver.Nodes[7].HasValue(UserCodeCc.UserCode(0))); // the learn slot is not stored as a user

        await Task.Delay(100);
        Assert.False(learn.IsCompleted); // waits for the keypad to wake up
        mock.WakeUp(); // Home, 1, Enter
        Assert.Equal(Tag, (await learn.WaitAsync(TimeSpan.FromSeconds(10))).ValueOrThrow());

        Assert.Equal([0x63, 0x01, 0x03, 0x01, .. Tag], LastSetFrame(mock, 3));
        Assert.Equal(Convert.ToHexString(Tag), slots.Slots[2].Text);
        Assert.Equal(Tag, memory[3].Item2);
    }

    [Fact]
    public async Task A_scan_is_reported_as_a_device_event_with_the_slot_that_holds_it()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        await InterviewKeypadAsync(rig, mock);
        var events = new System.Collections.Concurrent.ConcurrentQueue<DeviceEventArgs>();
        rig.Driver.DeviceEvent += events.Enqueue;

        mock.Send(new UserCodeReport(0, UserIdStatus.Enabled, StoredTag)); // a known tag
        mock.Send(new UserCodeReport(0, UserIdStatus.Enabled, Tag));       // an unknown one
        await WaitUntilAsync(() => events.Count >= 2);

        var reads = events.Where(e => e.Name == "credentialRead").ToArray();
        Assert.All(reads, e => Assert.Equal("slots", e.Source));
        Assert.All(reads, e => Assert.Equal((ushort)7, e.Node.Id));
        var json = reads.Select(e => System.Text.Json.JsonSerializer.Serialize(e.Data)).ToArray();
        Assert.Contains($"\"credential\":\"{Convert.ToHexString(StoredTag)}\"", json[0], StringComparison.Ordinal);
        Assert.Contains("\"slot\":2", json[0], StringComparison.Ordinal);
        Assert.Contains("\"slot\":null", json[1], StringComparison.Ordinal);
        Assert.Contains("\"learning\":false", json[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_known_tag_is_reported_as_used_from_the_access_control_event()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        await InterviewKeypadAsync(rig, mock);
        var events = new System.Collections.Concurrent.ConcurrentQueue<DeviceEventArgs>();
        rig.Driver.DeviceEvent += events.Enqueue;

        // What a real Mini Keypad RFID sends for a tag it knows (Home + swipe): 71 05 00 00 00 FF 06 06 01 02.
        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 6, 0xFF, [2]));
        // An embedded User Code Report as parameters, and a user outside the slots (ignored).
        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 5, 0xFF, [0x63, 0x03, 4, 0x01]));
        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 6, 0xFF, [40]));
        await WaitUntilAsync(() => events.Count >= 2);
        await Task.Delay(200);

        var used = events.Where(e => e.Name == "credentialUsed").Select(e => System.Text.Json.JsonSerializer.Serialize(e.Data)).ToArray();
        Assert.Equal(2, used.Length);
        Assert.Contains("\"slot\":2", used[0], StringComparison.Ordinal);
        Assert.Contains($"\"credential\":\"{Convert.ToHexString(StoredTag)}\"", used[0], StringComparison.Ordinal); // slot 2 was read in the interview
        Assert.Contains("\"event\":6", used[0], StringComparison.Ordinal);
        Assert.Contains("\"slot\":4", used[1], StringComparison.Ordinal);
        Assert.Contains("\"credential\":null", used[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Storing_a_known_credential_twice_is_refused_and_clearing_writes_ten_zero_bytes()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        var slots = await InterviewKeypadAsync(rig, mock);

        var duplicate = await slots.StoreAsync(5, StoredTag);
        Assert.Equal(DeviceProtocolsErrors.Invalid, duplicate.Error!.Code);
        Assert.Null(LastSetFrame(mock, 5));
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await slots.StoreAsync(11, Tag)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await slots.StoreAsync(4, new byte[10])).Error!.Code);

        var clear = slots.ClearAsync(2);
        mock.WakeUp();
        (await clear.WaitAsync(TimeSpan.FromSeconds(10))).ThrowIfFailure();
        Assert.Equal([0x63, 0x01, 0x02, 0x00, .. new byte[10]], LastSetFrame(mock, 2));
        Assert.False(slots.Slots[1].IsUsed);

        // Imported from Jeedom as 20 hex digits through the generic action; allowed now that slot 2 is free.
        await WaitUntilAsync(() => !mock.Awake);
        var import = slots.Device.Functions["store"].InvokeAsync(new() { ["slot"] = 6, ["code"] = "1122 3344 5566 7788 99AA" });
        mock.WakeUp();
        Assert.True((await import.WaitAsync(TimeSpan.FromSeconds(10))).IsSuccess);
        Assert.Equal(Convert.ToHexString(StoredTag), slots.Slots[5].Text);
    }

    [Fact]
    public async Task Store_with_verify_reads_the_slot_back_in_the_same_wake_up()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        var slots = await InterviewKeypadAsync(rig, mock);
        await WaitUntilAsync(() => !mock.Awake);

        var args = DeviceArguments.FromJson(System.Text.Json.JsonDocument.Parse($$"""{"slot": 4, "code": "{{Convert.ToHexString(Tag)}}", "verify": true}""").RootElement);
        var store = slots.Device.Functions["store"].InvokeAsync(args);
        mock.WakeUp(); // one wake-up for the write and the read-back
        var result = await store.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Contains("read back", result.Value!.Message, StringComparison.Ordinal);
        Assert.Equal(Tag, memory[4].Item2);

        // A single slot can be read on its own too.
        var read = slots.Device.Functions["read"].InvokeAsync(new() { ["slot"] = 4 });
        mock.WakeUp();
        Assert.True((await read.WaitAsync(TimeSpan.FromSeconds(10))).IsSuccess);
    }

    private sealed class Clears : ZWavePart
    {
        public override UserCodeAction? UserCodes => UserCodeAction.Clear;
    }

    [Fact]
    public async Task First_interview_leaves_user_codes_alone_unless_clearing_is_enabled()
    {
        // No device: the global settings apply. Default: neither queried nor cleared.
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        await using (var rig = await StartAsync(catalog: []))
        {
            var mock = rig.Network.Add(Keypad(7, memory));
            await InterviewSleepingAsync(rig, mock);
            lock (mock.Received) Assert.DoesNotContain(mock.Received, c => c is UserCodeSet);
            Assert.Equal(StoredTag, memory[2].Item2);
        }

        // A device can ask for the zwave-js behaviour.
        await using (var rig = await StartAsync(TestDevice.ForPart(() => new Clears(), 0x0097)))
        {
            var mock = rig.Network.Add(Keypad(8, memory));
            await InterviewSleepingAsync(rig, mock);
            lock (mock.Received) Assert.Contains(mock.Received, c => c is UserCodeSet { UserId: 0, UserIdStatus: UserIdStatus.Available });
        }
    }

    [Fact]
    public async Task Own_handlers_win_over_the_collection_and_get_the_hooks()
    {
        var entry = new DeviceEntry("test/switch", "test switch", () => new TestDevice(new RecordingHandler()), new ZWaveConnection([new(0x0060, 0x0015, 0x0001)]));
        await using var rig = await StartAsync(() => [entry]);
        var mock = rig.Network.Add(new MockNode(5)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch, CommandClasses.Battery],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0060, 0x0015, 0x0001)], // an AC301 in the collection
                BinarySwitchGet => [new BinarySwitchReport(true)],
                BatteryGet => [new BatteryReport(50)],
                _ => [],
            },
        });

        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
        var node = rig.Driver.Nodes[5];
        var handler = Assert.IsType<RecordingHandler>(node.Link!.Part);
        Assert.Same(node, handler.Node);
        Assert.Same(entry, node.Link.Entry);
        Assert.True(handler.Attached);
        Assert.True(handler.InterviewCompleted);
        Assert.DoesNotContain(mock.Received, c => c is BatteryGet); // skipped
        Assert.Contains(mock.Received, c => c is BinarySwitchGet);
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));

        // The handler swallows Binary Switch reports: the value stays, the handler sees the command.
        mock.Send(new BinarySwitchReport(false));
        await WaitUntilAsync(() => { lock (handler.Seen) return handler.Seen.OfType<BinarySwitchReport>().Any(r => r.CurrentValue == false); });
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public async Task Device_is_attached_when_the_node_comes_from_the_cache()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zwave-device-test-{Guid.NewGuid():N}.json");
        try
        {
            await using (var rig = await StartAsync())
            {
                var mock = rig.Network.Add(Keypad(7, []));
                await InterviewKeypadAsync(rig, mock);
                (await rig.Driver.SaveCacheAsync(path)).ThrowIfFailure();
            }
            await using (var rig = await StartAsync())
            {
                (await rig.Driver.LoadCacheAsync(path)).ThrowIfFailure();
                var slots = (rig.Driver.Nodes[7].Device as MiniKeypadRfid)?.Slots;
                Assert.NotNull(slots);
                Assert.Equal(Convert.ToHexString(StoredTag), slots.Slots[1].Text);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Params : TestDevice
    {
        public override DeviceSettings Settings { get; } = new TestSettings(
            new DeviceSetting("Timeout", new ZWaveParameter(1, 2) { IsUnsigned = true }) { Label = "Timeout", Unit = "s", Default = 60 },
            new DeviceSetting("Low", new ZWaveParameter(2, BitMask: 0x0F) { IsUnsigned = true }) { Label = "Low nibble" }, // else 0xA would be -6
            new DeviceSetting("High", new ZWaveParameter(2, BitMask: 0xF0) { IsUnsigned = true }) { Label = "High nibble" },
            new DeviceSetting("Old", new ZWaveParameter(3) { FirmwareMax = new Version(1, 0) }) { Label = "Old firmware only" });
    }

    [Fact]
    public async Task Parameters_of_a_version_1_device_are_read_after_the_interview_and_split_into_partials()
    {
        await using var rig = await StartAsync(TestDevice.For(() => new Params()));
        var mock = rig.Network.Add(new MockNode(9)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Configuration],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x1234, 1, 1)],
                ConfigurationGet { Parameter: 1 } => [new ConfigurationReport(1, -536, 2)], // 65000 as signed
                ConfigurationGet { Parameter: 2 } => [new ConfigurationReport(2, 0x5A, 1)],
                _ => [],
            },
        });
        mock.Context.GetSupportedVersion = (_, _, _) => 1;

        (await rig.Driver.InterviewNodeAsync(9)).ThrowIfFailure();
        var node = rig.Driver.Nodes[9];
        Assert.Equal(65000L, Convert.ToInt64(node.GetValue(ConfigurationCc.ParamValue(1))));
        Assert.Equal("Timeout", node.GetMetadata(ConfigurationCc.ParamValue(1))!.Label);
        Assert.Equal(0xAL, Convert.ToInt64(node.GetValue(ConfigurationCc.ParamValue(2, 0x0f))));
        Assert.Equal(0x5L, Convert.ToInt64(node.GetValue(ConfigurationCc.ParamValue(2, 0xf0))));
        // Parameter 3 is for other firmware: not read (firmware unknown here means only unranged parameters apply).
        lock (mock.Received) Assert.DoesNotContain(mock.Received, c => c is ConfigurationGet { Parameter: 3 });
        Assert.Null(node.GetMetadata(ConfigurationCc.ParamValue(3)));
    }

    private sealed class WithLifeline : ZWavePart
    {
        public WithLifeline() => Lifeline(1, maxNodes: 5);
    }

    [Fact]
    public async Task Lifeline_from_the_device_is_assigned_without_ZWave_Plus()
    {
        var members = new List<byte>();
        await using var rig = await StartAsync(TestDevice.ForPart(() => new WithLifeline()));
        var mock = rig.Network.Add(new MockNode(9)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Association],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x1234, 1, 1)],
                AssociationSupportedGroupingsGet => [new AssociationSupportedGroupingsReport(1)],
                AssociationGet => [new AssociationReport(1, 5, [.. members])],
                AssociationSet s => Add(s),
                _ => [],
            },
        });

        IEnumerable<CommandClass> Add(AssociationSet s)
        {
            members.AddRange(s.NodeIds);
            return [];
        }

        (await rig.Driver.InterviewNodeAsync(9)).ThrowIfFailure();
        lock (mock.Received) Assert.Contains(mock.Received, c => c is AssociationSet { GroupId: 1 });
        Assert.Contains((byte)MockNetwork.ControllerId, members);
        Assert.Equal(true, rig.Driver.Nodes[9].GetValue(AssociationCc.HasLifeline()));
    }

    [Fact]
    public async Task Lc13_uses_the_preset_setpoint_type_its_range_and_queries_on_wake_up()
    {
        var setpointGets = 0;
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(new MockNode(6)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            DeviceClass = new DeviceClass(0x04, 0x08, 0x06),
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.ThermostatSetpoint, CommandClasses.WakeUp, CommandClasses.Battery],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0002, 0x0005, 0x0004)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(300, 1)],
                BatteryGet => [new BatteryReport(80)],
                ThermostatSetpointGet { SetpointType: 1 } => Count(new ThermostatSetpointReport(1, 21, 0)),
                ThermostatSetpointGet => [new ThermostatSetpointReport(0, 0, 0)],
                _ => [],
            },
        });

        IEnumerable<CommandClass> Count(CommandClass report)
        {
            Interlocked.Increment(ref setpointGets);
            return [report];
        }

        mock.Context.GetSupportedVersion = (_, _, cc) => cc == CommandClasses.ThermostatSetpoint ? (byte)2 : CcRegistry.ImplementedVersion(cc);
        await InterviewSleepingAsync(rig, mock);
        var node = rig.Driver.Nodes[6];
        Assert.Equal(21, Assert.IsType<LC13>(node.Device).As<IThermostat>()!.TargetTemperature);
        // No probing of the 15 setpoint types: only type 1 was asked for.
        lock (mock.Received) Assert.All(mock.Received.OfType<ThermostatSetpointGet>(), g => Assert.Equal(1, g.SetpointType));
        Assert.Equal(21.0, Convert.ToDouble(node.GetValue(ThermostatSetpointCc.Setpoint(1))));
        var meta = node.GetMetadata(ThermostatSetpointCc.Setpoint(1))!;
        Assert.Equal(4, meta.Min);
        Assert.Equal(28, meta.Max);

        var before = setpointGets;
        int batteryGets;
        lock (mock.Received) batteryGets = mock.Received.Count(c => c is BatteryGet);
        mock.WakeUp();
        await WaitUntilAsync(() => Volatile.Read(ref setpointGets) > before);
        lock (mock.Received) Assert.True(mock.Received.Count(c => c is BatteryGet) > batteryGets);
    }

    private sealed class RecordingHandler : ZWavePart
    {
        public bool Attached { get; private set; }
        public bool InterviewCompleted { get; private set; }
        public RecordedList<CommandClass> Seen { get; } = [];

        protected override void OnNode() => Attached = true;
        public override bool SkipInterview(CommandClasses cc, byte endpoint) => cc == CommandClasses.Battery;

        public override Task OnInterviewCompleteAsync(CancellationToken cancellationToken)
        {
            InterviewCompleted = true;
            return Task.CompletedTask;
        }

        public override bool OnCommandReceived(CommandClass command)
        {
            lock (Seen) Seen.Add(command);
            return command is BinarySwitchReport && Node.IsReady;
        }
    }

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Condition not met in time.");
            await Task.Delay(10);
        }
    }
}
