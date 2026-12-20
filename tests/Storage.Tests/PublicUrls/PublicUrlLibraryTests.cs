using System.Text.Json;
using System.Text.Json.Nodes;
using CL.Storage.Abstractions;
using CL.Storage.Configuration;
using CL.Storage.Errors;
using CL.Storage.Models;
using CL.Storage.PublicUrls;
using CodeLogic.Core.Events;
using CodeLogic.Framework.Libraries;
using Xunit;
using static Storage.Tests.PublicUrls.PublicUrlTestSupport;
using StorageLib = CL.Storage.StorageLibrary;
using V = CL.Storage.Models.StoragePublicUrlVerification;

namespace Storage.Tests.PublicUrls;

/// <summary>Public URLs through a real <see cref="LibraryManager"/>: settings, live reload and redaction.</summary>
public sealed class PublicUrlLibraryTests : IAsyncLifetime
{
    private readonly TestDirectory _dir = new();
    private LibraryManager _manager = null!;
    private StorageLib _storage = null!;
    private string _localConfigPath = null!;

    private static JsonObject Signed(params (string Id, string Secret)[] keys) => new()
    {
        ["baseUrl"] = "https://files.example.test/media",
        ["signing"] = new JsonObject
        {
            ["scheme"] = "cloudflareHmac",
            ["windowSeconds"] = 21_600,
            ["lifetimeSeconds"] = 43_200,
            ["keys"] = new JsonArray([.. keys.Select(key => (JsonNode)new JsonObject { ["keyId"] = key.Id, ["secret"] = key.Secret })])
        }
    };

    public async Task InitializeAsync()
    {
        var root = _dir.CreateDirectory("codelogic");
        var libDir = Path.Combine(root, "Libraries", "CL.Storage");
        Directory.CreateDirectory(libDir);
        _localConfigPath = Path.Combine(libDir, "config.storage.local.json");
        await File.WriteAllTextAsync(_localConfigPath, new JsonObject
        {
            ["connections"] = new JsonObject
            {
                ["Default"] = new JsonObject { ["rootPath"] = _dir.CreateDirectory("default"), ["publicUrl"] = Signed(("k1", SecretA)) },
                ["Theme"] = new JsonObject
                {
                    ["rootPath"] = _dir.CreateDirectory("theme"),
                    ["publicUrl"] = new JsonObject { ["baseUrl"] = "https://files.example.test/theme" }
                },
                ["Plain"] = new JsonObject { ["rootPath"] = _dir.CreateDirectory("plain") }
            }
        }.ToJsonString());

        _manager = new LibraryManager(new EventBus()) { FrameworkRootPath = root };
        await _manager.LoadLibraryAsync<StorageLib>();
        await _manager.ConfigureAllAsync();
        await _manager.InitializeAllAsync();
        await _manager.StartAllAsync();
        _storage = (StorageLib)_manager.GetLibrary("CL.Storage")!;
    }

    public async Task DisposeAsync()
    {
        await _manager.StopAllAsync();
        _manager.Dispose();
        _dir.Dispose();
    }

    private object BackendOf(string id)
    {
        using var lease = _storage.AcquireOperation(id);
        return lease.Backend;
    }

    private JsonNode LocalConfig() => JsonNode.Parse(File.ReadAllText(_localConfigPath))!;

    private Task<CodeLogic.Core.Configuration.ConfigApplyResult> UpdateLocalAsync(JsonNode config) =>
        _manager.UpdateConfigAsync("CL.Storage", "storage.local", config.ToJsonString(), changedBy: "test");

