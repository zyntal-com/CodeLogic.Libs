using CL.Zwave;
using CL.Zwave.Cc;
using CL.Zwave.Cc.Application;
using CL.Zwave.Cc.Management;
using CL.Zwave.Cc.Specialized;
using CL.Zwave.Core;
using CL.Zwave.Devices;
using CL.Zwave.Devices.Wintop;
using CL.Zwave.Driver;
using CL.Zwave.Nodes;
using CL.Zwave.Serial.Host;
using Zwave.Tests.Mocks;

namespace Zwave.Tests;

/// <summary>Device handlers: matching, hooks, and the Wintop Mini Keypad RFID slot workflow, against the mock network.</summary>
public class DeviceHandlerTests
{
    private static readonly ZwaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

    private static readonly byte[] Tag = [0x04, 0xA1, 0xB2, 0xC3, 0xD4, 0x5E, 0x80, 0x00, 0x00, 0x00]; // ends in zeros on purpose
    private static readonly byte[] StoredTag = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA];

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZwaveDriver Driver { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    private static async Task<Rig> StartAsync(IReadOnlyList<DeviceDefinition>? devices = null)
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZwaveDriver(host, new ZwaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromMilliseconds(300),
            NonceTimeout = TimeSpan.FromMilliseconds(300),
            SleepAfterIdle = TimeSpan.FromMilliseconds(200),
            Devices = devices ?? [],
        });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
    }

    /// <summary>A sleeping keypad with ten slots; slot 2 holds <see cref="StoredTag"/>.</summary>
    private static MockNode Keypad(ushort id, Dictionary<int, (UserIdStatus Status, byte[] Code)> memory)
    {
        memory[2] = (UserIdStatus.Enabled, StoredTag);
        return new MockNode(id)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            DeviceClass = new DeviceClass(0x04, 0x40, 0x03),
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.UserCode, CommandClasses.WakeUp, CommandClasses.Battery],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0097, 0x6131, 0x4501)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
                BatteryGet => [new BatteryReport(90)],
                UserCodeUsersNumberGet => [new UserCodeUsersNumberReport(MiniKeypadRfid.SlotCount)],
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

    private static async Task<MiniKeypadRfid> InterviewKeypadAsync(Rig rig, MockNode mock)
    {
        var interview = rig.Driver.InterviewNodeAsync(mock.Id);
        await WaitUntilAsync(() => interview.IsCompleted || rig.Driver.Nodes.TryGetValue(mock.Id, out var n) && n.InterviewStage == InterviewStage.ProtocolInfo);
        mock.WakeUp();
        (await interview.WaitAsync(TimeSpan.FromSeconds(10))).ThrowIfFailure();
        await WaitUntilAsync(() => !mock.Awake); // sent back to sleep
        return Assert.IsType<MiniKeypadRfid>(rig.Driver.Nodes[mock.Id].Device);
    }

    private static byte[]? LastSetFrame(MockNode mock, int slot)
    {
        lock (mock.Frames) return mock.Frames.LastOrDefault(f => f.Length >= 4 && f[0] == 0x63 && f[1] == 0x01 && f[2] == slot);
    }

    [Fact]
    public void Definitions_match_by_manufacturer_and_product()
    {
        Assert.Same(MiniKeypadRfid.Device, DeviceDefinitions.Find(new DeviceId(0x0097, 0x6131, 0x4501)));
        Assert.Same(MiniKeypadRfid.Device, DeviceDefinitions.Find(new DeviceId(0x0097, 0x6131, 0x5501)));
        Assert.Null(DeviceDefinitions.Find(new DeviceId(0x0097, 0x6943, 0x4501)));
        Assert.True(new DeviceMatch(0x0097).Matches(new DeviceId(0x0097, 1, 2)));

        var custom = new DeviceDefinition("override", [new(0x0097, 0x6131)], () => new RecordingHandler());
        Assert.Same(custom, DeviceDefinitions.Find(new DeviceId(0x0097, 0x6131, 0x4501), [custom]));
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
    public async Task Keypad_gets_its_handler_and_reads_its_slots_during_the_interview()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        var keypad = await InterviewKeypadAsync(rig, mock);

        Assert.Same(keypad, rig.Driver.Nodes[7].GetDevice<MiniKeypadRfid>());
        Assert.Equal(MiniKeypadRfid.SlotCount, keypad.Slots.Count);
        Assert.Equal(StoredTag, keypad.Slots[1].Credential);
        Assert.All(keypad.Slots.Where(s => s.Slot != 2), s => Assert.False(s.IsOccupied));
    }

    [Fact]
    public async Task Learning_stores_the_read_tag_in_the_slot_at_the_next_wake_up()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        var keypad = await InterviewKeypadAsync(rig, mock);
        byte[]? announced = null;
        keypad.CredentialRead += c => announced = c;

        var learn = keypad.LearnAsync(3, TimeSpan.FromSeconds(5));
        mock.Send(new UserCodeReport(0, UserIdStatus.Enabled, Tag)); // Home + swipe
        await WaitUntilAsync(() => announced is not null);
        Assert.Equal(Tag, announced);
        Assert.Equal(Tag, keypad.LastCredential);
        Assert.False(rig.Driver.Nodes[7].HasValue(UserCodeCc.UserCode(0))); // slot 0 is not stored as a user

        await Task.Delay(100);
        Assert.False(learn.IsCompleted); // waits for the keypad to wake up
        mock.WakeUp(); // Home, 1, Enter
        Assert.Equal(Tag, (await learn.WaitAsync(TimeSpan.FromSeconds(10))).ValueOrThrow());

        Assert.Equal([0x63, 0x01, 0x03, 0x01, .. Tag], LastSetFrame(mock, 3));
        Assert.Equal(Tag, keypad.Slots[2].Credential);
        Assert.Equal(Tag, memory[3].Item2);
    }

    [Fact]
    public async Task Storing_a_known_credential_twice_is_refused_and_clearing_writes_ten_zero_bytes()
    {
        await using var rig = await StartAsync();
        var memory = new Dictionary<int, (UserIdStatus, byte[])>();
        var mock = rig.Network.Add(Keypad(7, memory));
        var keypad = await InterviewKeypadAsync(rig, mock);

        var duplicate = await keypad.StoreAsync(5, StoredTag);
        Assert.Equal(ZwaveErrors.PayloadInvalid, duplicate.Error!.Code);
        Assert.Null(LastSetFrame(mock, 5));
        Assert.Equal(ZwaveErrors.PayloadInvalid, (await keypad.StoreAsync(11, Tag)).Error!.Code);
        Assert.Equal(ZwaveErrors.PayloadInvalid, (await keypad.StoreAsync(4, new byte[10])).Error!.Code);

        var clear = keypad.ClearAsync(2);
        mock.WakeUp();
        (await clear.WaitAsync(TimeSpan.FromSeconds(10))).ThrowIfFailure();
        Assert.Equal([0x63, 0x01, 0x02, 0x00, .. new byte[10]], LastSetFrame(mock, 2));
        Assert.False(keypad.Slots[1].IsOccupied);

        // Imported from Jeedom as 20 hex digits; now allowed, since slot 2 is free.
        await WaitUntilAsync(() => !mock.Awake);
        var import = keypad.StoreAsync(6, Convert.FromHexString("112233445566778899AA"));
        mock.WakeUp();
        (await import.WaitAsync(TimeSpan.FromSeconds(10))).ThrowIfFailure();
        Assert.Equal(StoredTag, keypad.Slots[5].Credential);
    }

    [Fact]
    public async Task Application_handlers_override_built_in_ones_and_get_the_hooks()
    {
        var definition = new DeviceDefinition("test switch", [new(0x0060, 0x0015, 0x0001)], () => new RecordingHandler());
        await using var rig = await StartAsync([definition]);
        var mock = rig.Network.Add(new MockNode(5)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch, CommandClasses.Battery],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0060, 0x0015, 0x0001)],
                BinarySwitchGet => [new BinarySwitchReport(true)],
                BatteryGet => [new BatteryReport(50)],
                _ => [],
            },
        });

        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
        var node = rig.Driver.Nodes[5];
        var handler = node.GetDevice<RecordingHandler>()!;
        Assert.NotNull(handler);
        Assert.Same(node, handler.Node);
        Assert.Same(definition, handler.Definition);
        Assert.True(handler.Attached);
        Assert.True(handler.InterviewCompleted);
        Assert.DoesNotContain(mock.Received, c => c is BatteryGet); // skipped
        Assert.Contains(mock.Received, c => c is BinarySwitchGet);
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));

        // The handler swallows Binary Switch reports: the value stays, the handler sees the command.
        mock.Send(new BinarySwitchReport(false));
        await WaitUntilAsync(() => handler.Seen.OfType<BinarySwitchReport>().Any(r => r.CurrentValue == false));
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public async Task Handler_is_attached_when_the_node_comes_from_the_cache()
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
                var keypad = rig.Driver.Nodes[7].GetDevice<MiniKeypadRfid>();
                Assert.NotNull(keypad);
                Assert.Equal(StoredTag, keypad.Slots[1].Credential);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class RecordingHandler : DeviceHandler
    {
        public bool Attached { get; private set; }
        public bool InterviewCompleted { get; private set; }
        public List<CommandClass> Seen { get; } = [];

        protected override void OnAttached() => Attached = true;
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Condition not met in time.");
            await Task.Delay(10);
        }
    }
}
