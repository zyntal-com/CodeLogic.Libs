using CL.ZWave;
using CL.ZWave.Core;
using CL.ZWave.Library;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Events;
using CodeLogic.Framework.Libraries;

namespace ZWave.Tests;

/// <summary>Tier G: config, key store and the library lifecycle without hardware.</summary>
public sealed class LibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zwave-lib-{Guid.NewGuid():N}");

    public LibraryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private static ZWaveConfig With(params ZWaveControllerConfig[] controllers) => new() { Controllers = [.. controllers] };

    [Fact]
    public void Config_validates_the_controller_array()
    {
        Assert.True(new ZWaveConfig().Validate().IsValid);
        Assert.False(new ZWaveConfig().Controllers.Single().IsConfigured);
        Assert.True(With(new ZWaveControllerConfig { Name = "House", Port = "COM3" }, new ZWaveControllerConfig { Name = "Garage", TcpHost = "10.0.0.2" }).Validate().IsValid);
        Assert.True(new ZWaveConfig { Enabled = false, Controllers = [new() { Name = "" }] }.Validate().IsValid);

        Assert.False(With(new ZWaveControllerConfig { Name = "A", Port = "COM3", SendAttempts = 0 }).Validate().IsValid);
        Assert.False(With(new ZWaveControllerConfig { Name = "A", Port = "COM3" }, new ZWaveControllerConfig { Name = "a", Port = "COM4" }).Validate().IsValid);   // duplicate name
        Assert.False(With(new ZWaveControllerConfig { Name = "A", Port = "COM3" }, new ZWaveControllerConfig { Name = "B", Port = "com3" }).Validate().IsValid);   // same port
        Assert.False(With(new ZWaveControllerConfig { Name = "../x", Port = "COM3" }).Validate().IsValid);                                     // folder-unsafe
        Assert.False(new ZWaveConfig { DefaultController = "Nope", Controllers = [new() { Name = "A", Port = "COM3" }] }.Validate().IsValid);
        Assert.False(new ZWaveConfig { DeviceFolders = [" "] }.Validate().IsValid);
        // A disabled entry may share a port with an enabled one.
        Assert.True(With(new ZWaveControllerConfig { Name = "A", Port = "COM3" }, new ZWaveControllerConfig { Name = "B", Port = "COM3", Enabled = false }).Validate().IsValid);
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
        Assert.Equal(ZWaveErrors.KeysInvalid, ZWaveKeyStore.LoadOrCreate(path).Error!.Code);
    }

    [Fact]
    public async Task Device_folders_from_the_config_are_loaded_and_controllers_report_views_when_connected_only()
    {
        var json = $$"""
            { "enabled": true, "deviceFolders": [ {{System.Text.Json.JsonSerializer.Serialize(DeviceFileTests.CollectionFolder)}}, "no-such-folder" ],
              "controllers": [ { "name": "House", "port": "COM_DOES_NOT_EXIST_96", "reconnectSeconds": 1 } ] }
            """;
        File.WriteAllText(Path.Combine(_root, "config.zwave.json"), json);
        var context = Context();
        var library = new ZWaveLibrary();
        library.DeviceRepository.Add("""{ "id": "app/keypad", "manufacturer": "App", "name": "Own keypad", "match": [ { "manufacturerId": "0x0097", "productType": "0x6131", "productId": "0x4501" } ] }""");
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        await library.OnInitializeAsync(context);

        Assert.Equal(7, library.DeviceRepository.Devices.Count);
        Assert.Equal("app/keypad", library.DeviceRepository.Find(new CL.ZWave.Devices.DeviceId(0x0097, 0x6131, 0x4501))!.Device.Id); // added in code first: wins
        Assert.Single(library.DeviceRepository.Errors); // the missing folder
        var house = library.Controller("House").ValueOrThrow();
        Assert.Equal(ZWaveErrors.NotConnected, house.GetViews(2).Error!.Code);
        await library.OnStopAsync();
    }

    [Fact]
    public async Task Missing_controllers_do_not_fail_start_and_each_gets_its_own_keys()
    {
        File.WriteAllText(Path.Combine(_root, "config.zwave.json"), """
            { "enabled": true, "defaultController": "Garage", "controllers": [
                { "name": "House", "port": "COM_DOES_NOT_EXIST_98", "reconnectSeconds": 1 },
                { "name": "Garage", "port": "COM_DOES_NOT_EXIST_99", "reconnectSeconds": 1 },
                { "name": "Off", "port": "COM_DOES_NOT_EXIST_97", "enabled": false } ] }
            """);
        var context = Context();
        var library = new ZWaveLibrary();
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        await library.OnInitializeAsync(context);

        Assert.Equal(["House", "Garage"], library.Controllers.Keys);
        var house = ZWaveKeyStore.LoadOrCreate(Path.Combine(_root, "House", ZWaveKeyStore.FileName)).ValueOrThrow();
        var garage = ZWaveKeyStore.LoadOrCreate(Path.Combine(_root, "Garage", ZWaveKeyStore.FileName)).ValueOrThrow();
        Assert.NotEqual(house.NetworkKeys[SecurityClass.S2Unauthenticated], garage.NetworkKeys[SecurityClass.S2Unauthenticated]);
        Assert.False(Directory.Exists(Path.Combine(_root, "Off")));

        Assert.Equal("Garage", library.Controller().ValueOrThrow().Name);
        Assert.Equal("House", library.Controller("house").ValueOrThrow().Name);
        Assert.Equal(ZWaveErrors.ControllerNotFound, library.Controller("Off").Error!.Code);

        var log = new System.Collections.Concurrent.ConcurrentQueue<ZWaveLogEntry>();
        library.LogWritten += log.Enqueue; // before Start: the connection attempts are included
        await library.OnStartAsync(context);
        for (var i = 0; i < 100 && !(log.Any(e => e.Controller == "House") && log.Any(e => e.Controller == "Garage")); i++)
            await Task.Delay(50); // the reconnect loop logs each failed attempt (every second here) at Debug level
        Assert.Contains(log, e => e.Controller == "House" && e.Message.Contains("House", StringComparison.Ordinal));
        Assert.Contains(log, e => e.Controller == "Garage");
        Assert.All(library.Controllers.Values, c => Assert.False(c.IsConnected));
        var health = await library.HealthCheckAsync();
        Assert.True(health.IsUnhealthy);
        Assert.Contains("House: not connected", health.Message, StringComparison.Ordinal);
        Assert.Contains("Garage: not connected", health.Message, StringComparison.Ordinal);
        Assert.Equal(ZWaveErrors.NotConnected, (await library.SetValueAsync(2, CL.ZWave.Cc.Application.BinarySwitchCc.TargetValue(), true)).Error!.Code);

        await library.OnStopAsync();
    }

    [Fact]
    public async Task An_unconfigured_library_stays_idle_and_reports_degraded()
    {
        var context = Context();
        var library = new ZWaveLibrary();
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        await library.OnInitializeAsync(context);
        await library.OnStartAsync(context);
        var health = await library.HealthCheckAsync();
        Assert.Contains("No Z-Wave controller configured", health.Message, StringComparison.Ordinal);
        Assert.Empty(library.Controllers);
        Assert.Equal(ZWaveErrors.ControllerNotFound, library.Controller().Error!.Code);
        Assert.False(Directory.Exists(Path.Combine(_root, "Default")));
        await library.OnStopAsync();
    }

    [Fact]
    public async Task Disabled_library_does_nothing()
    {
        File.WriteAllText(Path.Combine(_root, "config.zwave.json"), """{ "enabled": false, "controllers": [ { "name": "A", "port": "COM_DOES_NOT_EXIST_99" } ] }""");
        var context = Context();
        var library = new ZWaveLibrary();
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        await library.OnInitializeAsync(context);
        await library.OnStartAsync(context);
        Assert.Contains("disabled", (await library.HealthCheckAsync()).Message, StringComparison.OrdinalIgnoreCase);
        await library.OnStopAsync();
        Assert.False(Directory.Exists(Path.Combine(_root, "A")));
    }

    private LibraryContext Context() => new()
    {
        LibraryId = "CL.ZWave",
        LibraryDirectory = _root,
        ConfigDirectory = _root,
        LocalizationDirectory = _root,
        LogsDirectory = _root,
        DataDirectory = _root,
        Logger = CodeLogic.Core.Logging.NullLogger.Instance,
        Configuration = new ConfigurationManager(_root),
        Localization = new CodeLogic.Core.Localization.LocalizationManager(_root),
        Events = new EventBus(),
    };
}
