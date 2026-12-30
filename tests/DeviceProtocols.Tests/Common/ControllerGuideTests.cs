using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Library;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Events;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests.Common;

/// <summary>The guide that adds a controller, from the empty home to a network that runs, with a made-up protocol; and what it is built of.</summary>
public sealed class ControllerGuideTests : IAsyncLifetime
{
    private static readonly SerialPortInfo Stick = new("COM7") { VendorId = 0x0658, ProductId = 0x0200 };
    private static readonly SerialPortInfo Other = new("COM1");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"deviceprotocols-controller-{Guid.NewGuid():N}");
    private readonly DeviceProtocolsLibrary _library = new();
    private readonly Pretend _protocol = new();
    private readonly List<IEvent> _events = [];
    private List<SerialPortInfo> _ports = [Other];
    private LibraryContext _context = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _context = Context();
        _context.Events.Subscribe<NetworkAddedEvent>(_events.Add);
        _context.Events.Subscribe<NetworkRemovedEvent>(_events.Add);
        _library.Protocols.Clear();
        _library.Protocols.Add(_protocol);
        _library.Sticks.Add(new(0x0658, 0x0200, "Generic Z-Wave USB stick", ProtocolNames.ZWave));
        _library.Sticks.Add(new(0x1CF1, 0x0030, "ConBee", ProtocolNames.Zigbee) { Words = ["conbee"] });
        _library.Ports = () => _ports;
        await _library.OnConfigureAsync(_context);
        await _context.Configuration.LoadAllAsync();
        await _library.OnInitializeAsync(_context);
        await _library.OnStartAsync(_context);
    }

    public async Task DisposeAsync()
    {
        await _library.OnStopAsync();
        await _library.DisposeAsync();
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private LibraryContext Context() => new()
    {
        LibraryId = "CL.DeviceProtocols", LibraryDirectory = _root, ConfigDirectory = _root, LocalizationDirectory = _root, LogsDirectory = _root, DataDirectory = Path.Combine(_root, "data"),
        Logger = CodeLogic.Core.Logging.NullLogger.Instance, Configuration = new ConfigurationManager(_root),
        Localization = new CodeLogic.Core.Localization.LocalizationManager(_root), Events = new EventBus(),
    };

    // ── The guide ───────────────────────────────────────────────────────────

    [Fact]
    public async Task A_stick_that_is_plugged_in_becomes_a_network_without_a_restart()
    {
        var run = _library.Guides.Start("addnetwork").ValueOrThrow();
        Assert.Same(run, _library.Guides.Start("addNetwork").ValueOrThrow()); // a second screen joins in
        await Until(run, "network.plug");
        _ports = [Other, Stick];
        await Until(run, "network.use");
        Assert.Contains("Generic Z-Wave USB stick on COM7", run.Step.Text.Text, StringComparison.Ordinal);
        Reply(run, GuideAction.Answer, new() { ["choice"] = 0 });
        await Until(run, "network.found");
        Assert.Contains(run.Step.Details, d => d.Text.Contains("2 devices", StringComparison.Ordinal));
        Reply(run, GuideAction.Next);
        await Until(run, "network.name");
        Reply(run, GuideAction.Answer, new() { ["name"] = "my house" }); // a space
        await Until(run, "network.name", s => s.Problem is not null);
        Reply(run, GuideAction.Answer, new() { ["name"] = "House" });
        var end = await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(GuideOutcome.Done, end.Outcome);

        var network = _library.Network("House").ValueOrThrow();
        Assert.Same(network, end.Data);
        Assert.True(network.IsConnected);
        Assert.Equal("COM7", _library.ConnectionOf("house"));
        Assert.Equal(["House"], _protocol.Prepared);
        Assert.Single(_events.OfType<NetworkAddedEvent>());
        Assert.DoesNotContain(_library.FindPorts(), p => p.Port == Stick); // it is in use

        // It is in the configuration for the next start, and the example without a port is gone.
        var again = Context();
        again.Configuration.Register<DeviceProtocolsConfig>("deviceprotocols");
        await again.Configuration.LoadAllAsync();
        Assert.Equal(("House", "COM7"), Assert.Single(again.Configuration.Get<DeviceProtocolsConfig>().Networks) is var n ? (n.Name, n.Port) : default);

        Assert.True((await _library.RemoveNetworkAsync("House")).IsSuccess);
        Assert.Empty(_library.Networks);
        Assert.Equal("House", Assert.Single(_events.OfType<NetworkRemovedEvent>()).Name);
        Assert.Contains(_library.FindPorts(), p => p.Port == Stick);
    }

    [Fact]
    public async Task Another_port_can_be_chosen_and_a_stick_of_another_protocol_is_told()
    {
        _ports = [Other, new("COM9") { VendorId = 0x1CF1, ProductId = 0x0030, Product = "ConBee II" }];
        var run = _library.Guides.Start("addNetwork").ValueOrThrow();
        await Until(run, "network.use");
        Reply(run, GuideAction.Answer, new() { ["choice"] = 0 });
        await Until(run, "network.unsupported");
        Assert.Contains("Zigbee", Assert.Single(run.Step.Details).Text, StringComparison.Ordinal);
        Reply(run, GuideAction.Next);
        await Until(run, "network.plug");
        Reply(run, GuideAction.Skip);
        await Until(run, "network.use");
        Reply(run, GuideAction.Answer, new() { ["choice"] = 1 }); // no, another one
        await Until(run, "network.which");
        Assert.Equal(["ConBee on COM9", "COM1", "A bridge in my network", "It is not here: look again"], run.Step.Fields.Single().Options.Values);
        _protocol.Answers = false;
        Reply(run, GuideAction.Answer, new() { ["choice"] = 1 });
        await Until(run, "network.read", s => s.Problem is not null); // nobody answers there: skip goes back to the choice
        Reply(run, GuideAction.Skip);
        _protocol.Answers = true;
        await Until(run, "network.use");
        Reply(run, GuideAction.Answer, new() { ["choice"] = 1 });
        await Until(run, "network.which");
        Reply(run, GuideAction.Answer, new() { ["choice"] = 2 });
        await Until(run, "network.bridge");
        Reply(run, GuideAction.Answer, new() { ["host"] = "10.0.0.5", ["port"] = 6638 });
        await Until(run, "network.found");
        run.Cancel();
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(_library.Networks);
    }

    [Fact]
    public async Task A_controller_that_does_not_start_is_not_kept()
    {
        _protocol.Starts = false;
        var added = await _library.AddNetworkAsync(new NetworkConfig { Name = "House", Port = "COM7" });
        Assert.Equal(DeviceProtocolsErrors.OpenFailed, added.Error!.Code);
        Assert.Empty(_library.Networks);
        Assert.Null(_library.ConnectionOf("House"));
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await _library.AddNetworkAsync(new NetworkConfig { Name = "a b", Port = "COM7" })).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await _library.AddNetworkAsync(new NetworkConfig { Name = "House" })).Error!.Code);
    }

    [Fact]
    public async Task Options_are_described_and_changed()
    {
        (await _library.AddNetworkAsync(new NetworkConfig { Name = "House", Port = "COM7" })).ValueOrThrow();
        var before = _library.Network("House").ValueOrThrow();
        var options = _library.Options("house").ValueOrThrow();
        Assert.DoesNotContain(options, o => o.Field.Name is "name" or "port" or "zWave");
        Assert.Equal((ArgumentKind.Number, 60), options.Single(o => o.Field.Name == "healthMinutes") is var h ? (h.Field.Kind, h.Value) : default);
        Assert.Equal(3, options.Single(o => o.Field.Name == "bootloaderMode").Field.Options.Count);

        Assert.Equal(DeviceProtocolsErrors.Invalid, (await _library.SetOptionsAsync("House", new() { ["sendAttempts"] = 9 })).Error!.Code);
        Assert.Equal("nothing", (await _library.SetOptionsAsync("House", new() { ["nothing"] = 1 })).Error!.Details);
        Assert.Same(before, _library.Network("House").ValueOrThrow()); // nothing happened

        Assert.True((await _library.SetOptionsAsync("House", new() { ["sendAttempts"] = 2, ["polling"] = true, ["bootloaderMode"] = 1 })).IsSuccess);
        Assert.NotSame(before, _library.Network("House").ValueOrThrow());
        var now = _library.Options("House").ValueOrThrow().ToDictionary(o => o.Field.Name, o => o.Value);
        Assert.Equal((2, true, 1L), (now["sendAttempts"], now["polling"], now["bootloaderMode"]));
    }

    [Theory]
    [InlineData("01150400" + "0001", "Z-Wave.Me", false)]
    [InlineData("FFF0FFF1" + "FFF2", ZWaveSupport.GenericName, true)] // nobody knows it: it still has a name
    public async Task A_stick_is_asked_what_it_is_and_nothing_is_changed(string ids, string name, bool unknown)
    {
        var replies = new Dictionary<FunctionType, string>
        {
            [FunctionType.GetSerialApiCapabilities] = "0527" + ids + "FE877F88CF3FC047FBDFFDE067008080008086000000E87300800F000060DA00", [FunctionType.GetControllerVersion] = "5A2D5761766520362E30390001",
            [FunctionType.GetProtocolVersion] = "000609000069", [FunctionType.GetControllerId] = "C0FFEE0101", [FunctionType.GetControllerCapabilities] = "1C",
            [FunctionType.GetSerialApiInitData] = "06081D791D0000000000000000000000000000000000000000000000000000000500", [FunctionType.GetSucNodeId] = "01",
        };
        var fake = new FakeController
        {
            OnRequest = (m, c) =>
            {
                c.SendResponse(m.Function, m.Function == FunctionType.SerialApiSetup ? m.Payload.Span[0] == 0x01 ? [0x01, 0x21] : [0x20, 0x00] : Convert.FromHexString(replies[m.Function]));
                return Task.CompletedTask;
            },
        };
        var data = Path.Combine(_root, "data");
        var found = (await new ZWaveSupport { Transport = _ => fake }.ReadControllerAsync(new NetworkConfig { Port = "COM7" }, CL.DeviceProtocols.Catalog.Catalog.All, data, default)).ValueOrThrow();
        Assert.StartsWith(name, found.Name, StringComparison.Ordinal);
        Assert.Equal((8, null, unknown), (found.Devices, found.KnownAs, found.Product is null));
        Assert.Contains("Region: Europe", found.Facts);
        Assert.False(fake.IsOpen); // the port is free again for the network
        Assert.All(fake.Requests.Where(r => r.Function == FunctionType.SerialApiSetup), r => Assert.Contains(r.Payload.Span[0], new byte[] { 0x01, 0x20 }));

        // Its network was here before: the cache and the keys are still there.
        Directory.CreateDirectory(Path.Combine(data, "Cabin"));
        File.WriteAllText(Path.Combine(data, "Cabin", "zwave-c0ffee01.json"), "{}");
        File.WriteAllText(Path.Combine(data, "Cabin", ZWaveKeyStore.FileName), "{}");
        await using var again = new FakeController { OnRequest = fake.OnRequest };
        Assert.Equal("Cabin", (await new ZWaveSupport { Transport = _ => again }.ReadControllerAsync(new NetworkConfig { Port = "COM7" }, [], data, default)).ValueOrThrow().KnownAs);
    }

    // ── Keys ────────────────────────────────────────────────────────────────

    private static string Key(int n) => string.Concat(Enumerable.Repeat($"{n:X1}A", 16));

    [Theory]
    [InlineData("Security Keys\n{1}\nS2 Unauthenticated\n{2}\nS2 Authenticated\n{3}\nS2 Access Control\n{4}\nS0 Legacy\nSecurity Keys (Long Range)\n{5}\nS2 Authenticated\n{6}\nS2 Access Control\nTest keys")] // PC Controller: the key is above its name
    [InlineData("S2 Unauthenticated\n{1}\nS2 Authenticated\n{2}\nS2 Access Control\n{3}\nS0 Legacy\n{4}\nLong Range\nS2 Authenticated\n{5}\nS2 Access Control\n{6}")]
    [InlineData("""{"S2_Unauthenticated":"{1}","S2_Authenticated":"{2}","S2_AccessControl":"{3}","S0_Legacy":"{4}","securityKeysLongRange":{"S2_Authenticated":"{5}","S2_AccessControl":"{6}"}}""")] // zwave-js-ui
    [InlineData("s0_legacy_key: {4}\ns2_access_control_key: {3}\ns2_authenticated_key: {2}\ns2_unauthenticated_key: {1}\nlr_s2_access_control_key: {6}\nlr_s2_authenticated_key: {5}")] // Home Assistant
    public void Keys_are_found_in_the_texts_of_other_programs(string text)
    {
        for (var i = 1; i <= 6; i++) text = text.Replace($"{{{i}}}", Key(i), StringComparison.Ordinal);
        var keys = ZWaveKeyText.Read(text).ValueOrThrow();
        Assert.Equal([Key(1), Key(2), Key(3), Key(4), Key(5), Key(6)],
            new[] { "S2Unauthenticated", "S2Authenticated", "S2AccessControl", "S0Legacy", "LongRangeS2Authenticated", "LongRangeS2AccessControl" }.Select(n => Convert.ToHexString(keys[n])));
    }

    [Fact]
    public void Keys_can_be_written_in_other_ways_and_mistakes_are_told_without_the_key()
    {
        var spaced = string.Join(", ", Enumerable.Repeat("0x5A", 16));
        Assert.Equal(new byte[] { 0x5A, 0x5A }, ZWaveKeyText.Read($"Network key (S0): {spaced}").ValueOrThrow()["S0Legacy"][..2]);
        Assert.Contains("no key", ZWaveKeyText.Read("hello").Error!.Message, StringComparison.Ordinal);
        Assert.Contains("no key", ZWaveKeyText.Read($"S0: {Key(1)}FF").Error!.Message, StringComparison.Ordinal); // too long
        var unnamed = ZWaveKeyText.Read($"{Key(1)}\n{Key(2)}").Error!;
        Assert.Contains("which is which", unnamed.Message, StringComparison.Ordinal);
        var twice = ZWaveKeyText.Read($"S0 {Key(1)}\nS0 {Key(2)}").Error!;
        Assert.Contains("two different keys", twice.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key(1), $"{unnamed.Message}{unnamed.Details}{twice.Message}{twice.Details}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keys_of_another_program_are_asked_for_and_taken_back_when_the_guide_stops()
    {
        var folder = Path.Combine(_root, "data", "Taken");
        var path = Path.Combine(folder, ZWaveKeyStore.FileName);
        var made = new NewNetwork(new NetworkConfig { Name = "Taken" }, new FoundController(ProtocolNames.ZWave, "Stick") { Devices = 3 }, folder);
        async Task<GuideRun> Paste(Func<GuideContext, Task> then)
        {
            var run = new GuideRuns().Start(new Guide("t", "T", async g => { await new ZWaveSupport().PrepareAsync(g, made); await then(g); })).ValueOrThrow();
            await Until(run, "zwave.keys");
            Reply(run, GuideAction.Answer, new() { ["choice"] = 0 });
            await Until(run, "zwave.keys.paste");
            Assert.True(run.Step.Fields.Single() is { IsLong: true, IsSecret: true });
            Reply(run, GuideAction.Answer, new() { ["keys"] = "nothing" });
            await Until(run, "zwave.keys.paste", s => s.Problem is not null);
            Reply(run, GuideAction.Answer, new() { ["keys"] = $"S0 {Key(4)}" });
            await Until(run, "zwave.keys.some");
            Assert.Contains("Not there: S2 Access Control", run.Step.Text.Text, StringComparison.Ordinal);
            Reply(run, GuideAction.Answer, new() { ["choice"] = 0 });
            return run;
        }
        var stopped = await Paste(g => g.ShowAsync(("wait", "Wait")));
        await Until(stopped, "wait");
        Assert.True(File.Exists(path));
        stopped.Cancel();
        await stopped.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(Directory.Exists(folder));

        await (await Paste(_ => Task.CompletedTask)).Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Convert.FromHexString(Key(4)), ZWaveKeyStore.LoadOrCreate(path).ValueOrThrow().NetworkKeys[SecurityClass.S0Legacy]);
        Assert.Equal(DeviceProtocolsErrors.Refused, ZWaveKeyStore.Import(path, new Dictionary<string, byte[]>()).Error!.Code); // never overwritten
    }

    // ── Ports and sticks ────────────────────────────────────────────────────

    [Fact]
    public void Sticks_with_the_same_chip_are_told_apart_by_what_they_say()
    {
        string? Name(ushort vendor, ushort product, string? text) =>
            CL.DeviceProtocols.Catalog.Sticks.All.FirstOrDefault(s => s.Matches(new("COM5") { VendorId = vendor, ProductId = product, Product = text }))?.Name;
        Assert.Equal("Generic Z-Wave USB stick", Name(0x0658, 0x0200, null));
        Assert.Equal("Home Assistant Connect ZWA-2", Name(0x303A, 0x4001, "Nabu Casa ZWA-2"));
        Assert.Equal("Home Assistant Connect ZBT-2", Name(0x303A, 0x4001, "ZBT-2"));
        Assert.Equal("SONOFF Zigbee stick Plus", Name(0x10C4, 0xEA60, "Sonoff Zigbee 3.0 USB Dongle Plus"));
        Assert.Null(Name(0x10C4, 0xEA60, "CP2102N USB to UART Bridge Controller")); // it could be anything
        Assert.Null(Name(0x1A86, 0x7523, null));
        Assert.All(CL.DeviceProtocols.Catalog.Sticks.All, s => Assert.NotEmpty(s.Protocols));
    }

    [Theory]
    [InlineData("VID_0658&PID_0200", 0x0658, 0x0200)]
    [InlineData("VID_0403+PID_6015+DE123A", 0x0403, 0x6015)]
    [InlineData("VID_10C4&PID_8A2A&MI_01", 0x10C4, 0x8A2A)]
    public void Usb_ids_of_windows_are_read(string id, int vendor, int product) => Assert.Equal(((ushort)vendor, (ushort)product), SerialPorts.ParseId(id));

    [Fact]
    public void Usb_ids_of_linux_are_read()
    {
        var usb = Path.Combine(_root, "sys", "ttyACM0");
        Directory.CreateDirectory(usb);
        Directory.CreateDirectory(Path.Combine(_root, "sys", "tty1"));
        // Without links, as they need rights on Windows: the IDs are in a folder above the port.
        File.WriteAllText(Path.Combine(_root, "sys", "idVendor"), "0658\n");
        File.WriteAllText(Path.Combine(_root, "sys", "idProduct"), "0200\n");
        var port = Assert.Single(SerialPorts.OnLinux(Path.Combine(_root, "sys"), Path.Combine(_root, "dev")));
        Assert.Equal((0x0658, 0x0200, true), (port.VendorId!.Value, port.ProductId!.Value, port.IsUsb));
        Assert.EndsWith("ttyACM0", port.Port, StringComparison.Ordinal);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static void Reply(GuideRun run, GuideAction action, DeviceArguments? values = null) => Assert.True(run.Reply(action, values, run.Step.Number).IsSuccess);

    private static async Task Until(GuideRun run, string key, Func<GuideStep, bool>? also = null)
    {
        for (var i = 0; i < 500 && !(run.Step.Text.Key == key && run.Step.Actions.Count > (run.Step.Kind == GuideStepKind.Work ? 9 : 0) && also?.Invoke(run.Step) != false); i++) await Task.Delay(20);
        Assert.True(run.Step.Text.Key == key && also?.Invoke(run.Step) != false, $"It is at \"{run.Step.Text.Key}\" ({run.Step.Kind}: {run.Step.Text.Text}, {run.Step.Problem?.Text}), not at \"{key}\".");
    }

    private sealed class Pretend : IProtocol
    {
        public bool Answers { get; set; } = true;
        public bool Starts { get; set; } = true;
        public List<string> Prepared { get; } = [];
        public string Name => ProtocolNames.ZWave;
        public string Label => "Z-Wave";
        public bool CanRead => true;
        public object? SectionOf(NetworkConfig config) => config.ZWave;
        public IEnumerable<ConfigFieldError> Check(NetworkConfig config, string path) => new ZWaveSupport().Check(config, path);
        public Result<Network> Create(NetworkConfig config, NetworkSetup setup, string logsDirectory) => new PretendNetwork(setup, Starts);
        public Task<Result<FoundController>> ReadControllerAsync(NetworkConfig config, IReadOnlyList<DeviceEntry> catalog, string dataDirectory, CancellationToken cancellationToken) =>
            Task.FromResult<Result<FoundController>>(Answers ? new FoundController(Name, "Stick") { Devices = 2 } : Error.Unavailable(DeviceProtocolsErrors.Unreachable, "Nobody answers."));
        public Task PrepareAsync(GuideContext guide, NewNetwork network) { Prepared.Add(network.Config.Name); return Task.CompletedTask; }
    }

    private sealed class PretendNetwork(NetworkSetup setup, bool starts) : MadeUpNetwork(setup)
    {
        public override Task<Result> StartAsync(CancellationToken cancellationToken = default) => starts ? base.StartAsync(cancellationToken) : Task.FromResult<Result>(Error.Unavailable(DeviceProtocolsErrors.OpenFailed, "No."));
    }
}