    [Fact]
    public void Urls_follow_each_connection_s_settings()
    {
        var media = _storage.GetPublicUrls().GetPublicUrl("m/a.webp").ValueOrThrow();
        Assert.True(media.IsSigned);
        Assert.Equal("k1", media.KeyId);
        Assert.StartsWith("https://files.example.test/media/m/a.webp?verify=", media.Url, StringComparison.Ordinal);

        // The extension methods on IStorageService reach the same policy.
        var storage = _storage.GetStorage("Default");
        Assert.Equal(media.Url, storage.GetPublicUrl("m/a.webp").ValueOrThrow().Url);
        Assert.Equal("m/a.webp", Assert.IsType<V.Valid>(storage.VerifyPublicUrl(Target(media.Url))).Path);
        Assert.Equal("https://files.example.test/media/m/a.webp", storage.GetCanonicalUrl("m/a.webp").ValueOrThrow());
        Assert.Equal(2, storage.GetPublicUrls(["a", "b"]).Count(url => url.ValueOrThrow().IsSigned));

        var theme = _storage.GetPublicUrls("Theme").GetPublicUrl("css/site.css").ValueOrThrow();
        Assert.Equal("https://files.example.test/theme/css/site.css", theme.Url);
        Assert.False(theme.IsSigned);

        var plain = _storage.GetPublicUrls("Plain");
        Assert.Equal(StorageErrors.UnsupportedCode, plain.GetPublicUrl("a.txt").Error!.Code);
        Assert.Equal(StorageErrors.UnsupportedCode, plain.GetCanonicalUrl("a.txt").Error!.Code);
        Assert.Equal(StorageErrors.UnsupportedCode, plain.GetPublicUrlInfo().Error!.Code);
        Assert.Equal(StorageErrors.UnsupportedCode, Assert.Single(plain.GetPublicUrls(["a.txt"])).Error!.Code);
        Assert.IsType<V.Malformed>(plain.Verify("/a.txt"));
    }

    [Fact]
    public async Task A_reload_rotates_keys_without_replacing_the_backend()
    {
        var service = _storage.GetPublicUrls();
        var backend = BackendOf("Default");
        var issued = Target(service.GetPublicUrl("m/a.webp"));

        var config = LocalConfig();
        config["connections"]!["Default"]!["publicUrl"] = Signed(("k2", SecretB), ("k1", SecretA));
        var result = await UpdateLocalAsync(config);

        Assert.True(result.Applied, result.ToString());
        Assert.Same(backend, BackendOf("Default"));
        // The same service object signs with the new key and still accepts the old one.
        var fresh = service.GetPublicUrl("m/a.webp").ValueOrThrow();
        Assert.Equal("k2", fresh.KeyId);
        Assert.Equal("k1", Assert.IsType<V.Valid>(service.Verify(issued)).KeyId);
        Assert.Equal("k2", Assert.IsType<V.Valid>(service.Verify(Target(fresh.Url))).KeyId);

        config["connections"]!["Default"]!["publicUrl"] = Signed(("k2", SecretB));
        Assert.True((await UpdateLocalAsync(config)).Applied);
        Assert.IsType<V.BadSignature>(service.Verify(issued));
        Assert.Same(backend, BackendOf("Default"));
    }

    [Fact]
    public async Task Removing_the_section_turns_public_urls_off_and_adding_it_turns_them_on()
    {
        var config = LocalConfig();
        config["connections"]!["Default"]!.AsObject().Remove("publicUrl");
        config["connections"]!["Plain"]!["publicUrl"] = Signed(("p1", SecretC));
        Assert.True((await UpdateLocalAsync(config)).Applied);

        Assert.Equal(StorageErrors.UnsupportedCode, _storage.GetPublicUrls().GetPublicUrl("a.txt").Error!.Code);
        Assert.Equal("p1", _storage.GetPublicUrls("Plain").GetPublicUrl("a.txt").ValueOrThrow().KeyId);
    }

    [Fact]
    public async Task A_new_connection_and_a_removed_one_follow_the_reload()
    {
        var config = LocalConfig();
        config["connections"]!.AsObject().Remove("Theme");
        config["connections"]!["Added"] = new JsonObject { ["rootPath"] = _dir.CreateDirectory("added"), ["publicUrl"] = Signed(("a1", SecretC)) };
        Assert.True((await UpdateLocalAsync(config)).Applied);

        Assert.Equal("a1", _storage.GetPublicUrls("Added").GetPublicUrl("x.bin").ValueOrThrow().KeyId);
        Assert.False(_storage.TryGetStorage("Theme", out _));
    }

