using System.Text.Json;
using CL.ZWave;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Cc.Management;
using CL.ZWave.Cc.Specialized;
using CL.ZWave.Core;
using CL.ZWave.Devices;
using CL.ZWave.Library;
using CL.ZWave.Nodes;
using CL.ZWave.Serial;
using CL.ZWave.Serial.Host;
using CodeLogic.Core.Events;
using ZWave.Tests.Mocks;
using static ZWave.Tests.DeviceHandlerTests;

namespace ZWave.Tests;

/// <summary>What a home automation application uses: devices with names and rooms, states, buttons, functions by name, adding and removing.</summary>
public class HomeAutomationTests
{
    /// <summary>A whole controller on a simulated network. The folder outlives it, so that it can be started again.</summary>
    private sealed class House : IAsyncDisposable
    {
        private readonly string _root;
        private readonly bool _ownsRoot;
        public MockNetwork Network { get; }
        public ZWaveController Controller { get; }
        public RecordedList<IEvent> Events { get; } = [];
        public string Root => _root;
        public FakeController Stick { get; } = new();

        public House(string? root = null, IReadOnlyList<DeviceDefinition>? catalog = null, params byte[] nodes)
        {
            _ownsRoot = root is null;
            _root = root ?? Path.Combine(Path.GetTempPath(), $"zwave-house-{Guid.NewGuid():N}");
            Network = new MockNetwork(Stick);
            var network = Stick.OnRequest!;
            Stick.OnRequest = (m, c) =>
            {
                static byte[] Bits(int length, params byte[] set)
                {
                    var b = new byte[length];
                    foreach (var s in set) b[(s - 1) / 8] |= (byte)(1 << ((s - 1) % 8));
                    return b;
                }
                byte[]? answer = m.Function switch
                {
                    FunctionType.GetSerialApiCapabilities => [1, 0, 0, 1, 0, 2, 0, 3, .. Bits(32, 0x02, 0x05, 0x13, 0x15, 0x16, 0x20, 0x41, 0x4A, 0x4B, 0x60, 0x61, 0x62, 0x63)],
                    FunctionType.GetControllerVersion => [.. "Z-Wave 4.05"u8, 0, 1],
                    FunctionType.GetControllerId => [0xC0, 0xFF, 0xEE, 0x01, 1],
                    FunctionType.GetControllerCapabilities => [0x08],
                    FunctionType.GetSerialApiInitData => [5, 0x08, 29, .. Bits(29, [1, .. nodes]), 5, 0],
                    _ => null,
                };
                if (answer is null) return network(m, c);
                c.SendResponse(m.Function, answer);
                return Task.CompletedTask;
            };
            var bus = new EventBus();
            bus.Subscribe<ZWaveStateChangedEvent>(Events.Add);
            bus.Subscribe<ZWaveButtonEvent>(Events.Add);
            bus.Subscribe<ZWaveAddDeviceEvent>(Events.Add);
            bus.Subscribe<ZWaveQueuedFunctionEvent>(Events.Add);
            bus.Subscribe<ZWaveDeviceRenamedEvent>(Events.Add);
            var config = new ZWaveControllerConfig
            {
                Name = "House", Port = "mock", InterviewOnStart = false, HealthMinutes = 0, RefreshStaleValues = false, AdvertiseNodeInformation = false,
                ReportTimeoutMs = 300, DevicesFile = true,
            };
            Controller = new ZWaveController(config, ZWaveKeyStore.LoadOrCreate(Path.Combine(_root, "keys.json")).ValueOrThrow(), _root, events: bus,
                catalog: () => (catalog ?? ZWaveDevices.All, GenericDevice.CatalogEntry))
            {
                TransportFactory = () => Stick,
                HostTimeouts = new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500), SendDataCallback = TimeSpan.FromSeconds(1), SendDataAbort = TimeSpan.FromMilliseconds(800) },
            };
        }

        public static async Task<House> StartAsync(params MockNode[] nodes)
        {
            var house = new House(nodes: [.. nodes.Select(n => (byte)n.Id)]);
            foreach (var n in nodes) house.Network.Add(n);
            (await house.Controller.StartAsync()).ThrowIfFailure();
            foreach (var n in nodes.Where(n => !n.IsSleeping)) (await house.Controller.Driver!.InterviewNodeAsync(n.Id)).ThrowIfFailure();
            return house;
        }

        public async ValueTask DisposeAsync()
        {
            await Controller.DisposeAsync();
            await Stick.DisposeAsync();
            if (!_ownsRoot) return;
            try { Directory.Delete(_root, true); }
            catch (IOException) { }
        }
    }

    private static MockNode Lamp(ushort id, bool on = false, (ushort, ushort, ushort)? product = null, CommandClasses[]? more = null, Func<CommandClass, IEnumerable<CommandClass>?>? handler = null) => new(id)
    {
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch, .. more ?? []],
        Handler = cc =>
        {
            if (handler?.Invoke(cc) is { } own) return own;
            if (cc is BinarySwitchSet s) on = s.TargetValue;
            return cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(product?.Item1 ?? 0x7777, product?.Item2 ?? 1, product?.Item3 ?? 1)],
                BinarySwitchGet => [new BinarySwitchReport(on)],
                _ => [],
            };
        },
    };

    // ── Finding ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Devices_are_found_by_name_room_and_number()
    {
        await using var house = await House.StartAsync(Lamp(5), Lamp(6), Lamp(7));
        var c = house.Controller;
        Assert.Equal([5, 6, 7], c.GetDevices().Select(d => (int)d.Id));
        Assert.All(c.GetDevices(), d => Assert.Equal(("House", true, true, false), (d.Controller, d.IsReady, d.IsOnline, d.IsSleeping)));
        Assert.Equal("Node 5", c.GetDevices()[0].Name);

        (await c.RenameDeviceAsync(5, "Lamp", "Kitchen")).ThrowIfFailure();
        (await c.RenameDeviceAsync(6, " Lamp ", "Hall")).ThrowIfFailure();
        Assert.Equal(5, c.FindDevice("kitchen/LAMP").ValueOrThrow().Id);
        Assert.Contains("Kitchen/Lamp", c.FindDevice("lamp").Error!.Message); // two of them
        Assert.Equal(7, c.FindDevice("7").ValueOrThrow().Id);
        Assert.Equal(ZWaveErrors.DeviceNotFound, c.FindDevice("Oven").Error!.Code);
        Assert.Equal(["Hall", "Kitchen"], c.Rooms);
        Assert.Equal(6, Assert.Single(c.GetDevicesIn("hall")).Id);
        Assert.Equal([5, 6, 7], c.GetAll<ISwitch>().Select(x => (int)x.Device.Id));
        Assert.Equal(2, house.Events.OfType<ZWaveDeviceRenamedEvent>().Count());

        Assert.Equal(ZWaveErrors.NamesInvalid, (await c.RenameDeviceAsync(5, new string('x', 101), null)).Error!.Code);
        Assert.Equal(ZWaveErrors.DeviceNotFound, (await c.RenameDeviceAsync(1, "The stick", null)).Error!.Code);
        Assert.Equal(ZWaveErrors.DeviceNotFound, (await c.RenameDeviceAsync(99, "Nobody", null)).Error!.Code);
    }

    [Fact]
    public async Task Names_survive_a_restart_and_a_broken_file()
    {
        var root = Path.Combine(Path.GetTempPath(), $"zwave-house-{Guid.NewGuid():N}");
        try
        {
            await using (var house = new House(root, nodes: 5))
            {
                house.Network.Add(Lamp(5));
                (await house.Controller.StartAsync()).ThrowIfFailure();
                (await house.Controller.RenameDeviceAsync(5, "Læselampe", "Stue")).ThrowIfFailure();
                (await house.Controller.RenameEndpointAsync(5, 2, "Top")).ThrowIfFailure();
            }
            var file = Assert.Single(Directory.GetFiles(root, "names-*.json"));
            Assert.Contains("Læselampe", await File.ReadAllTextAsync(file)); // readable, so that people can edit it
            await using (var house = new House(root, nodes: 5))
            {
                (await house.Controller.StartAsync()).ThrowIfFailure();
                var d = house.Controller.FindDevice("læselampe").ValueOrThrow();
                Assert.Equal(("Stue", "Top", "Output 3"), (d.Room, d.NameOfEndpoint(2), d.NameOfEndpoint(3)));
            }
            await File.WriteAllTextAsync(file, "{ oops");
            await using (var house = new House(root, nodes: 5))
            {
                (await house.Controller.StartAsync()).ThrowIfFailure();
                Assert.Equal("Node 5", house.Controller.GetDevices()[0].Name);
                Assert.Equal("{ oops", await File.ReadAllTextAsync(file + ".bad"));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // ── States and events ──────────────────────────────────────────────────

    [Fact]
    public async Task A_change_is_told_once_in_plain_words()
    {
        var mock = Lamp(5);
        await using var house = await House.StartAsync(mock);
        (await house.Controller.RenameDeviceAsync(5, "Lamp", "Kitchen")).ThrowIfFailure();
        Assert.Empty(house.Events.OfType<ZWaveStateChangedEvent>()); // the interview is not news
        Assert.False(house.Controller.GetDevices()[0].State("ON")!.Flag);

        mock.Send(new BinarySwitchReport(true));
        mock.Send(new BinarySwitchReport(true));
        await WaitUntilAsync(() => house.Events.OfType<ZWaveStateChangedEvent>().Any());
        await Task.Delay(100);
        var e = Assert.Single(house.Events.OfType<ZWaveStateChangedEvent>());
        Assert.Equal(("Lamp", "Kitchen", "on", true, false), (e.Device.Name, e.Device.Room, e.State.Name, e.State.Value, e.Previous));
        Assert.True(e.Is(StateNames.On, true));
        Assert.False(e.Is(StateNames.On, false));
        Assert.NotNull(e.State.UpdatedAt);
    }

    [Fact]
    public async Task States_have_the_same_names_whatever_reports_them()
    {
        await using var house = await House.StartAsync(Lamp(5));
        var node = house.Controller.Driver!.Nodes[5];
        foreach (var cc in new[] { CommandClasses.MultilevelSensor, CommandClasses.Meter, CommandClasses.BinarySensor, CommandClasses.Notification, CommandClasses.Battery })
            node.SetCc(cc, new CcSupport(true, Version: 1));
        void Set(ValueId id, object value, string label, string? unit = null, Dictionary<long, string>? states = null, int age = 0)
        {
            node.SetMetadata(id, new ValueMetadata { Label = label, Unit = unit, States = states });
            node.SetValue(id, value, ValueState.From(ValueSource.Report, DateTimeOffset.UtcNow.AddMinutes(-age)));
        }
        Set(MultilevelSensorCc.SensorValue(1), 21.5, "Air temperature", "°C");
        Set(MeterCc.MeterValue(1, MeterRateType.Consumed, 0), 1.5, "Electric Consumption [kWh]", "kWh");
        Set(MeterCc.MeterValue(1, MeterRateType.Produced, 0), 9.0, "Electric Production [kWh]", "kWh");
        Set(MeterCc.MeterValue(1, MeterRateType.Consumed, 2), 60.0, "Electric Consumption [W]", "W");
        Set(BatteryCc.Level(), 80, "Battery", "%");
        // Two command classes tell about motion: the newer one counts.
        Set(BinarySensorCc.State(12), true, "Motion", age: 10);
        Set(NotificationCc.NotificationVariable("Home Security", "Motion sensor status"), 0, "Motion sensor status", null, new() { [0] = "idle", [8] = "Motion detected" });
        Set(NotificationCc.NotificationVariable("Access Control", "Door state"), 0x16, "Door state", null, new() { [0x16] = "Window/door is open", [0x17] = "Window/door is closed" });

        var d = house.Controller.GetDevices()[0];
        Assert.Equal((21.5, "°C"), (d.State("temperature")!.Number, d.State("temperature")!.Unit));
        Assert.Equal((1.5, 60d, 80d), (d.State("energy")!.Number, d.State("power")!.Number, d.State("battery")!.Number));
        Assert.Equal(9d, d.State("electricProductionKWh")!.Number);
        Assert.False(d.State("motion")!.Flag);
        Assert.Equal((true, "Window/door is open"), (d.State("door")!.Flag, d.State("door")!.Text));
        Assert.Equal(d.States.Count, d.States.Select(s => (s.Name, s.Endpoint)).Distinct().Count());

        var json = JsonDocument.Parse(DeviceSnapshot.ToJson(house.Controller.GetDevices())).RootElement[0];
        Assert.Contains(json.GetProperty("states").EnumerateArray(), s => s.GetProperty("name").GetString() == "temperature" && s.GetProperty("value").GetDouble() == 21.5);
        var described = JsonDocument.Parse(house.Controller.DescribeDevices().ValueOrThrow().ToJson()).RootElement.GetProperty("devices")[0];
        Assert.All(described.GetProperty("states").EnumerateArray(), s => Assert.False(s.TryGetProperty("value", out _))); // no live values in the file
    }

    [Fact]
    public async Task Buttons_tell_their_number_and_presses()
    {
        var remote = Lamp(5, more: [CommandClasses.CentralScene], product: (0x027A, 0x7000, 0xA002)); // ZEN72: its buttons have names
        await using var house = await House.StartAsync(remote);
        remote.Send(new CentralSceneNotification(1, CentralSceneKey.KeyPressed2x, 2));
        remote.Send(new CentralSceneNotification(2, CentralSceneKey.KeyHeldDown, 1));
        remote.Send(new CentralSceneNotification(3, CentralSceneKey.KeyReleased, 1));
        remote.Send(new SceneActivationSet(7));
        await WaitUntilAsync(() => house.Events.OfType<ZWaveButtonEvent>().Count() >= 4);
        Assert.Equal([(2, "Lower Paddle", ButtonAction.Pressed, 2), (1, "Upper Paddle", ButtonAction.Held, 0), (1, "Upper Paddle", ButtonAction.Released, 0), (7, "Button 7", ButtonAction.Pressed, 1)],
            house.Events.OfType<ZWaveButtonEvent>().Select(b => (b.Button.Number, b.Button.Label, b.Action, b.Presses)));
    }

    [Fact]
    public async Task A_rule_of_the_application_can_react_and_a_faulty_one_stops_nothing()
    {
        var wall = Lamp(5);
        var plug = Lamp(6);
        await using var house = await House.StartAsync(wall, plug);
        house.Controller.StateChanged += _ => throw new InvalidOperationException("oops");
        var c = house.Controller;
        var followed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.StateChanged += e => { if (e.Device.Id == 5 && e.Is(StateNames.On, true)) _ = Task.Run(async () => followed.TrySetResult((await c.RunAsync("6", "turnOn")).IsSuccess)); };
        wall.Send(new BinarySwitchReport(true));
        Assert.True(await followed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        lock (plug.Delivery) lock (plug.Received) Assert.Contains(plug.Received, r => r is BinarySwitchSet { TargetValue: true });
    }

    // ── Functions ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Functions_run_by_name_on_one_device_or_a_whole_room()
    {
        var (a, b, other) = (Lamp(5, on: true), Lamp(6, on: true), Lamp(7, on: true));
        await using var house = await House.StartAsync(a, b, other);
        var c = house.Controller;
        (await c.RenameDeviceAsync(5, "Lamp", "Kitchen")).ThrowIfFailure();
        (await c.RenameDeviceAsync(6, "Fan", "Kitchen")).ThrowIfFailure();
        Assert.Equal("It is off.", (await c.RunAsync("lamp", "turnoff")).ValueOrThrow().Message);
        Assert.Contains("Lamp cannot do \"fly\"", (await c.RunAsync("Lamp", "fly")).Error!.Message);
        Assert.Equal(ZWaveErrors.DeviceNotFound, (await c.RunAsync("Oven", "turnOff")).Error!.Code);

        var all = await c.RunForAllAsync(c.GetDevicesIn("Kitchen"), "turnOff");
        Assert.Equal([5, 6], all.Select(r => (int)r.Device.Id));
        Assert.All(all, r => Assert.True(r.Result.IsSuccess));
        lock (other.Delivery) lock (other.Received) Assert.DoesNotContain(other.Received, r => r is BinarySwitchSet);
        Assert.Equal(3, (await c.RunForAllAsync(null, "turnOff")).Count);
        Assert.Empty(await c.RunForAllAsync(null, "setTemperature", new() { ["temperature"] = 20 }));
    }

    [Fact]
    public async Task Every_outlet_of_a_power_strip_is_meant()
    {
        var strip = Lamp(5);
        await using var house = await House.StartAsync(strip);
        var node = house.Controller.Driver!.Nodes[5];
        node.SetCc(CommandClasses.MultiChannel, new CcSupport(true, Version: 4));
        foreach (var ep in new byte[] { 1, 2 }) node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Version: 1), ep);
        Assert.Equal(2, (await house.Controller.RunForAllAsync(null, "turnOn")).Count);
        lock (strip.Delivery) lock (strip.Frames) Assert.Equal([1, 2], strip.Frames.Where(f => f[0] == 0x60 && f[4] == 0x25 && f[5] == 0x01).Select(f => (int)f[3]).Order());
        Assert.Single(await house.Controller.RunForAllAsync(null, "turnOn", new() { ["endpoint"] = 2 }));
    }

    [Fact]
    public async Task A_sleeping_device_does_not_keep_the_application_waiting()
    {
        var sleeper = Lamp(5, more: [CommandClasses.WakeUp], handler: cc => cc is WakeUpIntervalGet ? [new WakeUpIntervalReport(3600, 1)] : null);
        sleeper.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true };
        await using var house = await House.StartAsync(sleeper);
        var interview = house.Controller.Driver!.InterviewNodeAsync(5);
        await WaitUntilAsync(() => house.Controller.Driver.Nodes[5].InterviewStage == InterviewStage.ProtocolInfo);
        sleeper.WakeUp();
        (await interview.WaitAsync(TimeSpan.FromSeconds(10))).ThrowIfFailure();
        await WaitUntilAsync(() => !sleeper.Awake);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = (await house.Controller.RunAsync("5", "turnOn")).ValueOrThrow();
        Assert.True(r.IsQueued && clock.ElapsedMilliseconds < 1000, r.Message);
        Assert.False((await house.Controller.GetDevices()[0].RunAsync("turnOn", new() { ["nonsense"] = 1 })).IsFailure);
        Assert.Empty(house.Events.OfType<ZWaveQueuedFunctionEvent>());
        sleeper.WakeUp();
        await WaitUntilAsync(() => house.Events.OfType<ZWaveQueuedFunctionEvent>().Any());
        Assert.Equal(("turnOn", true, "It is on."), house.Events.OfType<ZWaveQueuedFunctionEvent>().Select(e => (e.Function, e.Success, e.Message)).First());
    }

    // ── Adding and removing ────────────────────────────────────────────────

    [Fact]
    public async Task Adding_a_device_gives_it_ready_with_its_name()
    {
        await using var house = await House.StartAsync(Lamp(5));
        house.Network.Joining = Lamp(8, product: (0x0176, 0x0003, 0x0003)); // TZWP-102
        var added = (await house.Controller.AddDeviceAsync(new AddDeviceOptions { Name = "Plug", Room = "Office" })).ValueOrThrow();
        Assert.Equal((8, "Plug", "Office", true, false), ((int)added.Device.Id, added.Device.Name, added.Device.Room, added.IsReady, added.LowSecurity));
        Assert.IsType<CL.ZWave.Devices.Telldus.TZWP102>(added.Device);
        Assert.Equal([AddDeviceStage.Waiting, AddDeviceStage.Reading, AddDeviceStage.Ready], house.Events.OfType<ZWaveAddDeviceEvent>().Select(e => e.Stage));
        (await house.Controller.RunAsync("Plug", "turnOn")).ThrowIfFailure();

        var file = Assert.Single(Directory.GetFiles(house.Root, "names-*.json"));
        Assert.Contains("Office", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task A_replaced_device_keeps_its_number_name_and_room()
    {
        var broken = Lamp(5);
        await using var house = await House.StartAsync(broken);
        (await house.Controller.RenameDeviceAsync(5, "Lamp", "Kitchen")).ThrowIfFailure();
        Assert.True((await house.Controller.ReplaceDeviceAsync(5)).IsFailure); // it still answers
        broken.Acks = false;
        house.Network.FailedNodes.Add(5);
        house.Network.Replacement = Lamp(5, product: (0x0176, 0x0003, 0x0003));
        var r = (await house.Controller.ReplaceDeviceAsync(5)).ValueOrThrow();
        Assert.Equal((5, "Lamp", "Kitchen", true), ((int)r.Device.Id, r.Device.Name, r.Device.Room, r.IsReady));
        Assert.IsType<CL.ZWave.Devices.Telldus.TZWP102>(r.Device);
    }

    [Fact]
    public async Task Removing_a_device_forgets_its_name()
    {
        var lamp = Lamp(5);
        await using var house = await House.StartAsync(lamp, Lamp(6));
        (await house.Controller.RenameDeviceAsync(5, "Lamp", null)).ThrowIfFailure();
        (await house.Controller.RenameDeviceAsync(6, "Fan", null)).ThrowIfFailure();
        house.Network.Leaving = lamp;
        Assert.Equal(5, (await house.Controller.RemoveDeviceAsync(TimeSpan.FromSeconds(5))).ValueOrThrow());
        Assert.Equal([6], house.Controller.GetDevices().Select(d => (int)d.Id));
        var file = Assert.Single(Directory.GetFiles(house.Root, "names-*.json"));
        await WaitUntilAsync(() => { try { return !File.ReadAllText(file).Contains("Lamp"); } catch (IOException) { return false; } });
        Assert.Contains("Fan", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Adding_can_be_stopped_and_not_started_twice()
    {
        await using var house = await House.StartAsync();
        var adding = house.Controller.AddDeviceAsync();
        await WaitUntilAsync(() => house.Events.OfType<ZWaveAddDeviceEvent>().Any());
        Assert.Equal(ZWaveErrors.NetworkBusy, (await house.Controller.AddDeviceAsync()).Error!.Code);
        await Task.Delay(200);
        house.Controller.CancelAddDevice();
        Assert.True((await adding.WaitAsync(TimeSpan.FromSeconds(10))).IsFailure);
        Assert.Equal(AddDeviceStage.Failed, house.Events.OfType<ZWaveAddDeviceEvent>().Last().Stage);
        house.Controller.CancelAddDevice(); // nothing to stop
    }

    // ── A newer package ────────────────────────────────────────────────────

    [Fact]
    public async Task A_device_that_becomes_known_gets_its_class_and_its_settings_once()
    {
        var root = Path.Combine(Path.GetTempPath(), $"zwave-house-{Guid.NewGuid():N}");
        try
        {
            var asked = 0;
            MockNode Plug() => Lamp(5, product: (0x0176, 0x0003, 0x0003), more: [CommandClasses.Configuration], handler: cc =>
            {
                if (cc is not ConfigurationGet g) return null;
                Interlocked.Increment(ref asked);
                return [new ConfigurationReport(g.Parameter, 1, 1)];
            });
            await using (var old = new House(root, catalog: [], nodes: 5))
            {
                var mock = old.Network.Add(Plug());
                mock.Context.GetSupportedVersion = (_, _, _) => 1;
                (await old.Controller.StartAsync()).ThrowIfFailure();
                (await old.Controller.Driver!.InterviewNodeAsync(5)).ThrowIfFailure();
                Assert.IsType<GenericDevice>(old.Controller.GetDevices()[0]);
            }
            Assert.Equal(0, asked);
            for (var start = 1; start <= 2; start++)
            {
                await using var house = new House(root, nodes: 5);
                house.Network.Add(Plug()).Context.GetSupportedVersion = (_, _, _) => 1;
                (await house.Controller.StartAsync()).ThrowIfFailure();
                var plug = Assert.IsType<CL.ZWave.Devices.Telldus.TZWP102>(house.Controller.GetDevices()[0]);
                await WaitUntilAsync(() => plug.Settings.OvercurrentProtection.Value is not null && !plug.HasUnreadSettings);
                await Task.Delay(300);
            }
            Assert.InRange(asked, 9, 10); // each parameter once, and not again at the second start
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Reading_new_settings_lets_commands_go_first()
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        var order = new RecordedList<string>();
        MockNode Plug(ushort id) => Lamp(id, product: (0x0176, 0x0003, 0x0003), handler: cc =>
        {
            if (cc is BinarySwitchSet) order.Add("command");
            if (cc is not ConfigurationGet g) return null;
            order.Add("setting");
            Thread.Sleep(20);
            return [new ConfigurationReport(g.Parameter, 1, 1)];
        });
        var devices = new List<Device>();
        foreach (ushort id in new ushort[] { 5, 6, 7, 8 })
        {
            var mock = rig.Network.Add(Plug(id));
            (await rig.Driver.InterviewNodeAsync(id)).ThrowIfFailure();
            mock.Context.GetSupportedVersion = (_, _, _) => 1;
            rig.Driver.Nodes[id].SetCc(CommandClasses.Configuration, new CcSupport(true, Version: 1)); // as if the class were new
            devices.Add(rig.Driver.GetDevice(id).ValueOrThrow());
        }
        var reading = Task.WhenAll(devices.Select(d => d.ReadSettingsAsync(MessagePriority.Poll, default)));
        await WaitUntilAsync(() => order.Count >= 4);
        var before = order.Count;
        (await devices[0].RunAsync("turnOn")).ThrowIfFailure();
        await WaitUntilAsync(() => order.Contains("command"));
        Assert.InRange(order.ToList().IndexOf("command") - before, 0, 2); // the one that is on its way, and not all four in line
        await reading;
    }

    [Theory]
    [InlineData("5.0.150", "5.0.151", "5.0.151")]
    [InlineData("5.0.150", "5.0.150", null)]
    [InlineData("5.0.150", "5.0.99", null)]
    [InlineData("5.0.150", "5.0.151-preview", null)] // previews are for those who use one
    [InlineData("5.0.150-preview", "5.0.151-preview", "5.0.151-preview")]
    [InlineData("5.0.150-preview+abc", "5.0.150", "5.0.150")] // the release of the preview
    public void A_newer_package_is_noticed(string current, string published, string? latest) =>
        Assert.Equal(latest, NewDevicesCheck.Newer(current, ["5.0.1", published])?.Latest);

    /// <summary>Asks nuget.org; only when wanted, as tests must not need the internet.</summary>
    [Fact]
    public async Task The_check_for_a_newer_package_reaches_nuget()
    {
        if (Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_NUGET") != "1") return;
        Assert.True((await NewDevicesCheck.RunAsync(default)).IsSuccess);
    }
}
