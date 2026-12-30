using CL.DeviceProtocols.Guides;
using System.Text.Json;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Home;
using CL.DeviceProtocols.Protocols.ZWave.Library;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Events;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>What a home automation application uses: devices with names in the objects of the home, states, buttons, functions by name, adding and removing.</summary>
public class HomeAutomationTests
{
    /// <summary>A whole controller on a simulated network. The folder outlives it, so that it can be started again.</summary>
    private sealed class House : IAsyncDisposable
    {
        private readonly string _root;
        private readonly bool _ownsRoot;
        public MockNetwork Network { get; }
        public ZWaveNetwork Controller { get; }
        public RecordedList<IEvent> Events { get; } = [];
        public string Root => _root;
        public FakeController Stick { get; } = new();
        public EventBus Bus { get; }

        public House(string? root = null, IReadOnlyList<DeviceEntry>? catalog = null, params byte[] nodes)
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
            bus.Subscribe<StateChangedEvent>(Events.Add);
            bus.Subscribe<ButtonEvent>(Events.Add);
            bus.Subscribe<FunctionFinishedEvent>(Events.Add);
            bus.Subscribe<DeviceRenamedEvent>(Events.Add);
            Bus = bus;
            Controller = NetworkFactory.Create(_root, events: bus, catalog: catalog, options: o => o.ReportTimeoutMs = 300, devicesFile: true);
            Controller.TransportFactory = () => Stick;
            Controller.HostTimeouts = new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500), SendDataCallback = TimeSpan.FromSeconds(1), SendDataAbort = TimeSpan.FromMilliseconds(800) };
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

    private static async Task PutAsync(ZWaveNetwork c, ushort id, string name, HomeObject item)
    {
        var device = c.GetDevice(id).ValueOrThrow();
        (await device.RenameAsync(name)).ThrowIfFailure();
        (await device.MoveAsync(item)).ThrowIfFailure();
    }

    [Fact]
    public async Task An_expected_device_is_still_expected_after_a_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"zwave-house-{Guid.NewGuid():N}");
        var dsk = string.Join('-', Enumerable.Repeat("12344", 8));
        try
        {
            await using (var first = new House(root))
            {
                (await first.Controller.StartAsync()).ThrowIfFailure();
                Assert.True(first.Controller.CanExpectDevices);
                Assert.True((await first.Controller.ExpectDeviceAsync("123")).IsFailure);
                var expected = (await first.Controller.ExpectDeviceAsync(dsk.Replace("-", " "))).ValueOrThrow();
                Assert.Equal((dsk, (string?)null), (expected.Id, expected.Address));
                Assert.Contains(first.Controller.Driver!.ProvisioningEntries, e => e.Dsk == dsk);
                Assert.Contains(first.Controller.Guides, g => g.Name == "expect");
            }
            await using var second = new House(root);
            (await second.Controller.StartAsync()).ThrowIfFailure();
            Assert.Equal(dsk, Assert.Single(second.Controller.ExpectedDevices).Id);
            Assert.Contains(second.Controller.Driver!.ProvisioningEntries, e => e.Dsk == dsk);

            (await second.Controller.ForgetExpectedDeviceAsync(dsk)).ThrowIfFailure();
            Assert.Empty(second.Controller.ExpectedDevices);
            Assert.Empty(second.Controller.Driver!.ProvisioningEntries);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task A_device_that_can_show_itself_has_identify()
    {
        var lamp = Lamp(5);
        await using var house = await House.StartAsync(lamp);
        var node = house.Controller.Driver!.Nodes[5];
        var device = house.Controller.GetDevice(5).ValueOrThrow();
        Assert.Null(device.As<IIdentify>());

        node.SetCc(CommandClasses.Indicator, new CcSupport(true, Version: 3));
        node.SetMetadata(IndicatorCc.Identify(), IndicatorCc.IdentifyMetadata);

        Assert.NotNull(device.As<IIdentify>());
        (await device.RunAsync("identify")).ThrowIfFailure();
        Assert.Contains(lamp.Received, c => c is IndicatorSet);
    }

    // ── Objects of the home ────────────────────────────────────────────────

    [Fact]
    public async Task A_floor_has_the_devices_of_its_rooms()
    {
        await using var house = await House.StartAsync(Lamp(5, on: true), Lamp(6), Lamp(7, on: true));
        var c = house.Controller;
        var home = (await c.Objects.AddAsync("House")).ValueOrThrow();
        var floor = (await c.Objects.AddAsync("First floor", home)).ValueOrThrow();
        var bath = (await c.Objects.AddAsync("Bathroom", floor)).ValueOrThrow();
        await PutAsync(c, 5, "Lamp", bath);
        await PutAsync(c, 6, "Lamp", floor);
        Assert.Equal("House/First floor/Bathroom/Lamp", c.Devices[0].Path);
        Assert.Equal([5, 6], c.DevicesIn(home).Select(d => (int)d.Id()));
        Assert.Equal([6], c.DevicesIn(floor, direct: true).Select(d => (int)d.Id()));
        Assert.Equal([7], c.DevicesIn(null).Select(d => (int)d.Id()));
        Assert.Equal(5, c.Find("bathroom/lamp").ValueOrThrow().Id());
        Assert.Equal(6, c.Find("First floor/Lamp").ValueOrThrow().Id());

        // Summaries: 1 of 2 on in the house, 2 of 3 in all.
        SummaryLine On(HomeObject? o) => c.Summary(o).Single(l => l.State == StateNames.On);
        Assert.Equal((1, 2), (On(home).Active, On(home).Count));
        Assert.Equal((2, 3), (On(null).Active, On(null).Count));
        bath = (await c.Objects.SaveAsync(bath with { InSummary = false })).ValueOrThrow();
        Assert.Equal((0, 1), (On(home).Active, On(home).Count));
        Assert.Equal((1, 1), (On(bath).Active, On(bath).Count)); // itself still has one

        // Removing a floor moves what is in it up, also the device.
        (await c.Objects.RemoveAsync(floor)).ThrowIfFailure();
        Assert.Equal(["House/Bathroom/Lamp", "House/Lamp", "Node 7"], c.Devices.Select(d => d.Path));
        (await c.Devices[1].MoveAsync(null)).ThrowIfFailure();
        Assert.Null(c.Devices[1].Object);
        Assert.Equal(DeviceProtocolsErrors.ObjectNotFound, (await c.Devices[1].MoveAsync(floor)).Error!.Code);
        var json = JsonDocument.Parse(c.DescribeDevices().ToJsonString()).RootElement;
        Assert.Equal(["House", "Bathroom"], json.GetProperty("objects").EnumerateArray().Select(o => o.GetProperty("name").GetString()));
        Assert.Equal("House/Bathroom/Lamp", json.GetProperty("devices")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task Numbers_are_summed_up_the_way_people_expect()
    {
        await using var house = await House.StartAsync(Lamp(5), Lamp(6));
        foreach (var (id, power, temperature, battery) in new[] { ((ushort)5, 40.0, 20.0, 90), ((ushort)6, 60.0, 23.0, 15) })
        {
            var node = house.Controller.Driver!.Nodes[id];
            foreach (var cc in new[] { CommandClasses.MultilevelSensor, CommandClasses.Meter, CommandClasses.Battery }) node.SetCc(cc, new CcSupport(true, Version: 1));
            node.SetMetadata(MultilevelSensorCc.SensorValue(1), new ValueMetadata { Label = "Air temperature", Unit = "°C" });
            node.SetValue(MultilevelSensorCc.SensorValue(1), temperature);
            node.SetMetadata(MeterCc.MeterValue(1, MeterRateType.Consumed, 2), new ValueMetadata { Label = "Power", Unit = "W" });
            node.SetValue(MeterCc.MeterValue(1, MeterRateType.Consumed, 2), power);
            node.SetValue(BatteryCc.Level(), battery);
        }
        var lines = house.Controller.Summary().ToDictionary(l => l.State);
        Assert.Equal((100d, 21.5, 15d), (lines["power"].Value, lines["temperature"].Value, lines["battery"].Value));
        Assert.Equal("Power: 100 W", lines["power"].ToString());
        Assert.Equal("On: 0 of 2", lines["on"].ToString());
    }

    [Fact]
    public async Task The_tree_is_kept_and_cannot_be_broken()
    {
        var folder = Directory.CreateTempSubdirectory("zwave-objects-").FullName;
        var file = Path.Combine(folder, HomeObjects.FileName);
        try
        {
            var o = new HomeObjects();
            o.Load(file).ThrowIfFailure();
            var changes = 0;
            o.Changed += () => changes++;
            var house = (await o.AddAsync(" Hus ")).ValueOrThrow();
            var cottage = (await o.AddAsync("Sommerhus")).ValueOrThrow();
            var kitchen = (await o.AddAsync("Køkken", house)).ValueOrThrow();
            var other = (await o.AddAsync("Køkken", cottage)).ValueOrThrow();
            Assert.Equal("Hus", house.Name);
            Assert.True((await o.AddAsync("køkken", house)).IsFailure); // there already
            Assert.True((await o.AddAsync("a/b")).IsFailure);
            Assert.True((await o.AddAsync("  ")).IsFailure);
            Assert.True((await o.SaveAsync(house with { ParentId = kitchen.Id })).IsFailure); // in itself
            Assert.True((await o.SaveAsync(house with { ParentId = 77 })).IsFailure);
            Assert.Equal(4, changes);
            Assert.True(o.Find("Køkken").IsFailure); // two
            Assert.Equal(other, o.Find("sommerhus/køkken").ValueOrThrow());

            (await o.SaveAsync(cottage with { Order = -1, Icon = "beach", Color = "#2a9d8f", OnDashboard = false })).ThrowIfFailure();
            Assert.Equal(["Sommerhus", "Sommerhus/Køkken", "Hus", "Hus/Køkken"], o.Select(o.PathOf));
            // Both kitchens at the top after this: one gets another name.
            (await o.RemoveAsync(house)).ThrowIfFailure();
            (await o.RemoveAsync(cottage)).ThrowIfFailure();
            Assert.Equal(["Køkken", "Køkken 2"], o.Select(x => x.Name).Order());

            var again = new HomeObjects();
            again.Load(file).ThrowIfFailure();
            Assert.Equal(o.ToList(), again.ToList());
            Assert.Equal(5, (await again.AddAsync("Have")).ValueOrThrow().Id); // numbers are not used again
            Assert.Contains("Køkken", await File.ReadAllTextAsync(file));

            foreach (var bad in new[] { "{ oops", """{"objects":[{"id":1,"name":"A","parent":2},{"id":2,"name":"B","parent":1}]}""",
                         """{"objects":[{"id":3,"name":"C","parent":1},{"id":1,"name":"A","parent":2},{"id":2,"name":"B","parent":1}]}""", """{"objects":[{"id":1}]}""", "[]" })
            {
                await File.WriteAllTextAsync(file, bad);
                var broken = new HomeObjects();
                Assert.Equal(DeviceProtocolsErrors.FileInvalid, broken.Load(file).Error!.Code);
                Assert.Empty(broken);
                Assert.True(broken.FileWasInvalid);
                Assert.Equal(bad, await File.ReadAllTextAsync(file + ".bad"));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    // ── Finding ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Devices_are_found_by_name_place_and_number()
    {
        await using var house = await House.StartAsync(Lamp(5), Lamp(6), Lamp(7));
        var c = house.Controller;
        Assert.Equal([5, 6, 7], c.Devices.Select(d => (int)d.Id()));
        Assert.All(c.Devices, d => Assert.Equal(("House", true, true, false), (d.Network.Name, d.IsReady, d.IsOnline, d.IsSleeping)));
        Assert.Equal("Node 5", c.Devices[0].Name);

        var hall = (await c.Objects.AddAsync("Hall")).ValueOrThrow();
        await PutAsync(c, 5, "Lamp", (await c.Objects.AddAsync("Kitchen")).ValueOrThrow());
        await PutAsync(c, 6, " Lamp ", hall);
        Assert.Equal(5, c.Find("kitchen/LAMP").ValueOrThrow().Id());
        Assert.Equal(DeviceProtocolsErrors.Ambiguous, c.Find("lamp").Error!.Code);
        Assert.Contains("Kitchen/Lamp", c.Find("lamp").Error!.Message); // two of them
        Assert.Equal(7, c.Find("7").ValueOrThrow().Id());
        Assert.Equal(DeviceProtocolsErrors.DeviceNotFound, c.Find("Oven").Error!.Code);
        Assert.Equal(6, Assert.Single(c.DevicesIn(hall)).Id());
        Assert.Equal(4, house.Events.OfType<DeviceRenamedEvent>().Count());

        Assert.Equal(DeviceProtocolsErrors.Invalid, (await c.Devices[0].RenameAsync(new string('x', 101))).Error!.Code);
        Assert.DoesNotContain(c.Devices, d => d.Id() == 1); // the stick is not a device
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
                await PutAsync(house.Controller, 5, "Læselampe", (await house.Controller.Objects.AddAsync("Stue")).ValueOrThrow());
                (await house.Controller.Devices[0].RenameEndpointAsync(2, "Top")).ThrowIfFailure();
            }
            var file = Assert.Single(Directory.GetFiles(root, "names-*.json"));
            Assert.Contains("Læselampe", await File.ReadAllTextAsync(file)); // readable, so that people can edit it
            await using (var house = new House(root, nodes: 5))
            {
                (await house.Controller.StartAsync()).ThrowIfFailure();
                var d = house.Controller.Find("læselampe").ValueOrThrow();
                Assert.Equal(("Stue/Læselampe", "Top", "Output 3"), (d.Path, d.NameOfEndpoint(2), d.NameOfEndpoint(3)));
            }
            await File.WriteAllTextAsync(file, "{ oops");
            await using (var house = new House(root, nodes: 5))
            {
                (await house.Controller.StartAsync()).ThrowIfFailure();
                Assert.Equal("Node 5", house.Controller.Devices[0].Name);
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
        await PutAsync(house.Controller, 5, "Lamp", (await house.Controller.Objects.AddAsync("Kitchen")).ValueOrThrow());
        Assert.Empty(house.Events.OfType<StateChangedEvent>()); // the interview is not news
        Assert.False(house.Controller.Devices[0].State("ON")!.Flag);

        mock.Send(new BinarySwitchReport(true));
        mock.Send(new BinarySwitchReport(true));
        await WaitUntilAsync(() => house.Events.OfType<StateChangedEvent>().Any());
        await Task.Delay(100);
        var e = Assert.Single(house.Events.OfType<StateChangedEvent>());
        Assert.Equal(("Lamp", "Kitchen", "on", true, false), (e.Device.Name, e.Device.Object?.Name, e.State.Name, e.State.Value, e.Previous));
        Assert.NotNull(e.State.UpdatedAt);
    }

    [Fact]
    public async Task States_have_the_same_names_whatever_reports_them()
    {
        var lamp = Lamp(5);
        await using var house = await House.StartAsync(lamp);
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

        var d = house.Controller.Devices[0];
        Assert.Equal((21.5, "°C"), (d.State("temperature")!.Number, d.State("temperature")!.Unit));
        Assert.Equal((1.5, 60d, 80d), (d.State("energy")!.Number, d.State("power")!.Number, d.State("battery")!.Number));
        Assert.Equal(9d, d.State("electricProductionKWh")!.Number);
        Assert.False(d.State("motion")!.Flag);
        Assert.Equal((true, "Window/door is open"), (d.State("door")!.Flag, d.State("door")!.Text));
        Assert.Equal(d.States.Count, d.States.Select(s => (s.Name, s.Endpoint)).Distinct().Count());

        var json = JsonDocument.Parse(DeviceJson.Snapshot(d).ToJsonString()).RootElement;
        Assert.Contains(json.GetProperty("states").EnumerateArray(), s => s.GetProperty("name").GetString() == "temperature" && s.GetProperty("value").GetDouble() == 21.5);
        var described = JsonDocument.Parse(house.Controller.DescribeDevices().ToJsonString()).RootElement.GetProperty("devices")[0];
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
        await WaitUntilAsync(() => house.Events.OfType<ButtonEvent>().Count() >= 4);
        Assert.Equal([(2, "Lower Paddle", ButtonAction.Pressed, 2), (1, "Upper Paddle", ButtonAction.Held, 0), (1, "Upper Paddle", ButtonAction.Released, 0), (7, "Button 7", ButtonAction.Pressed, 1)],
            house.Events.OfType<ButtonEvent>().Select(b => (b.Button.Number, b.Button.Label, b.Action, b.Presses)));
    }

    [Fact]
    public async Task A_rule_of_the_application_can_react_and_a_faulty_one_stops_nothing()
    {
        var wall = Lamp(5);
        var plug = Lamp(6);
        await using var house = await House.StartAsync(wall, plug);
        house.Controller.Devices[0].StateChanged += _ => throw new InvalidOperationException("oops");
        var c = house.Controller;
        var followed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        house.Bus.Subscribe<StateChangedEvent>(e => { if (e is { Device.Address: "5", State: { Name: StateNames.On, Flag: true } }) _ = Task.Run(async () => followed.TrySetResult((await c.Devices[1].RunAsync("turnOn")).IsSuccess)); });
        wall.Send(new BinarySwitchReport(true));
        Assert.True(await followed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        lock (plug.Delivery) lock (plug.Received) Assert.Contains(plug.Received, r => r is BinarySwitchSet { TargetValue: true });
    }

    // ── Functions ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Functions_run_by_name_on_one_device_or_a_whole_part_of_the_home()
    {
        var (a, b, other) = (Lamp(5, on: true), Lamp(6, on: true), Lamp(7, on: true));
        await using var house = await House.StartAsync(a, b, other);
        var c = house.Controller;
        var kitchen = (await c.Objects.AddAsync("Kitchen")).ValueOrThrow();
        await PutAsync(c, 5, "Lamp", kitchen);
        await PutAsync(c, 6, "Fan", kitchen);
        Assert.Equal("It is off.", (await c.Find("lamp").ValueOrThrow().RunAsync("turnoff")).ValueOrThrow().Message);
        Assert.Contains("Lamp cannot do \"fly\"", (await c.Devices[0].RunAsync("fly")).Error!.Message);

        var all = await c.RunForAllAsync(c.DevicesIn(kitchen), "turnOff");
        Assert.Equal([5, 6], all.Select(r => (int)r.Device.Id()));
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
        var r = (await house.Controller.Devices[0].RunAsync("turnOn")).ValueOrThrow();
        Assert.True(r.IsQueued && clock.ElapsedMilliseconds < 1000, r.Message);
        Assert.False((await house.Controller.Devices[0].RunAsync("turnOn", new() { ["nonsense"] = 1 })).IsFailure);
        Assert.Empty(house.Events.OfType<FunctionFinishedEvent>());
        sleeper.WakeUp();
        await WaitUntilAsync(() => house.Events.OfType<FunctionFinishedEvent>().Any());
        Assert.Equal(("turnOn", true, "It is on."), house.Events.OfType<FunctionFinishedEvent>().Select(e => (e.Function, e.Success, e.Message)).First());
    }

    // ── Adding and removing ────────────────────────────────────────────────

    [Fact]
    public async Task Adding_a_device_gives_it_ready_with_its_name()
    {
        await using var house = await House.StartAsync(Lamp(5));
        house.Network.Joining = Lamp(8, product: (0x0176, 0x0003, 0x0003)); // TZWP-102
        var stages = new RecordedList<AddDeviceStage>();
        var added = (await house.Controller.AddDeviceAsync(new AddDeviceRequest { Name = "Plug", Object = (await house.Controller.Objects.AddAsync("Office")).ValueOrThrow(), Progress = stages.Add })).ValueOrThrow();
        Assert.Equal((8, "Plug", "Office", true, false), ((int)added.Device.Id(), added.Device.Name, added.Device.Object?.Name, added.IsReady, added.SecurityFailed));
        Assert.IsType<CL.DeviceProtocols.Catalog.Telldus.TZWP102>(added.Device);
        Assert.Equal([AddDeviceStage.Waiting, AddDeviceStage.Reading], stages);
        (await house.Controller.Find("Plug").ValueOrThrow().RunAsync("turnOn")).ThrowIfFailure();

        var file = Assert.Single(Directory.GetFiles(house.Root, "names-*.json"));
        Assert.Contains("\"object\": 1", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task A_replaced_device_keeps_its_number_name_and_place()
    {
        var broken = Lamp(5);
        await using var house = await House.StartAsync(broken);
        await PutAsync(house.Controller, 5, "Lamp", (await house.Controller.Objects.AddAsync("Kitchen")).ValueOrThrow());
        var old = house.Controller.Devices[0];
        Assert.True((await house.Controller.ReplaceDeviceAsync(old)).IsFailure); // it still answers
        broken.Acks = false;
        house.Network.FailedNodes.Add(5);
        house.Network.Replacement = Lamp(5, product: (0x0176, 0x0003, 0x0003));
        var r = (await house.Controller.ReplaceDeviceAsync(old)).ValueOrThrow();
        Assert.Equal((5, "Lamp", "Kitchen", true), ((int)r.Device.Id(), r.Device.Name, r.Device.Object?.Name, r.IsReady));
        Assert.IsType<CL.DeviceProtocols.Catalog.Telldus.TZWP102>(r.Device);
    }

    [Fact]
    public async Task Removing_a_device_forgets_its_name()
    {
        var lamp = Lamp(5);
        await using var house = await House.StartAsync(lamp, Lamp(6));
        (await house.Controller.Devices[0].RenameAsync("Lamp")).ThrowIfFailure();
        (await house.Controller.Devices[1].RenameAsync("Fan")).ThrowIfFailure();
        house.Network.Leaving = lamp;
        Assert.Equal("Lamp", (await house.Controller.RemoveDeviceAsync(TimeSpan.FromSeconds(5))).ValueOrThrow());
        Assert.Equal([6], house.Controller.Devices.Select(d => (int)d.Id()));
        var file = Assert.Single(Directory.GetFiles(house.Root, "names-*.json"));
        await WaitUntilAsync(() => { try { return !File.ReadAllText(file).Contains("Lamp"); } catch (IOException) { return false; } });
        Assert.Contains("Fan", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Adding_can_be_stopped_and_not_started_twice()
    {
        await using var house = await House.StartAsync();
        using var stop = new CancellationTokenSource();
        var waiting = new TaskCompletionSource();
        var adding = house.Controller.AddDeviceAsync(new AddDeviceRequest { Progress = _ => waiting.TrySetResult() }, stop.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DeviceProtocolsErrors.Busy, (await house.Controller.AddDeviceAsync()).Error!.Code);
        await Task.Delay(200);
        await stop.CancelAsync();
        Assert.True((await adding.WaitAsync(TimeSpan.FromSeconds(10))).IsFailure);
    }

    [Fact]
    public async Task The_map_has_the_names_of_the_devices()
    {
        await using var house = await House.StartAsync(Lamp(5), Lamp(6));
        (await house.Controller.Devices[0].RenameAsync("Lamp")).ThrowIfFailure();
        Assert.True(house.Controller.HasMap);
        var map = house.Controller.GetMap().ValueOrThrow();
        Assert.Equal([("1", "Controller", true), ("5", "Lamp", false), ("6", "Node 6", false)], map.Nodes.Select(n => (n.Address, n.Name, n.IsController)));
        Assert.All(map.Findings.SelectMany(f => f.Addresses), a => Assert.Contains(map.Nodes, n => n.Address == a));
        var test = (await house.Controller.TestLinkAsync(house.Controller.Devices[0])).ValueOrThrow();
        Assert.Equal((5, 5), (test.Sent, test.Received));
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
                Assert.IsType<UnknownDevice>(old.Controller.Devices[0]);
            }
            Assert.Equal(0, asked);
            for (var start = 1; start <= 2; start++)
            {
                await using var house = new House(root, nodes: 5);
                house.Network.Add(Plug()).Context.GetSupportedVersion = (_, _, _) => 1;
                (await house.Controller.StartAsync()).ThrowIfFailure();
                var plug = Assert.IsType<CL.DeviceProtocols.Catalog.Telldus.TZWP102>(house.Controller.Devices[0]);
                await WaitUntilAsync(() => plug.Settings.OvercurrentProtection.Value is not null && !((ZWaveLink)plug.Link).HasUnreadSettings);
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
        var reading = Task.WhenAll(devices.Select(d => ((ZWaveLink)d.Link).ReadSettingsAsync(MessagePriority.Poll, default)));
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

    [Fact]
    public void Only_previews_are_nothing_newer_for_a_release() => Assert.Null(NewDevicesCheck.Newer("5.0.0", ["5.0.1-preview"]));

    /// <summary>Asks nuget.org; only when wanted, as tests must not need the internet.</summary>
    [Fact]
    public async Task The_check_for_a_newer_package_reaches_nuget()
    {
        if (Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_NUGET") != "1") return;
        Assert.True((await NewDevicesCheck.RunAsync(default)).IsSuccess);
    }

    // ── Reading devices again ──────────────────────────────────────────────

    private static MockNode Sleeper(ushort id, Func<bool>? silent = null) => new(id)
    {
        Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
        DeviceClass = new DeviceClass(0x04, 0x07, 0x01),
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Battery, CommandClasses.WakeUp],
        Handler = cc => silent?.Invoke() == true ? [] : cc switch
        {
            ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x7777, 1, 9)],
            BatteryGet => [new BatteryReport(80)],
            WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
            _ => [],
        },
    };

    private static async Task UntilAsync(Func<bool> so, string what, GuideRun? run = null)
    {
        for (var i = 0; i < 400 && !so(); i++) await Task.Delay(25);
        Assert.True(so(), run is null ? what : $"{what}, but it is at \"{run.Step.Text.Key}\" ({run.Step.Kind}: {run.Step.Text.Text} {run.Step.Problem?.Text})");
    }

    [Fact]
    public async Task Devices_are_read_again_with_progress_and_a_sleeping_one_works_on_until_it_wakes()
    {
        var sleeper = Sleeper(6);
        await using var house = await House.StartAsync(Lamp(5), sleeper);
        var c = house.Controller;
        Device At(ushort id) => c.GetDevice(id).ValueOrThrow();
        Assert.Equal((ReadingState.NotRead, false), (At(6).Reading.State, At(6).IsReady));
        Assert.Equal(PowerSource.Mains, At(5).Power);

        List<(string Address, DeviceReading Reading)> told = [];
        house.Bus.Subscribe<DeviceReadingEvent>(e => { lock (told) told.Add((e.Device.Address, e.Reading)); });
        Assert.True(c.ReadDevices().IsSuccess);
        await UntilAsync(() => At(5).Reading.State == ReadingState.Read && At(6).Reading.State == ReadingState.WaitingToWake, "5 is read, 6 waits");
        Assert.Equal(PowerSource.Battery, At(6).Power); // known from the controller, before it was awake
        sleeper.WakeUp();
        await UntilAsync(() => At(6).Reading.State == ReadingState.Read, "6 is read");

        List<DeviceReading> five;
        lock (told) five = [.. told.Where(t => t.Address == "5").Select(t => t.Reading)];
        Assert.Equal(ReadingState.Queued, five[0].State);
        Assert.Equal(new DeviceReading(ReadingState.Read, 1), five[^1]);
        Assert.Contains(five, r => r.Step == "Which product it is");
        Assert.Equal(five.Skip(1).Select(r => r.Progress).Order(), five.Skip(1).Select(r => r.Progress)); // it never goes back

        // Once it is known it stays in use while it waits.
        await UntilAsync(() => !At(6).Link.IsAwake, "6 sleeps again"); // while it is awake it is read at once
        Assert.True(c.ReadDevices([At(6)]).IsSuccess);
        await UntilAsync(() => At(6).Reading.State == ReadingState.WaitingToWake, "6 waits again");
        Assert.True(At(6).IsReady);
        sleeper.WakeUp();
        await UntilAsync(() => At(6).Reading.State == ReadingState.Read, "6 is read again");
    }

    [Fact]
    public async Task A_device_that_does_not_answer_is_not_forgotten()
    {
        await using var house = await House.StartAsync(Lamp(5, on: true));
        var c = house.Controller;
        var network = house.Stick.OnRequest!;
        house.Stick.OnRequest = (m, f) =>
        {
            if (m.Function != FunctionType.RequestNodeInfo) return network(m, f);
            f.SendResponse(m.Function, 1);
            f.SendRequest(FunctionType.ApplicationUpdateRequest, [0x81, 0x00]);
            return Task.CompletedTask;
        };
        var read = await c.ReadDeviceAsync(c.GetDevice(5).ValueOrThrow());
        Assert.True(read.IsFailure);
        var device = c.GetDevice(5).ValueOrThrow();
        Assert.Equal(ReadingState.Failed, device.Reading.State);
        Assert.NotNull(device.Reading.Problem);
        Assert.True(device.IsReady);
        Assert.True(device.State(StateNames.On)!.Flag);

        house.Stick.OnRequest = network;
        Assert.Equal("5", (await c.ReadDeviceAsync(device)).ValueOrThrow().Address);
        Assert.Equal(ReadingState.Read, c.GetDevice(5).ValueOrThrow().Reading.State);
    }

    [Fact]
    public async Task The_setup_reads_a_device_first_that_nobody_knows_yet()
    {
        var sleeper = Sleeper(6);
        await using var house = await House.StartAsync(sleeper);
        var c = house.Controller;
        var run = c.GetDevice(6).ValueOrThrow().Guides.Start("setup").ValueOrThrow();
        for (var i = 0; i < 100 && run.Step.Text.Key != "read.wake"; i++) await Task.Delay(25);
        Assert.True(run.Step.Text.Key == "read.wake", $"{run.Step.Text.Key} {run.Step.Kind} {run.Step.Problem?.Text} {c.GetDevice(6).ValueOrThrow().Reading} ready {c.GetDevice(6).ValueOrThrow().IsReady}");
        sleeper.WakeUp();
        await UntilAsync(() => run.Step.Text.Key == "setup.name", $"it asks for the name, but is at {run.Step.Text.Key}: {run.Step.Problem?.Text}");
        Assert.True(c.GetDevice(6).ValueOrThrow().IsReady);
        run.Cancel();
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));

        await UntilAsync(() => !c.GetDevice(6).ValueOrThrow().Link.IsAwake, "it sleeps again");
        var again = c.GetDevice(6).ValueOrThrow().Guides.Start("read").ValueOrThrow();
        await UntilAsync(() => again.Step.Text.Key == "read.start", "it tells what it does");
        Assert.True(again.Reply(GuideAction.Next, null, again.Step.Number).IsSuccess);
        await UntilAsync(() => again.Step.Text.Key == "read.wake" || again.IsFinished, "it asks to wake it again");
        sleeper.WakeUp();
        var end = await again.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal((GuideOutcome.Done, "read.done.unknown"), (end.Outcome, end.Text.Key));
    }

    // ── Keypads ─────────────────────────────────────────────────────────────

    // Made up, so that no class of a product helps: it sleeps, takes codes, and remembers whether the alarm is armed.
    private static MockNode AnyKeypad(ushort id, bool isLock = false, Func<bool>? armed = null) => new(id)
    {
        Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
        DeviceClass = new DeviceClass(0x04, 0x40, 0x00),
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.UserCode, CommandClasses.BinarySwitch, CommandClasses.Battery, CommandClasses.WakeUp, .. isLock ? [CommandClasses.Lock] : (CommandClasses[])[]],
        Handler = cc => cc switch
        {
            ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x7777, 4, 4)],
            UserCodeUsersNumberGet => [new UserCodeUsersNumberReport(3)],
            UserCodeGet g => [new UserCodeReport(g.UserId, UserIdStatus.Available, new byte[4])],
            BinarySwitchGet => [new BinarySwitchReport(armed?.Invoke() ?? false)],
            BatteryGet => [new BatteryReport(80)],
            WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
            _ => [],
        },
    };

    private static async Task<Device> ReadAsync(House house, MockNode sleeper)
    {
        Assert.True(house.Controller.ReadDevices([house.Controller.GetDevice(sleeper.Id).ValueOrThrow()]).IsSuccess);
        await UntilAsync(() => house.Controller.GetDevice(sleeper.Id).ValueOrThrow().Reading.State == ReadingState.WaitingToWake, "it waits");
        sleeper.WakeUp();
        await UntilAsync(() => house.Controller.GetDevice(sleeper.Id).ValueOrThrow().Reading.State == ReadingState.Read, "it is read");
        return house.Controller.GetDevice(sleeper.Id).ValueOrThrow();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)] // the second key is used while the answer about the first is on its way
    public async Task A_keypad_is_no_switch_but_keeps_a_status_and_its_keys_are_buttons(int answerMs)
    {
        var armed = true;
        var mock = AnyKeypad(6, armed: () => armed);
        await using var house = await House.StartAsync(mock, Lamp(5, on: true));
        var keypad = await ReadAsync(house, mock);
        Assert.IsType<UnknownDevice>(keypad);
        Assert.Null(keypad.As<ISwitch>());
        Assert.Null(keypad.State(StateNames.On));
        Assert.Null(keypad.Functions.Find("turnOn"));
        var status = keypad.State(StateNames.Status)!;
        Assert.Equal((true, "Status", "On", 2), (status.Flag, status.Label, status.Text, status.Options.Count));
        Assert.Equal(["On", "Off"], keypad.Functions.Find("setStatus")!.Arguments.Single().Options.Values);
        Assert.Equal(["Away", "Home"], keypad.As<IButtons>()!.Buttons.Select(b => b.Label));
        mock.AnswerDelay = TimeSpan.FromMilliseconds(answerMs);
        // It is not one of the things that are on.
        Assert.Equal((1, 1), house.Controller.Summary(null).Single(l => l.State == StateNames.On) is var on ? (on.Count, on.Active) : default);

        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 5, 0xFF, [2]));
        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 6, 0xFF, [0x63, 0x03, 1, 0x01]));
        await UntilAsync(() => house.Events.OfType<ButtonEvent>().Count() == 2, "both keys were told");
        Assert.Equal([("Away", 2), ("Home", 1)], house.Events.OfType<ButtonEvent>().Select(e => (e.Button.Label, e.Slot!.Value)));

        // It does not tell its new status by itself, so it is asked for it while it is awake.
        armed = false;
        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 6, 0xFF, [1]));
        mock.WakeUp();
        await UntilAsync(() => keypad.State(StateNames.Status)!.Flag == false, "the status is read again");
    }

    [Fact]
    public async Task The_keypad_of_a_lock_works_the_lock_and_is_no_button()
    {
        var mock = AnyKeypad(6, isLock: true);
        await using var house = await House.StartAsync(mock);
        var device = await ReadAsync(house, mock);
        Assert.Null(device.As<IButtons>());
        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 5, 0xFF, [2]));
        await Task.Delay(300);
        Assert.Empty(house.Events.OfType<ButtonEvent>());
    }

    [Fact]
    public async Task The_setup_of_a_keypad_never_asks_whether_it_switched()
    {
        var mock = AnyKeypad(6);
        await using var house = await House.StartAsync(mock);
        var keypad = await ReadAsync(house, mock);
        var run = keypad.Guides.Start("setup").ValueOrThrow();
        await UntilAsync(() => run.Step.Text.Key == "setup.name", "it asks for the name", run);
        Assert.True(run.Reply(GuideAction.Skip, null, run.Step.Number).IsSuccess);
        await UntilAsync(() => run.Step.Text.Key == "try.keypad", "it lets people try it", run);
        Assert.Contains("Away or Home", run.Step.Text.Text, StringComparison.Ordinal);
        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 6, 0xFF, [1]));
        await UntilAsync(() => run.Step.Text.Key == "try.keypad.seen", "it saw that", run);
        Assert.Contains("\"Home\", with the tag or code in slot 1", run.Step.Text.Text, StringComparison.Ordinal);
        Assert.True(run.Reply(GuideAction.Next, null, run.Step.Number).IsSuccess);
        var end = await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(GuideOutcome.Done, end.Outcome);
        Assert.Null(mock.Received.OfType<BinarySwitchSet>().FirstOrDefault());
    }
}
