using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Library;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Events;
using CodeLogic.Framework.Libraries;

namespace Domotics.Tests;

/// <summary>Configuration, keys and the lifecycle of the library, without hardware.</summary>
public sealed class LibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"domotics-lib-{Guid.NewGuid():N}");

    public LibraryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private static bool IsValid(params List<NetworkConfig> networks) => new DomoticsConfig { Networks = networks }.Validate().IsValid;

    [Fact]
    public void Configuration_is_checked()
    {
        Assert.True(new DomoticsConfig().Validate().IsValid);
        Assert.Null(new DomoticsConfig().Networks.Single().Connection);
        Assert.True(IsValid(new NetworkConfig { Name = "House", Port = "COM3" }, new() { Name = "Garage", TcpHost = "10.0.0.2" }));
        Assert.True(new DomoticsConfig { Enabled = false, Networks = [new() { Name = "" }] }.Validate().IsValid);

        Assert.False(IsValid(new NetworkConfig { Name = "A", Port = "COM3" }, new() { Name = "a", Port = "COM4" })); // the same name
        Assert.False(IsValid(new NetworkConfig { Name = "A", Port = "COM3" }, new() { Name = "B", Port = "com3" })); // the same port
        Assert.False(IsValid(new NetworkConfig { Name = "../x", Port = "COM3" })); // it is a folder name
        Assert.False(IsValid(new NetworkConfig { Name = "A", TcpHost = "x", TcpPort = 0 }));
        Assert.False(IsValid(new NetworkConfig { Name = "A", Port = "COM3", ReconnectSeconds = 0 }));
        // One that is off may share a port with another one.
        Assert.True(IsValid(new NetworkConfig { Name = "A", Port = "COM3" }, new() { Name = "B", Port = "COM3", Enabled = false }));
    }

    [Theory]
    [InlineData("""{ "networks": [ { "name": "A", "protocol": "smoke-signals", "port": "COM_X" } ] }""", "'smoke-signals' is not known")]
    [InlineData("""{ "networks": [ { "name": "A", "port": "COM_X", "zwave": { "sendAttempts": 0 } } ] }""", "networks[0].zwave.sendAttempts")]
    public async Task Each_protocol_checks_its_own_settings(string json, string message)
    {
        var (library, context) = await ConfigureAsync(json);
        Assert.Contains(message, (await Assert.ThrowsAsync<InvalidOperationException>(() => library.OnInitializeAsync(context))).Message);
    }

    [Fact]
    public void Key_store_generates_missing_keys_once_and_keeps_them()
    {
        var path = Path.Combine(_root, ZWaveKeyStore.FileName);
        var first = ZWaveKeyStore.LoadOrCreate(path).ValueOrThrow();
        Assert.Equal(4, first.NetworkKeys.Count);
        Assert.Equal(2, first.LongRangeKeys.Count);
        Assert.All(first.NetworkKeys.Values, k => Assert.Equal(16, k.Length));
        Assert.NotEqual(first.NetworkKeys[SecurityClass.S2Unauthenticated], first.NetworkKeys[SecurityClass.S2Authenticated]);

        var second = ZWaveKeyStore.LoadOrCreate(path).ValueOrThrow();
        Assert.Equal(first.NetworkKeys[SecurityClass.S0Legacy], second.NetworkKeys[SecurityClass.S0Legacy]);
        Assert.Equal(first.LongRangeKeys[SecurityClass.S2AccessControl], second.LongRangeKeys[SecurityClass.S2AccessControl]);
    }

    [Fact]
    public void Key_store_uses_imported_keys_and_rejects_bad_ones()
    {
        var path = Path.Combine(_root, ZWaveKeyStore.FileName);
        File.WriteAllText(path, """{ "S2Unauthenticated": "000102030405060708090A0B0C0D0E0F" }""");
        var store = ZWaveKeyStore.LoadOrCreate(path).ValueOrThrow();
        Assert.Equal(Convert.FromHexString("000102030405060708090A0B0C0D0E0F"), store.NetworkKeys[SecurityClass.S2Unauthenticated]);

        File.WriteAllText(path, """{ "S2Unauthenticated": "0001" }""");
        Assert.Equal(DomoticsErrors.FileInvalid, ZWaveKeyStore.LoadOrCreate(path).Error!.Code);
    }

    [Fact]
    public async Task Missing_sticks_do_not_fail_the_start_and_each_network_gets_its_own_keys()
    {
        var (library, context) = await ConfigureAsync("""
            { "enabled": true, "networks": [
                { "name": "House", "port": "COM_DOES_NOT_EXIST_98", "reconnectSeconds": 1 },
                { "name": "Garage", "port": "COM_DOES_NOT_EXIST_99", "reconnectSeconds": 1 },
                { "name": "Off", "port": "COM_DOES_NOT_EXIST_97", "enabled": false } ] }
            """);
        library.UseDevices().UseDevices(); // twice does no harm
        Assert.Equal(CL.Domotics.Devices.Catalog.All, library.Catalog);
        await library.OnInitializeAsync(context);

        Assert.Equal(["House", "Garage"], library.Networks.Keys);
        var house = ZWaveKeyStore.LoadOrCreate(Path.Combine(_root, "House", ZWaveKeyStore.FileName)).ValueOrThrow();
        var garage = ZWaveKeyStore.LoadOrCreate(Path.Combine(_root, "Garage", ZWaveKeyStore.FileName)).ValueOrThrow();
        Assert.NotEqual(house.NetworkKeys[SecurityClass.S2Unauthenticated], garage.NetworkKeys[SecurityClass.S2Unauthenticated]);
        Assert.False(Directory.Exists(Path.Combine(_root, "Off")));

        var network = Assert.IsType<ZWaveNetwork>(library.Network("house").ValueOrThrow());
        Assert.Equal(("House", ProtocolNames.ZWave), (network.Name, network.Protocol));
        Assert.Equal(DomoticsErrors.NetworkNotFound, library.Network("Off").Error!.Code);

        var log = new System.Collections.Concurrent.ConcurrentQueue<NetworkLogEntry>();
        foreach (var n in library.Networks.Values) n.LogWritten += log.Enqueue; // before the start: the attempts to connect are in it
        await library.OnStartAsync(context);
        for (var i = 0; i < 100 && !(log.Any(e => e.Network == "House") && log.Any(e => e.Network == "Garage")); i++) await Task.Delay(50);
        Assert.Contains(log, e => e.Network == "House" && e.Message.Contains("House", StringComparison.Ordinal));
        Assert.Contains(log, e => e.Network == "Garage");
        Assert.All(library.Networks.Values, n => Assert.False(n.IsConnected));
        var health = await library.HealthCheckAsync();
        Assert.True(health.IsUnhealthy);
        Assert.Contains("House: not connected", health.Message, StringComparison.Ordinal);
        Assert.Contains("Garage: not connected", health.Message, StringComparison.Ordinal);
        Assert.Empty(library.Devices);
        Assert.Equal(DomoticsErrors.DeviceNotFound, (await library.RunAsync("Lamp", "turnOn")).Error!.Code);
        Assert.Equal(DomoticsErrors.NotConnected, (await network.AddDeviceAsync()).Error!.Code);
        await library.OnStopAsync();
    }

    [Fact]
    public async Task Keys_names_and_rooms_of_the_earlier_library_are_copied_once()
    {
        var libraries = Path.Combine(_root, "Libraries");
        var (data, earlier) = (Path.Combine(libraries, "CL.Domotics", "data"), Path.Combine(libraries, "CL.ZWave", "data"));
        var keys = ZWaveKeyStore.LoadOrCreate(Path.Combine(earlier, "Home", ZWaveKeyStore.FileName)).ValueOrThrow();
        File.WriteAllText(Path.Combine(earlier, "Home", "names-c0ffee01.json"), """{ "5": { "name": "Lamp", "object": 1 } }""");
        File.WriteAllText(Path.Combine(earlier, "objects.json"), """{ "next": 2, "objects": [ { "id": 1, "name": "Kitchen" } ] }""");

        var (library, context) = await ConfigureAsync("""{ "networks": [ { "name": "home", "port": "COM_DOES_NOT_EXIST_95" } ] }""", data);
        await library.OnInitializeAsync(context);
        Assert.Equal("Kitchen", Assert.Single(library.Objects).Name);
        var now = Assert.IsType<ZWaveNetwork>(library.Network("home").ValueOrThrow()).Keys;
        Assert.Equal(keys.NetworkKeys[SecurityClass.S2Authenticated], now.NetworkKeys[SecurityClass.S2Authenticated]);
        Assert.True(File.Exists(Path.Combine(data, "home", "names-c0ffee01.json")));
        Assert.True(File.Exists(Path.Combine(earlier, "Home", ZWaveKeyStore.FileName))); // the originals stay

        // Not a second time: what changed since then counts.
        File.WriteAllText(Path.Combine(data, "home", "names-c0ffee01.json"), "{}");
        await library.OnInitializeAsync(context);
        Assert.Equal("{}", File.ReadAllText(Path.Combine(data, "home", "names-c0ffee01.json")));
    }

    [Fact]
    public async Task Without_a_port_the_library_stays_idle()
    {
        var (library, context) = await ConfigureAsync(null);
        await library.OnInitializeAsync(context);
        await library.OnStartAsync(context);
        Assert.Contains("No network has a port", (await library.HealthCheckAsync()).Message, StringComparison.Ordinal);
        Assert.Empty(library.Networks);
        Assert.False(Directory.Exists(Path.Combine(_root, "Home")));
        var saved = File.ReadAllText(Path.Combine(_root, "config.domotics.json")); // written with the defaults
        Assert.Contains("\"zwave\"", saved);
        Assert.DoesNotContain("enabledNetworks", saved);
        await library.OnStopAsync();
    }

    [Fact]
    public async Task When_it_is_off_it_does_nothing()
    {
        var (library, context) = await ConfigureAsync("""{ "enabled": false, "networks": [ { "name": "A", "port": "COM_DOES_NOT_EXIST_99" } ] }""");
        await library.OnInitializeAsync(context);
        await library.OnStartAsync(context);
        Assert.Contains("disabled", (await library.HealthCheckAsync()).Message, StringComparison.OrdinalIgnoreCase);
        await library.OnStopAsync();
        Assert.False(Directory.Exists(Path.Combine(_root, "A")));
    }

    private async Task<(DomoticsLibrary, LibraryContext)> ConfigureAsync(string? json, string? data = null)
    {
        if (json is not null) File.WriteAllText(Path.Combine(_root, "config.domotics.json"), json);
        var context = new LibraryContext
        {
            LibraryId = "CL.Domotics", LibraryDirectory = _root, ConfigDirectory = _root, LocalizationDirectory = _root, LogsDirectory = _root, DataDirectory = data ?? _root,
            Logger = CodeLogic.Core.Logging.NullLogger.Instance, Configuration = new ConfigurationManager(_root),
            Localization = new CodeLogic.Core.Localization.LocalizationManager(_root), Events = new EventBus(),
        };
        var library = new DomoticsLibrary();
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        return (library, context);
    }
}
