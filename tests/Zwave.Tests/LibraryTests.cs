using CL.Zwave;
using CL.Zwave.Core;
using CL.Zwave.Library;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Events;
using CodeLogic.Framework.Libraries;

namespace Zwave.Tests;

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

    [Fact]
    public void Config_requires_a_port_or_tcp_host()
    {
        Assert.True(new ZwaveConfig().Validate().IsValid);
        Assert.False(new ZwaveConfig().IsConfigured);
        Assert.True(new ZwaveConfig { Port = "COM3" }.Validate().IsValid);
        Assert.True(new ZwaveConfig { TcpHost = "10.0.0.2" }.Validate().IsValid);
        Assert.True(new ZwaveConfig { Enabled = false }.Validate().IsValid);
        Assert.False(new ZwaveConfig { Port = "COM3", SendAttempts = 0 }.Validate().IsValid);
    }

    [Fact]
    public void Key_store_generates_missing_keys_once_and_keeps_them()
    {
        var path = Path.Combine(_root, ZwaveKeyStore.FileName);
        var first = ZwaveKeyStore.LoadOrCreate(path).ValueOrThrow();
        Assert.Equal(4, first.NetworkKeys.Count);
        Assert.Equal(2, first.LongRangeKeys.Count);
        Assert.All(first.NetworkKeys.Values, k => Assert.Equal(16, k.Length));
        Assert.NotEqual(first.NetworkKeys[SecurityClass.S2Unauthenticated], first.NetworkKeys[SecurityClass.S2Authenticated]);

        var second = ZwaveKeyStore.LoadOrCreate(path).ValueOrThrow();
        Assert.Equal(first.NetworkKeys[SecurityClass.S0Legacy], second.NetworkKeys[SecurityClass.S0Legacy]);
        Assert.Equal(first.LongRangeKeys[SecurityClass.S2AccessControl], second.LongRangeKeys[SecurityClass.S2AccessControl]);
    }

    [Fact]
    public void Key_store_uses_imported_keys_and_rejects_bad_ones()
    {
        var path = Path.Combine(_root, ZwaveKeyStore.FileName);
        File.WriteAllText(path, """{ "S2Unauthenticated": "000102030405060708090A0B0C0D0E0F" }""");
        var store = ZwaveKeyStore.LoadOrCreate(path).ValueOrThrow();
        Assert.Equal(Convert.FromHexString("000102030405060708090A0B0C0D0E0F"), store.NetworkKeys[SecurityClass.S2Unauthenticated]);

        File.WriteAllText(path, """{ "S2Unauthenticated": "0001" }""");
        Assert.Equal(ZwaveErrors.KeysInvalid, ZwaveKeyStore.LoadOrCreate(path).Error!.Code);
    }

    [Fact]
    public async Task Missing_controller_does_not_fail_start_and_reports_unhealthy()
    {
        File.WriteAllText(Path.Combine(_root, "config.zwave.json"), """{ "enabled": true, "port": "COM_DOES_NOT_EXIST_99", "reconnectSeconds": 1 }""");
        var context = Context();
        var library = new ZwaveLibrary();
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        await library.OnInitializeAsync(context);
        Assert.True(File.Exists(Path.Combine(_root, ZwaveKeyStore.FileName)));

        await library.OnStartAsync(context);
        Assert.False(library.IsConnected);
        var health = await library.HealthCheckAsync();
        Assert.Contains("not connected", health.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ZwaveErrors.NotConnected, (await library.SetValueAsync(2, new CL.Zwave.Cc.ValueId(CommandClasses.BinarySwitch, 0, "targetValue"), true)).Error!.Code);

        await library.OnStopAsync();
    }

    [Fact]
    public async Task An_unconfigured_library_stays_idle_and_reports_degraded()
    {
        var context = Context();
        var library = new ZwaveLibrary();
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        await library.OnInitializeAsync(context);
        await library.OnStartAsync(context);
        var health = await library.HealthCheckAsync();
        Assert.Contains("No Z-Wave controller configured", health.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, ZwaveKeyStore.FileName)));
        await library.OnStopAsync();
    }

    [Fact]
    public async Task Disabled_library_does_nothing()
    {
        File.WriteAllText(Path.Combine(_root, "config.zwave.json"), """{ "enabled": false }""");
        var context = Context();
        var library = new ZwaveLibrary();
        await library.OnConfigureAsync(context);
        await context.Configuration.LoadAllAsync();
        await library.OnInitializeAsync(context);
        await library.OnStartAsync(context);
        Assert.Contains("disabled", (await library.HealthCheckAsync()).Message, StringComparison.OrdinalIgnoreCase);
        await library.OnStopAsync();
        Assert.False(File.Exists(Path.Combine(_root, ZwaveKeyStore.FileName)));
    }

    private LibraryContext Context() => new()
    {
        LibraryId = "CL.Zwave",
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