    [Fact]
    public async Task An_invalid_change_is_refused_and_the_current_keys_stay()
    {
        var before = _storage.GetPublicUrls().GetPublicUrl("m/a.webp").ValueOrThrow();
        var config = LocalConfig();
        const string tooShort = "short-secret-value";
        config["connections"]!["Default"]!["publicUrl"] = Signed(("k2", tooShort));

        var result = await UpdateLocalAsync(config);

        Assert.False(result.IsValid);
        Assert.Contains("PublicUrl.Signing.Keys[0] ('k2'): Secret must be at least 32 bytes", result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(tooShort, result.ToString(), StringComparison.Ordinal);
        Assert.Equal(before.Url, _storage.GetPublicUrls().GetPublicUrl("m/a.webp").ValueOrThrow().Url);
    }

    [Fact]
    public async Task Diagnostics_reports_and_the_settings_schema_never_show_a_secret()
    {
        var diagnostics = (await _storage.GetConnectionDiagnosticsAsync("Default")).ValueOrThrow();
        Assert.Equal(["k1"], diagnostics.PublicUrl!.KeyIds);
        Assert.Equal("files.example.test", diagnostics.PublicUrl.Host);

        var report = await _storage.TestConnectionAsync(new LocalConnectionConfig
        {
            RootPath = _dir.CreateDirectory("tested"),
            PublicUrl = Config(keys: [("t1", SecretB)])
        });
        Assert.True(report.Succeeded, report.Error?.ToString());
        Assert.Equal(["t1"], report.Diagnostics!.PublicUrl!.KeyIds);

        var schema = _manager.GetConfigSchema("CL.Storage", "storage.local");
        var rules = StorageCloudflareRules.Build(_storage.GetPublicUrls()).ValueOrThrow();
        string[] texts =
        [
            JsonSerializer.Serialize(diagnostics), diagnostics.ToString(),
            JsonSerializer.Serialize(report), report.ToString(),
            JsonSerializer.Serialize(schema), _storage.GetConnections().Single(c => c.Id == "Default").ToString()!,
            rules.WafExpression, rules.WafRuleJson
        ];
        foreach (var text in texts)
        {
            Assert.DoesNotContain(SecretA, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretB, text, StringComparison.Ordinal);
        }
        Assert.Contains("{{secret:k1}}", rules.WafExpression, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_of_invalid_settings_reports_the_public_url_error_without_the_secret()
    {
        const string tooShort = "short-secret-value";
        var report = await _storage.TestConnectionAsync(new LocalConnectionConfig
        {
            RootPath = _dir.CreateDirectory("tested"),
            PublicUrl = Config(keys: [("t1", tooShort)])
        });

        Assert.False(report.Succeeded);
        Assert.Contains("Secret must be at least 32 bytes", report.Error!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(tooShort, JsonSerializer.Serialize(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Persisting_a_connection_keeps_its_public_url_settings()
    {
        var added = new LocalConnectionConfig { RootPath = _dir.CreateDirectory("persisted"), PublicUrl = Config(keys: [("n1", SecretC)]) };
        Assert.True((await _storage.AddOrUpdateConnectionAsync("Persisted", added, persist: true)).IsSuccess);

        Assert.Equal("n1", _storage.GetPublicUrls("Persisted").GetPublicUrl("a.txt").ValueOrThrow().KeyId);
        // Saving the section for the new connection keeps every other connection's PublicUrl.
        var file = LocalConfig();
        Assert.Equal("k1", file["connections"]!["Default"]!["publicUrl"]!["signing"]!["keys"]![0]!["keyId"]!.GetValue<string>());
        Assert.Equal("n1", file["connections"]!["Persisted"]!["publicUrl"]!["signing"]!["keys"]![0]!["keyId"]!.GetValue<string>());
        Assert.Equal("k1", _storage.GetPublicUrls().GetPublicUrl("a.txt").ValueOrThrow().KeyId);
    }

    [Fact]
    public async Task Registering_a_custom_backend_uses_its_own_public_urls()
    {
        var own = StoragePublicUrlPolicy.Create(Config(keys: [("own", SecretC)], baseUrl: "https://own.example.test")).ValueOrThrow();
        Assert.True((await _storage.RegisterBackendAsync("Custom", new FakeStorageBackend("Custom", publicUrls: own))).IsSuccess);
        Assert.True((await _storage.RegisterBackendAsync("Bare", new FakeStorageBackend("Bare"))).IsSuccess);

        var url = _storage.GetPublicUrls("Custom").GetPublicUrl("a.txt").ValueOrThrow();
        Assert.Equal("own", url.KeyId);
        Assert.StartsWith("https://own.example.test/a.txt?verify=", url.Url, StringComparison.Ordinal);
        Assert.IsType<V.Valid>(_storage.GetPublicUrls("Custom").Verify(Target(url.Url)));
        Assert.Equal(StorageErrors.UnsupportedCode, _storage.GetPublicUrls("Bare").GetPublicUrl("a.txt").Error!.Code);
        Assert.Equal(StorageErrors.UnsupportedCode, StorageCloudflareRules.Build(_storage.GetPublicUrls("Custom")).Error!.Code);
    }
}

/// <summary>A secret supplied only by a CodeLogic runtime override: used, never written to disk.</summary>
public sealed class PublicUrlRuntimeOverrideTests : IAsyncLifetime
{
    private readonly TestDirectory _dir = new();
    private LibraryManager _manager = null!;
    private StorageLib _storage = null!;
    private string _localConfigPath = null!;

    public async Task InitializeAsync()
    {
        var root = _dir.CreateDirectory("codelogic");
        var libDir = Path.Combine(root, "Libraries", "CL.Storage");
        Directory.CreateDirectory(libDir);
        _localConfigPath = Path.Combine(libDir, "config.storage.local.json");
        // The file names the scheme but holds no key: the secret comes from the environment at start-up.
        await File.WriteAllTextAsync(_localConfigPath, new JsonObject
        {
            ["connections"] = new JsonObject
            {
                ["Default"] = new JsonObject
                {
                    ["rootPath"] = _dir.CreateDirectory("default"),
                    ["publicUrl"] = new JsonObject
                    {
                        ["baseUrl"] = "https://files.example.test",
                        ["signing"] = new JsonObject { ["scheme"] = "cloudflareHmac" }
                    }
                }
            }
        }.ToJsonString());

        _manager = new LibraryManager(new EventBus()) { FrameworkRootPath = root };
        _manager.OverrideConfig<LocalStorageConfig>("CL.Storage", "storage.local", config =>
            config.Connections["Default"].PublicUrl.Signing.Keys = [new StorageUrlSigningKeyConfig { KeyId = "env", Secret = SecretA }]);
        await _manager.LoadLibraryAsync<StorageLib>();
        await _manager.ConfigureAllAsync();
        await _manager.InitializeAllAsync();
        await _manager.StartAllAsync();
        _storage = (StorageLib)_manager.GetLibrary("CL.Storage")!;
    }

    public async Task DisposeAsync()
    {
        await _manager.StopAllAsync();
        _manager.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task The_override_signs_and_saving_the_section_does_not_write_it()
    {
        var url = _storage.GetPublicUrls().GetPublicUrl("a.txt").ValueOrThrow();
        Assert.Equal("env", url.KeyId);
        Assert.DoesNotContain(SecretA, await File.ReadAllTextAsync(_localConfigPath), StringComparison.Ordinal);

        // Persisting another connection rewrites the section; the override stays in memory only.
        Assert.True((await _storage.AddOrUpdateConnectionAsync("Other", new LocalConnectionConfig { RootPath = _dir.CreateDirectory("other") }, persist: true)).IsSuccess);

        var file = await File.ReadAllTextAsync(_localConfigPath);
        Assert.Contains("\"Other\"", file, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretA, file, StringComparison.Ordinal);
        Assert.Equal(url.Url, _storage.GetPublicUrls().GetPublicUrl("a.txt").ValueOrThrow().Url);
    }
}

/// <summary>The library's clock is the one public URLs use.</summary>
public sealed class PublicUrlClockTests
{
    [Fact]
    public async Task The_library_time_provider_drives_signing_and_verification()
    {
        using var directory = new TestDirectory();
        var clock = new PublicUrlClock(Now);
        var context = StorageLibraryTestSupport.CreateContext(directory.CreateDirectory("library"));
        using var library = new StorageLib(new StorageLibraryOptions { TimeProvider = clock });
        await StorageLibraryTestSupport.InitializeAsync(library, context, configureLocal: local =>
            local.Connections["Default"] = new LocalConnectionConfig { RootPath = directory.CreateDirectory("default"), PublicUrl = Config() });

        var service = library.GetPublicUrls();
        var url = service.GetPublicUrl("a.txt").ValueOrThrow();
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_798_761_600 + 43_200), url.ExpiresAt);
        Assert.IsType<V.Valid>(service.Verify(Target(url.Url)));

        clock.Advance(TimeSpan.FromHours(12));
        Assert.IsType<V.Expired>(service.Verify(Target(url.Url)));
        Assert.NotEqual(url.Url, service.GetPublicUrl("a.txt").ValueOrThrow().Url);

        var logged = string.Join("\n", ((TestLogger)context.Logger).Errors);
        Assert.DoesNotContain(SecretA, logged, StringComparison.Ordinal);
    }
}
