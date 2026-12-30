<p align="center">
  <img src="logo.svg" alt="CodeLogic Libraries" width="128" height="128">
</p>

<h1 align="center">CodeLogic Libraries</h1>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green.svg" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/.NET-11-512bd4" alt=".NET 11">
  <a href="https://zyntal-com.github.io/CodeLogic.Libs/"><img src="https://img.shields.io/badge/docs-zyntal-com.github.io-2f86ad" alt="Documentation"></a>
</p>

<p align="center">
  Thirteen .NET 11 libraries for
  <a href="https://github.com/zyntal-com/CodeLogic">CodeLogic 5</a>,
  published as nineteen packages (CL.Data adds four provider packages and two design-time packages).
  Each is a self-contained <code>ILibrary</code> with auto-generated configuration,
  lifecycle management, and health checks.
</p>

## Libraries

| Package | Version | Description |
|---------|---------|-------------|
| [CodeLogic.Common](CL.Common/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.Common?label=)](https://www.nuget.org/packages/CodeLogic.Common) | Utility toolkit — encryption, hashing, ID/password generation, JSON, cron, networking |
| [CodeLogic.Data](CL.Data/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.Data?label=)](https://www.nuget.org/packages/CodeLogic.Data) | Database framework: typed LINQ, repositories, joins, schema sync and migrations, unified caching, read replicas, resilience, OpenTelemetry, bulk copy; providers `CodeLogic.Data.MySql`, `CodeLogic.Data.PostgreSql`, `CodeLogic.Data.SqlServer` and `CodeLogic.Data.Sqlite` |
| [CodeLogic.Mail](CL.Mail/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.Mail?label=)](https://www.nuget.org/packages/CodeLogic.Mail) | SMTP send, IMAP and POP3 read with IDLE, OAuth2, DKIM, S/MIME and PGP, and a lightweight template engine |
| [CodeLogic.Mqtt](CL.Mqtt/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.Mqtt?label=)](https://www.nuget.org/packages/CodeLogic.Mqtt) | MQTT clients with automatic reconnect and resubscribe, plus an embedded broker with users, topic permissions and persistent retained messages |
| [CodeLogic.DeviceProtocols](CL.DeviceProtocols/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.DeviceProtocols?label=)](https://www.nuget.org/packages/CodeLogic.DeviceProtocols) | Z-Wave (500/700/800 sticks, S2 and S0) and Zigbee (Silicon Labs and Texas Instruments sticks) with one way to use devices of both; ported from zwave-js and zigbee-herdsman |
| [CodeLogic.DeviceProtocols.Catalog](CL.DeviceProtocols.Catalog/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.DeviceProtocols.Catalog?label=)](https://www.nuget.org/packages/CodeLogic.DeviceProtocols.Catalog) | Classes for 8,316 real Zigbee and Z-Wave devices: settings, instructions and fixes, for `CodeLogic.DeviceProtocols` |
| [CodeLogic.Storage](CL.Storage/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.Storage?label=)](https://www.nuget.org/packages/CodeLogic.Storage) | Safe mounted local, S3, FTP/SFTP, WebDAV, Azure, GCS, and Swift storage, with verified and resumable transfers, a durable transfer queue, three-way sync, and change watching |
| [CodeLogic.Imaging](CL.Imaging/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.Imaging?label=)](https://www.nuget.org/packages/CodeLogic.Imaging) | Safe image loading, fluent editing pipeline (resize, crop, smart crop, colour, filters, watermarks, text), EXIF metadata, palettes, BlurHash, perceptual hashes, responsive variants |
| [CodeLogic.SocialConnect](CL.SocialConnect/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.SocialConnect?label=)](https://www.nuget.org/packages/CodeLogic.SocialConnect) | Discord webhooks + Steam Web API (profiles, bans, games, ticket auth) |
| [CodeLogic.NetUtils](CL.NetUtils/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.NetUtils?label=)](https://www.nuget.org/packages/CodeLogic.NetUtils) | DNSBL blacklist checking + MaxMind GeoIP2 location lookups |
| [CodeLogic.GameNetQuery](CL.GameNetQuery/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.GameNetQuery?label=)](https://www.nuget.org/packages/CodeLogic.GameNetQuery) | Game-server queries — Valve A2S/RCON (CS2/CSS) and Minecraft UDP/RCON |
| [CodeLogic.SystemStats](CL.SystemStats/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.SystemStats?label=)](https://www.nuget.org/packages/CodeLogic.SystemStats) | Cross-platform CPU, memory, process, and uptime stats |
| [CodeLogic.GitHelper](CL.GitHelper/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.GitHelper?label=)](https://www.nuget.org/packages/CodeLogic.GitHelper) | Git repository automation via LibGit2Sharp |
| [CodeLogic.TwoFactorAuth](CL.TwoFactorAuth/) | [![NuGet](https://img.shields.io/nuget/v/CodeLogic.TwoFactorAuth?label=)](https://www.nuget.org/packages/CodeLogic.TwoFactorAuth) | TOTP 2FA with QR-code generation |

All packages target **.NET 11** and depend on **CodeLogic 5.0** (range `[5.0.37, 6.0.0)` today: the floor is the CodeLogic version the libraries are built against). On .NET 10, use the 4.9.x packages (CodeLogic `[4.9.0, 5.0.0)`), maintained on the `support/4.x` branch.

Every library and the CodeLogic framework itself share one version line: **`5.0.<patch>`** (4.9 on the .NET 10 maintenance line).
The `major.minor` is hand-controlled in the repo-root `version.txt`; the patch is the CI run
number. See [Versioning](docs/versioning.md) for the full scheme and [release notes](https://github.com/zyntal-com/CodeLogic.Libs/releases) for dependency upgrades and migration details.

## Quick start

### 1. Install

```bash
# The CodeLogic framework comes in transitively — install only the libraries you need.
dotnet add package CodeLogic.Mail
dotnet add package CodeLogic.Data.MySql   # brings CodeLogic.Data
```

### 2. Load & start

Register each library **before** `ConfigureAsync()`, then run the lifecycle:

```csharp
using CodeLogic;

var init = await CodeLogic.InitializeAsync(o => { o.AppVersion = "1.0.0"; });
if (!init.Success) return 1;

await Libraries.LoadAsync<CL.Mail.MailLibrary>();

await CodeLogic.ConfigureAsync();   // generates/loads each library's config
await CodeLogic.StartAsync();       // runs Initialize → Start
```

Every library runs the same four-phase lifecycle automatically:
**Configure** (register config) → **Initialize** (open connections, build services) →
**Start** (health check, background workers) → **Stop** (graceful shutdown).

### 3. Configure

On first run each library writes a JSON config file with defaults into its own directory under
`Libraries/<LibraryId>/` — for example `config.mail.json`. Edit and restart.
Validation runs on startup, so invalid config stops the boot with a clear error.

### 4. Use

```csharp
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.MySql;
using CL.Data.Providers;

DataProviderRegistry.Register(MySqlDataProvider.Instance);
await using var db = Database.Create("main", new DataConnectionConfig
{
    Provider = "mysql", Host = "localhost", Database = "app", Username = "app", Password = "secret",
}).ValueOrThrow();

var users = await db.Query<UserRecord>()
    .Where(u => u.IsActive && u.Role == "admin")
    .OrderBy(u => u.Name)
    .ToPagedListAsync(page: 1, pageSize: 20);
```

CL.Data also works without the CodeLogic runtime, as above. With the runtime, load `CL.Data.Hosting.DataLibrary` and a
provider library; connections then come from `config.data.json`, with live reload and health checks
([docs](docs/libs/data/index.md)).

## How libraries work

Every CodeLogic library follows the same shape:

1. **`ILibrary` implementation** — the lifecycle hooks.
2. **Config model** (`ConfigModelBase`) — auto-generated JSON, validated on startup.
3. **Service classes** — the actual functionality, reached through the library instance.
4. **Health check** — reports Healthy / Degraded / Unhealthy via `HealthCheckAsync()`.

Libraries load before your application starts and stop after it stops, so your code can always
rely on database connections, mail services, and the rest being available.

```csharp
// Resolve a loaded library anywhere in your code:
var mail = Libraries.Get<CL.Mail.MailLibrary>()!;
var sent = await mail.Smtp.SendAsync(message);

// Result<T> is a union, so the compiler checks that a switch covers every case.
var text = sent switch
{
    MailSendReceipt receipt => $"Sent {receipt.MessageId}",
    ValidationError e       => $"Rejected: {e.Message}",
    Error e                 => $"Failed: {e.Code}",
    null                    => "No result",
};
```

Operations return CodeLogic `Result` / `Result<T>` rather than throwing for expected failures. A failure
carries an `Error` whose kind (`NotFoundError`, `ValidationError`, `TimeoutError`, ...) you can match on.
`ValueOrThrow()` / `ThrowIfFailure()` turn a failure into an exception where that is simpler (tests, startup).
Every library works this way, CL.NetUtils included: a DNSBL check returns `Result<DnsblCheck>` and a GeoIP lookup
`Result<IpLocation>`.

## Documentation

📖 **Full documentation: [zyntal-com.github.io/CodeLogic.Libs](https://zyntal-com.github.io/CodeLogic.Libs/)**

- [Getting Started](https://zyntal-com.github.io/CodeLogic.Libs/getting-started.html)
- [All Libraries](https://zyntal-com.github.io/CodeLogic.Libs/libs/) — per-library guides
- [API Reference](https://zyntal-com.github.io/CodeLogic.Libs/api/) — generated from source XML docs

Each package also ships a focused `README.md` and `CHANGELOG.md` in its folder.

## Requirements

- [CodeLogic 5.0+](https://github.com/zyntal-com/CodeLogic)
- .NET 11 SDK or later

## License

MIT — see [LICENSE](LICENSE).
