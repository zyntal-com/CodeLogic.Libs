# CL.NetUtils

> DNSBL blacklist checking and MaxMind GeoIP geolocation — screen abusive IPs and locate visitors with one library.

`CL.NetUtils` adds two network-reputation tools to a CodeLogic application behind a single `NetUtilsLibrary` surface. The **DNSBL checker** queries blacklist zones (IPv4 and IPv6, with primary and fallback providers) to decide whether an address is listed as a known abuser. The **GeoIP service** resolves an address to a country, city, coordinates, and time zone (or, with an ASN or ISP edition, to its network operator) using a [MaxMind GeoLite2/GeoIP2](https://www.maxmind.com/) `.mmdb` database, which can be supplied on disk or auto-downloaded with your MaxMind credentials.

There is no standalone DNS-lookup service — DNS resolution is an internal detail of the DNSBL checker.

| | |
|---|---|
| **Package** | [`CodeLogic.NetUtils`](https://www.nuget.org/packages/CodeLogic.NetUtils) |
| **Library class** | `CL.NetUtils.NetUtilsLibrary` |
| **Config file** | `config.netutils.json` (section `netutils`) |
| **Dependencies** | MaxMind.GeoIP2 6.2.0 |

## Install & load

```bash
dotnet add package CodeLogic.NetUtils
```

```csharp
using CL.NetUtils;
using CL.NetUtils.Models;   // DnsblCheck, IpLocation, DnsblCheckRequest, NetUtilsErrorCodes
using CodeLogic.Core.Results;

await Libraries.LoadAsync<NetUtilsLibrary>();   // register before ConfigureAsync()
await CodeLogic.ConfigureAsync();
await CodeLogic.StartAsync();

var net = Libraries.Get<NetUtilsLibrary>();
```

The library exposes four members:

| Member | Type | Notes |
|--------|------|-------|
| `Dnsbl` | `DnsblChecker` | Always available once the library has initialized (throws only before that). While DNSBL checking is switched off (`enabled` or `dnsbl.enabled` is `false`), `Dnsbl.IsEnabled` is `false` and every check fails with `netutils.dnsbl_disabled` ("DNSBL checking is disabled"), without a DNS query. |
| `HasDnsbl` | `bool` | `true` when DNSBL checking is enabled. |
| `GeoIp` | `GeoIpService` | **Throws** if accessed when no database is available — guard with `HasGeoIp`. |
| `HasGeoIp` | `bool` | `true` only when a GeoIP database loaded successfully on startup. |

## DNSBL checking

`DnsblChecker.CheckIpAsync` resolves the address against one or more DNSBL zones and returns a `Result<DnsblCheck>`. A check that ran is a success whatever the verdict (`DnsblCheck.Status`); a check that could not run is an `Error` (see [Errors](#errors)). Two overloads are available.

### Using the configured zones

The no-request overload uses the zones from `config.netutils.json`:

```csharp
Result<DnsblCheck> result = await net.Dnsbl.CheckIpAsync("203.0.113.1");

switch (result)
{
    case DnsblCheck check:
        Console.WriteLine(check.Status switch
        {
            DnsblCheckStatus.Blacklisted    => $"Listed by {check.MatchedService}",
            // No zone that answered lists it, but these zones could not be checked.
            DnsblCheckStatus.Indeterminate  => $"Unknown: {string.Join(", ", check.FailedServices)} did not answer",
            DnsblCheckStatus.NotBlacklisted => "Clean.",
            _                               => $"Unexpected status {check.Status}",
        });
        break;
    case ValidationError e:            // netutils.invalid_ip_address
        Console.WriteLine($"Not an IP address: {e.Message}");
        break;
    case UnavailableError { Code: NetUtilsErrorCodes.Cancelled }:
        Console.WriteLine("Check cancelled.");
        break;
    case Error e:                      // netutils.dnsbl_disabled, netutils.dnsbl_check_failed
        Console.WriteLine($"Check did not run: [{e.Code}] {e.Message}");
        break;
}
```

The default blacklist zones are:

| Address family | Primary | Fallback |
|----------------|---------|----------|
| IPv4 | `zen.spamhaus.org`, `dnsbl.sorbs.net` | `b.barracudacentral.org` |
| IPv6 | `zen.spamhaus.org`, `dnsbl6.sorbs.net` | `v6.b.barracudacentral.org` |

The checker picks the IPv4 or IPv6 zone set based on the address it is given, then:

1. Queries the primary zones. With `ParallelQueries` (the default) they are queried concurrently and every zone's answer is collected; with `ParallelQueries` off they are queried one at a time and the check stops at the first listing.
2. Queries the fallback zones the same way, but only when no primary zone lists the address (whether the primaries answered or failed).
3. Reports `Blacklisted` with the first listing zone (in list order) if any zone lists the address. Otherwise, if any zone could not be checked, it reports `Indeterminate` with those zones in `FailedServices`; only when every queried zone answered "not listed" is the result `NotBlacklisted`.

Each zone is trimmed (whitespace, trailing dot) and must be a DNS name: at least two labels of letters, digits, `-` and `_`, not ending in a numeric label. Anything else (a blank line, an IP literal, spaces, control characters) is never sent to the resolver and is reported in `FailedServices`, so the check is `Indeterminate` rather than clean. `MatchedService` and `FailedServices` hold the trimmed zone names.

A zone counts as answered "not listed" on NXDOMAIN or no A record, or when it only returns addresses outside `127.0.0.0/8` (a parked or wildcarded dead zone). It counts as failed when the lookup times out (`TimeoutSeconds`, per zone), the resolver fails (SERVFAIL, network error), or it returns a DNSBL error code such as Spamhaus' `127.255.255.x` (public resolver blocked, query limit). Any other `127.x.x.x` answer is a listing.

> **Private and local addresses are never queried.** Loopback, RFC 1918 (`10/8`, `172.16/12`, `192.168/16`), link-local `169.254/16`, CGNAT `100.64/10`, `0/8`, the documentation and benchmarking ranges, multicast/reserved/broadcast, and IPv6 `::`, link-local / site-local / unique-local, multicast and `2001:db8::/32` are short-circuited and returned as **not blacklisted** without any DNS lookup.

### Per-call overrides with `DnsblCheckRequest`

Apps that store their own DNSBL zones or IP allowlists (e.g. in a database) can bypass the static config with the request overload. Supply per-call service lists, a timeout, and an optional async allowlist predicate — returning `true` from `IsAllowedAsync` skips all DNSBL queries for that IP and returns **not blacklisted**. The predicate receives the address in canonical form (`1.2.3.4` for the inputs `1.2.3.4`, `::ffff:1.2.3.4` and `0x01.0x02.0x03.0x04`), so an allowlist compares one spelling; `DnsblCheck.IpAddress` still echoes the caller's text.

A check whose cancellation token fires fails with an `UnavailableError` coded `netutils.cancelled`: the caller's own abort, never a verdict on the address, and distinguishable from `Indeterminate` (zones failed). Nothing is thrown.

```csharp
var request = new DnsblCheckRequest
{
    Ipv4Services         = ["zen.spamhaus.org"],
    Ipv4FallbackServices = ["b.barracudacentral.org"],
    Ipv6Services         = ["zen.spamhaus.org"],
    Ipv6FallbackServices = ["v6.b.barracudacentral.org"],
    Timeout              = TimeSpan.FromSeconds(5),
    DetailedLogging      = false,
    IsAllowedAsync       = async (ip, ct) => await myAllowlist.ContainsAsync(ip, ct),
};

Result<DnsblCheck> result = await net.Dnsbl.CheckIpAsync("203.0.113.1", request);
```

`DnsblCheckRequest` (sealed class) fields:

| Member | Type | Default | Description |
|--------|------|---------|-------------|
| `Ipv4Services` | `IReadOnlyList<string>` | empty | Primary IPv4 zones for this call. |
| `Ipv4FallbackServices` | `IReadOnlyList<string>` | empty | IPv4 fallback zones. |
| `Ipv6Services` | `IReadOnlyList<string>` | empty | Primary IPv6 zones. |
| `Ipv6FallbackServices` | `IReadOnlyList<string>` | empty | IPv6 fallback zones. |
| `IsAllowedAsync` | `Func<string, CancellationToken, Task<bool>>?` | `null` | Allowlist predicate, called with the canonical address; `true` skips all queries. |
| `Timeout` | `TimeSpan` | `5s` | Per-zone DNS timeout. |
| `ParallelQueries` | `bool` | `true` | Query the zones of a list concurrently; `false` queries them one at a time and stops at the first listing. |
| `DetailedLogging` | `bool` | `false` | Log each zone query. |

### `DnsblCheck`

```csharp
public sealed record DnsblCheck
{
    public required string IpAddress { get; init; }            // the caller's text
    public required IpAddressType AddressType { get; init; }   // IPv4 | IPv6 | Unknown
    public required DnsblCheckStatus Status { get; init; }     // NotBlacklisted | Blacklisted | Indeterminate
    public bool IsBlacklisted { get; }                         // Status == Blacklisted
    public string? MatchedService { get; init; }               // the zone that matched, or null
    public IReadOnlyList<string> FailedServices { get; init; } // zones that could not be checked
    public DateTime CheckedAt { get; init; }                   // UTC
}
```

`IsBlacklisted` is `false` for `Indeterminate`, so code that only checks `IsBlacklisted` treats an unchecked address as allowed; check `Status` to decide yourself.

## GeoIP

`GeoIpService` resolves an address against a MaxMind `.mmdb` database. Because the service requires a database, **always guard access with `HasGeoIp`** — reading `net.GeoIp` when no database is loaded throws.

The edition is read from the database's metadata (`GeoIpService.LoadedDatabaseType`) and decides which fields a lookup fills:

| Edition (examples) | Fields filled |
|--------------------|---------------|
| City (`GeoLite2-City`, `GeoIP2-City`) | country, city, subdivision, postal code, coordinates, time zone |
| Enterprise (`GeoIP2-Enterprise`) | as City, plus `Isp`, `AutonomousSystemNumber`, `AutonomousSystemOrganization` |
| Country (`GeoLite2-Country`, `GeoIP2-Country`) | `CountryName`, `CountryCode` |
| ASN (`GeoLite2-ASN`) | `AutonomousSystemNumber`, `AutonomousSystemOrganization` |
| ISP (`GeoIP2-ISP`) | `Isp`, `AutonomousSystemNumber`, `AutonomousSystemOrganization` |

Other editions (Anonymous-IP, Connection-Type, Domain) carry no location data and fail initialization.

`LookupIpAsync` returns a `Result<IpLocation>`: the location data, or an `Error` (see [Errors](#errors)).

```csharp
if (net.HasGeoIp)
{
    Result<IpLocation> geo = await net.GeoIp.LookupIpAsync("203.0.113.1");
    Console.WriteLine(geo switch
    {
        IpLocation l     => $"{l.CityName}, {l.CountryName} ({l.CountryCode}) [{l.Latitude}, {l.Longitude}] {l.TimeZone}",
        NotFoundError    => "Not in the database.",            // netutils.location_not_found
        ValidationError  => "Not an IP address.",              // netutils.invalid_ip_address
        Error e          => $"Lookup failed: {e.Code}",        // netutils.geoip_unavailable, netutils.geoip_lookup_failed
        null             => "No result.",
    });
}
```

### Where the database comes from

On startup the library calls `GeoIpService.InitializeAsync`, which loads (or downloads) the database and throws if none can be obtained — leaving `HasGeoIp` `false`. The database path is:

- `GeoIp.DatabasePath` if set, otherwise
- `{dataDir}/geoip/{DatabaseType}.mmdb` (default `GeoLite2-City.mmdb`). `DatabaseType` must be an edition id (letters, digits, `-`, `_`, `.`; no path separators or `..`), otherwise configuration validation fails.

During initialization a missing database is always downloaded. When `GeoIp.AutoUpdate` is `true`, an existing database is also refreshed; a failed refresh is logged and the existing database stays in use. Downloads are a **no-op** if `AccountId` is `0` or `LicenseKey` is empty. Otherwise it downloads the archive from `DownloadUrl` (with `{DatabaseType}` replaced by `DatabaseType`, so the default URL fetches the configured edition) using HTTP Basic Auth (`AccountId` : `LicenseKey`) and installs the `.mmdb` at the resolved path.

- **Trusted URL only.** The credentials go to `DownloadUrl`, so it must be an `https` URL whose host is listed in `TrustedDownloadHosts` (default: `download.maxmind.com` only). Anything else is refused before a request is sent, and also fails configuration validation. Add a host only for a mirror you trust with the license key.
- **Selective, atomic install.** The archive (`tar.gz` or `zip`) is unpacked in a private temporary directory next to the database. Only the `.mmdb` entry (preferring `{DatabaseType}.mmdb`) is extracted, by content only, so licence files and entry paths never reach the data directory. The extracted file is opened with the MaxMind reader: its metadata must parse, it must be a supported edition of the same kind as `DatabaseType` (a Country download never replaces a City database), and a test lookup must walk its search tree. Only then does it replace the database in one rename, and an open reader switches to it without a gap (readers load the database into memory, so the file is never locked). A failed, corrupt or wrong-type download leaves the existing database and reader in use.

To download automatically, set your MaxMind credentials:

```json
{
  "geoIp": {
    "enabled": true,
    "autoUpdate": true,
    "accountId": 123456,
    "licenseKey": "your-maxmind-license-key",
    "databaseType": "GeoLite2-City"
  }
}
```

### `IpLocation`

```csharp
public sealed record IpLocation
{
    public required string IpAddress { get; init; }
    public string? CountryName { get; init; }
    public string? CountryCode { get; init; }     // ISO alpha-2
    public string? CityName { get; init; }
    public string? SubdivisionName { get; init; }
    public string? PostalCode { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public string? TimeZone { get; init; }         // IANA, e.g. "Europe/Copenhagen"
    public string? Isp { get; init; }
    public long? AutonomousSystemNumber { get; init; }        // ASN, ISP, Enterprise
    public string? AutonomousSystemOrganization { get; init; }
    public DateTime LookedUpAt { get; init; }      // UTC
}
```

A lookup succeeds only when data was found: a country code or, for ASN and ISP editions (which have no country), an autonomous system number or ISP. An entry without any of those is `netutils.location_not_found`, like an address the database does not contain.

## Errors

Every failure is an `Error` whose `Code` is a constant in `NetUtilsErrorCodes`; each code always comes with the same kind.

| Code | Constant | Kind | When |
|------|----------|------|------|
| `netutils.invalid_ip_address` | `InvalidIpAddress` | `ValidationError` | The text given to a check or lookup is not an IP address. |
| `netutils.dnsbl_disabled` | `DnsblDisabled` | `UnavailableError` | DNSBL checking is switched off; no query was sent. |
| `netutils.dnsbl_check_failed` | `DnsblCheckFailed` | `InternalError` | Unexpected exception during a check (e.g. a throwing allowlist). The message is fixed, `Details` is the exception type; the exception is logged. |
| `netutils.location_not_found` | `LocationNotFound` | `NotFoundError` | No entry for the address, or an entry with no country, ASN or ISP. |
| `netutils.geoip_unavailable` | `GeoIpUnavailable` | `UnavailableError` | The `GeoIpService` has no open database (not initialized, or disposed). |
| `netutils.geoip_lookup_failed` | `GeoIpLookupFailed` | `InternalError` | The MaxMind reader failed. The message is fixed, `Details` is the exception type. |
| `netutils.cancelled` | `Cancelled` | `UnavailableError` | The caller's cancellation token fired (DNSBL check or download). |
| `netutils.download_*`, `netutils.checksum_*`, `netutils.invalid_database` | see [Download errors](#download-errors) | | GeoIP database download failures. |

## Configuration

The library writes `config.netutils.json` (section `netutils`) with defaults on first run. Keys are camelCase and matched case-sensitively; a PascalCase key is ignored and its default stays active.

```json
{
  "enabled": true,
  "dnsbl": {
    "enabled": true,
    "ipv4Services": ["zen.spamhaus.org", "dnsbl.sorbs.net"],
    "ipv4FallbackServices": ["b.barracudacentral.org"],
    "ipv6Services": ["zen.spamhaus.org", "dnsbl6.sorbs.net"],
    "ipv6FallbackServices": ["v6.b.barracudacentral.org"],
    "timeoutSeconds": 5,
    "parallelQueries": true,
    "detailedLogging": false
  },
  "geoIp": {
    "enabled": true,
    "databasePath": "",
    "autoUpdate": false,
    "accountId": 0,
    "licenseKey": "",
    "downloadUrl": "https://download.maxmind.com/geoip/databases/{DatabaseType}/download?suffix=tar.gz",
    "trustedDownloadHosts": ["download.maxmind.com"],
    "databaseType": "GeoLite2-City",
    "timeoutSeconds": 120,
    "maxDownloadBytes": 536870912,
    "verifyChecksum": true
  }
}
```

The library implements `IConfigReloadable`: a change to this section (admin UI, `LibraryManager.UpdateConfigAsync`,
reload, the file watcher) is applied without a restart. DNSBL settings replace `Dnsbl` at once (zones, timeout,
parallelism, on/off). GeoIP settings build a new `GeoIpService` (downloading a database when the new settings need
one) and swap it in; the replaced service closes after a grace period so lookups already running on it finish. A GeoIP
configuration that fails to initialize is logged, the previous database keeps serving, and health reports Degraded.
A configuration that fails validation is logged and ignored. Read `net.Dnsbl` and `net.GeoIp` per use rather than
caching them.

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Enabled` | `bool` | `true` | Master switch; when `false` the services aren't created and health reports *disabled*. |
| `Dnsbl.Enabled` | `bool` | `true` | Enable the DNSBL checker. |
| `Dnsbl.Ipv4Services` | `string[]` | `["zen.spamhaus.org","dnsbl.sorbs.net"]` | Primary IPv4 blacklist zones. |
| `Dnsbl.Ipv4FallbackServices` | `string[]` | `["b.barracudacentral.org"]` | IPv4 zones queried when no primary zone lists the address. |
| `Dnsbl.Ipv6Services` | `string[]` | `["zen.spamhaus.org","dnsbl6.sorbs.net"]` | Primary IPv6 blacklist zones. |
| `Dnsbl.Ipv6FallbackServices` | `string[]` | `["v6.b.barracudacentral.org"]` | IPv6 fallback zones. |
| `Dnsbl.TimeoutSeconds` | `int` | `5` | Per-zone DNS timeout in seconds; a zone that times out makes the result `Indeterminate` unless another zone lists the address. |
| `Dnsbl.ParallelQueries` | `bool` | `true` | Query the zones of a list concurrently; `false` queries them one at a time and stops at the first listing. |
| `Dnsbl.DetailedLogging` | `bool` | `false` | Log each individual zone query. |
| `GeoIp.Enabled` | `bool` | `true` | Enable the GeoIP service. |
| `GeoIp.DatabasePath` | `string` | `""` | Explicit `.mmdb` path; blank auto-resolves to `{dataDir}/geoip/{DatabaseType}.mmdb`. |
| `GeoIp.AutoUpdate` | `bool` | `false` | Refresh the database on startup when credentials are set (a missing database is always downloaded; a failed refresh keeps the old one). |
| `GeoIp.AccountId` | `int` | `0` | MaxMind account id; required for download. |
| `GeoIp.LicenseKey` | `string` | `""` | MaxMind license key (secret); required for download. |
| `GeoIp.DownloadUrl` | `string` | MaxMind, `{DatabaseType}` edition | Download endpoint returning a `tar.gz` or `zip`; `{DatabaseType}` is replaced with `DatabaseType`. Must be `https` on a host in `TrustedDownloadHosts`. |
| `GeoIp.TrustedDownloadHosts` | `string[]` | `["download.maxmind.com"]` | Hosts `DownloadUrl` may use (exact, case-insensitive). |
| `GeoIp.DatabaseType` | `string` | `GeoLite2-City` | MaxMind edition id (City, Country, Enterprise, ASN or ISP); the default file name, the `{DatabaseType}` in `DownloadUrl`, and the kind a download must have. |
| `GeoIp.TimeoutSeconds` | `int` | `120` | Time allowed for one whole download: the checksum fetch, the request and reading the entire archive body (GeoLite2-City is about 70 MB, so allow for your link). A download that runs longer fails with `netutils.download_timeout` and the existing database stays in use. |
| `GeoIp.MaxDownloadBytes` | `long` | `536870912` (512 MB) | The most bytes a download may have, applied to the archive body as it arrives (`Content-Length` first, then while streaming) and again to the database as it is unpacked, so a small archive cannot inflate past it. Over it, `netutils.download_too_large`. |
| `GeoIp.VerifyChecksum` | `bool` | `true` | Fetch the SHA-256 the server publishes next to the archive (MaxMind: the download URL with `.sha256` appended to `suffix`, `…download?suffix=tar.gz.sha256`; otherwise `.sha256` appended to the path) before the download and refuse one that does not match (`netutils.checksum_mismatch`; an unreadable or missing checksum file is `netutils.checksum_unavailable`). Turn it off only for a mirror in `TrustedDownloadHosts` that publishes no checksum. |

### Download errors

`GeoIpService.DownloadDatabaseAsync` returns a `Result`. On any failure the existing database and the open reader
stay as they were; the codes are in `NetUtilsErrorCodes`:

| Code | Kind | When |
|------|------|------|
| `netutils.download_refused` | `ValidationError` | No MaxMind credentials, an untrusted `DownloadUrl`, or an invalid limit: nothing was sent. |
| `netutils.download_failed` | `UnavailableError` | A network error or an HTTP error status (404 usually means wrong credentials). |
| `netutils.download_timeout` | `TimeoutError` | `TimeoutSeconds` ran out before the body was read. |
| `netutils.download_too_large` | `ValidationError` | The body or the unpacked database exceeds `MaxDownloadBytes`. |
| `netutils.checksum_unavailable` | `UnavailableError` | The published `.sha256` could not be fetched or is not a hex digest. |
| `netutils.checksum_mismatch` | `ValidationError` | The archive does not match the published checksum. |
| `netutils.invalid_database` | `ValidationError` | The archive holds no `.mmdb`, or not a usable database of the configured kind. |
| `netutils.cancelled` | `UnavailableError` | The caller's cancellation token fired. |

## Localization

Log lines and the `Error.Message` of the errors a check or lookup returns (invalid address, DNSBL disabled, check cancelled, check failed, GeoIP not initialized, location not found, lookup failed) come from `NetUtilsStrings`, registered as localization section `netutils`. Translate them like any CodeLogic localization model; the English defaults apply until translations load. Caller-supplied addresses and zones are logged with control characters replaced and cut to 64 characters, so they cannot forge log lines.

## Health check

`HealthCheckAsync()` reports the library status, with a message such as `DNSBL on, GeoIP not configured`.

| Situation | Status |
|-----------|--------|
| `Enabled` is `false` | Healthy (*disabled*) |
| A service is switched off, or GeoIP has neither a database file nor MaxMind credentials (*not configured*) | Healthy |
| GeoIP is set up (database file or credentials) but failed to start — download failed, corrupt file | Degraded (`GeoIP failed: <reason>`) |
| Called before initialization | Unhealthy |

`HasGeoIp` tells callers whether lookups are available.

```csharp
var status = await net.HealthCheckAsync();
// status.Status : Healthy | Degraded | Unhealthy
```

## See also

- [Getting Started](../getting-started.md) — load, configure, and use any `CL.*` library.
- [API Reference](../api/index.md) — generated type/member documentation.
- [Package on NuGet](https://www.nuget.org/packages/CodeLogic.NetUtils)

Archive extraction checks the same cancellation/timeout token as downloading on every decompression read and output chunk. A cancelled extraction cannot install its partially written database.
