using System.Text.Json;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Library;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>The devices as plain data: <c>DescribeDevices</c> and the file <c>devices.json</c>.</summary>
public class DevicesDescriptionTests
{
    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"zwave-devices-{Guid.NewGuid():N}");
        private readonly MockGeckoBootloader _stick = new();

        public ZWaveNetwork Controller { get; }
        public string File => Path.Combine(_root, Network.DevicesFileName);

        public Rig(bool file, Func<IReadOnlyList<DeviceEntry>>? own = null)
        {
            Controller = NetworkFactory.Create(_root, catalog: [.. own?.Invoke() ?? [], .. CL.DeviceProtocols.Catalog.Catalog.All], options: o => (o.RefreshOnConnect, o.UseCache) = (false, false), devicesFile: file);
            Controller.TransportFactory = () => _stick;
            Controller.HostTimeouts = new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500) };
        }

        /// <summary>A node as after its interview.</summary>
        public ZWaveNode Add(ushort id, ushort manufacturer, ushort type, ushort product, params CommandClasses[] ccs)
        {
            var driver = Controller.Driver!;
            var node = driver.GetOrAddNode(id);
            foreach (var cc in ccs) node.SetCc(cc, new CcSupport(true, Version: 1));
            node.SetValue(ManufacturerSpecificCc.ManufacturerId, (int)manufacturer);
            node.SetValue(ManufacturerSpecificCc.ProductType, (int)type);
            node.SetValue(ManufacturerSpecificCc.ProductId, (int)product);
            driver.AttachDevice(node);
            node.InterviewStage = InterviewStage.Complete;
            return node;
        }

        public JsonElement Json() => JsonDocument.Parse(DeviceJson.ToText(Controller.DescribeDevices())).RootElement;

        public async ValueTask DisposeAsync()
        {
            await Controller.DisposeAsync();
            _stick.Destroy();
            try { Directory.Delete(_root, true); }
            catch (IOException) { }
        }
    }

    private static JsonElement Named(JsonElement list, string name) => list.EnumerateArray().Single(e => e.GetProperty("name").GetString() == name);

    [Fact]
    public async Task Describes_what_a_device_is_can_do_and_shows_but_not_its_values()
    {
        await using var rig = new Rig(file: false);
        Assert.Equal(DeviceProtocolsErrors.NotConnected, (await rig.Controller.SaveDevicesFileAsync()).Error!.Code);
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        var node = rig.Add(9, 0x0002, 0x0005, 0x0004, CommandClasses.ThermostatSetpoint, CommandClasses.WakeUp, CommandClasses.Battery);
        node.SetValue(ThermostatSetpointCc.Setpoint(1), 23.75);

        var text = DeviceJson.ToText(rig.Controller.DescribeDevices());
        Assert.DoesNotContain("23.75", text);
        Assert.Contains("°C", text);
        var root = JsonDocument.Parse(text).RootElement;
        Assert.Equal((1, "House"), (root.GetProperty("version").GetInt32(), root.GetProperty("network").GetString()));
        var d = root.GetProperty("devices").EnumerateArray().Single(e => e.GetProperty("address").GetString() == "9");
        Assert.Equal("danfoss/lc-13", d.GetProperty("id").GetString());
        Assert.Equal("Danfoss LC-13 Living Connect", d.GetProperty("name").GetString());
        Assert.Equal("climate", d.GetProperty("category").GetString());
        Assert.True(d.GetProperty("ready").GetBoolean());

        var wakeUp = Named(d.GetProperty("settings"), "WakeUpInterval");
        Assert.False(string.IsNullOrWhiteSpace(wakeUp.GetProperty("group").GetProperty("key").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(wakeUp.GetProperty("group").GetProperty("label").GetString()));
        Assert.Equal(300, wakeUp.GetProperty("recommended").GetInt32());
        Assert.False(wakeUp.TryGetProperty("value", out _));
        var argument = Named(Named(d.GetProperty("functions"), "setTemperature").GetProperty("arguments"), "temperature");
        Assert.Equal((4d, 28d, "number"), (argument.GetProperty("min").GetDouble(), argument.GetProperty("max").GetDouble(), argument.GetProperty("kind").GetString()));

        Assert.Equal(("https://www.danfoss.com", "written", "battery"), (d.GetProperty("homepage").GetString(), d.GetProperty("status").GetString(), d.GetProperty("power").GetString()));
        Assert.Contains("15.34.1", d.GetProperty("source").GetString());
        Assert.Equal("Set up", Named(d.GetProperty("guides"), "setup").GetProperty("label").GetString());
        Assert.Contains(d.GetProperty("guides").EnumerateArray(), g => g.GetProperty("name").GetString() == "setTemperature");

        // How it is right now is asked for separately.
        var now = JsonDocument.Parse(DeviceJson.Snapshot(node.Device!).ToJsonString()).RootElement;
        Assert.Equal(23.75, Named(now.GetProperty("states"), "targetTemperature").GetProperty("value").GetDouble());
    }

    [Fact]
    public async Task Tags_and_codes_are_never_in_it()
    {
        await using var rig = new Rig(file: false);
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        var node = rig.Add(7, 0x0097, 0x6131, 0x4501, CommandClasses.UserCode, CommandClasses.Battery);
        node.SetValue(UserCodeCc.UserIdStatusValue(2), (int)UserIdStatus.Enabled);
        node.SetValue(UserCodeCc.UserCode(2), Convert.FromHexString("112233445566778899AA"));
        var slots = Assert.IsType<CL.DeviceProtocols.Catalog.Wintop.MiniKeypadRfid>(node.Device).Slots;
        Assert.Equal("112233445566778899AA", slots.Slots[1].Text);

        var text = DeviceJson.ToText(rig.Controller.DescribeDevices());
        Assert.DoesNotContain("112233445566778899AA", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(Convert.FromHexString("112233445566778899AA")), text);
        Assert.DoesNotContain("occupied", text);
        Assert.Contains("\"learn\"", text);
    }

    private sealed class Broken : TestDevice
    {
        public override DeviceGuides Guides => _linked ? throw new InvalidOperationException("oops") : base.Guides;
        private bool _linked;
        protected override void OnLinked() => _linked = true;
    }

    [Fact]
    public async Task Unknown_devices_and_own_classes_are_described_and_a_faulty_class_hides_nothing()
    {
        await using var rig = new Rig(file: false, TestDevice.For(() => new Broken()));
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        rig.Add(20, 0x7777, 1, 1, CommandClasses.BinarySwitch).SetMetadata(ConfigurationCc.ParamValue(3), ValueMetadata.Number("Delay", 0, 10));
        rig.Controller.Driver!.Nodes[20].SetMetadata(BinarySwitchCc.CurrentValue(), BinarySwitchCc.CurrentValueMetadata);
        rig.Add(21, 0x1234, 1, 1);
        rig.Add(22, 0x0176, 3, 3, CommandClasses.BinarySwitch);

        var devices = rig.Json().GetProperty("devices").EnumerateArray().ToDictionary(e => int.Parse(e.GetProperty("address").GetString()!));
        Assert.False(devices[20].TryGetProperty("id", out _));
        Assert.Equal("Node 20", devices[20].GetProperty("name").GetString());
        Assert.Equal("Delay", Named(devices[20].GetProperty("settings"), "Parameter3").GetProperty("label").GetString());
        Assert.Equal("switch", devices[20].GetProperty("capabilities")[0].GetString());
        Assert.Equal("21", devices[21].GetProperty("name").GetString());
        Assert.Equal("telldus/tzwp-102", devices[22].GetProperty("id").GetString());
        Assert.Equal(10, devices[22].GetProperty("settings").GetArrayLength());
    }

    [Fact]
    public async Task The_file_is_written_at_start_and_when_a_device_is_ready_and_only_when_asked()
    {
        await using (var off = new Rig(file: false))
        {
            (await off.Controller.StartAsync()).ThrowIfFailure();
            off.Controller.Driver!.MarkReady(off.Add(5, 0x0176, 3, 3));
            await Task.Delay(800);
            Assert.False(File.Exists(off.File));
        }

        await using var rig = new Rig(file: true);
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        await DeviceHandlerTests.WaitUntilAsync(() => File.Exists(rig.File));
        Assert.Equal("House", JsonDocument.Parse(await File.ReadAllTextAsync(rig.File)).RootElement.GetProperty("network").GetString());

        rig.Controller.Driver!.MarkReady(rig.Add(5, 0x0176, 3, 3));
        rig.Controller.Driver!.MarkReady(rig.Add(6, 0x0060, 4, 8));
        await DeviceHandlerTests.WaitUntilAsync(() =>
        {
            var text = File.ReadAllText(rig.File);
            return text.Contains("telldus/tzwp-102") && text.Contains("everspring/an179");
        });
        Assert.False(File.Exists(rig.File + ".tmp"));
    }

    [Fact]
    public async Task A_file_that_cannot_be_written_does_not_stop_the_controller()
    {
        await using var rig = new Rig(file: true);
        Directory.CreateDirectory(rig.File); // a folder is in the way
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        Assert.True(rig.Controller.IsConnected);
        Assert.Equal(DeviceProtocolsErrors.NotSaved, (await rig.Controller.SaveDevicesFileAsync()).Error!.Code);
    }
}
