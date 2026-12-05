# CodeLogic.NetUtils

[![NuGet](https://img.shields.io/nuget/v/CodeLogic.NetUtils)](https://www.nuget.org/packages/CodeLogic.NetUtils)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/LICENSE)

> DNSBL blacklist checking and MaxMind GeoIP geolocation for [CodeLogic 5](https://github.com/zyntal-com/CodeLogic) — screen abusive IPs and locate visitors with one library.

Bundles two network-reputation tools behind a single `NetUtilsLibrary`. The **DNSBL checker** queries multiple blacklist zones (IPv4 and IPv6, primary plus fallback) in parallel and short-circuits private/loopback addresses without a DNS query. The **GeoIP service** looks addresses up in a [MaxMind GeoLite2/GeoIP2](https://www.maxmind.com/) `.mmdb` database (City, Country, Enterprise, ASN or ISP edition) — loaded from disk or auto-downloaded with your MaxMind credentials.

## Install

```bash
dotnet add package CodeLogic.NetUtils
```

## Quick start

```csharp
using CL.NetUtils;
using CL.NetUtils.Models;
using CodeLogic.Core.Results;

await Libraries.LoadAsync<NetUtilsLibrary>();   // register before ConfigureAsync()
await CodeLogic.ConfigureAsync();
await CodeLogic.StartAsync();

var net = Libraries.Get<NetUtilsLibrary>();

// 1. Is this IP on a blacklist? (uses the zones from config.netutils.json)
Result<DnsblCheck> check = await net.Dnsbl.CheckIpAsync("203.0.113.1");
Console.WriteLine(check switch
{
    DnsblCheck { Status: DnsblCheckStatus.Blacklisted } c   => $"Listed by {c.MatchedService}",
    DnsblCheck { Status: DnsblCheckStatus.Indeterminate } c => $"Not listed by the zones that answered; unchecked: {string.Join(", ", c.FailedServices)}",
    DnsblCheck                                              => "Not blacklisted",
    ValidationError e                                       => $"Not an IP address: {e.Message}",
    Error e                                                 => $"The check did not run: {e.Code}",   // netutils.dnsbl_disabled, netutils.cancelled, ...
    null                                                    => "No result",
});

// 2. Where is this IP? Guard with HasGeoIp — GeoIP needs a MaxMind database.
if (net.HasGeoIp)
{
    Result<IpLocation> geo = await net.GeoIp.LookupIpAsync("203.0.113.1");
    Console.WriteLine(geo switch
    {
        IpLocation l  => $"{l.CityName}, {l.CountryName} ({l.CountryCode})",
        NotFoundError => "Not in the database",
        Error e       => $"Lookup failed: {e.Code}",
        null          => "No result",
    });
}
```

Local and private addresses (loopback, RFC 1918, link-local, CGNAT, documentation/reserved ranges, IPv6 link/site-local and unique-local) are returned as **not blacklisted** without any DNS query.

## Features

- **DNSBL checking** — query multiple blacklist zones per address family, concurrently or one at a time (`ParallelQueries`), with primary/fallback providers. A check where zones could not be queried is `Indeterminate`, never reported as clean.
- **Per-call overrides** — `CheckIpAsync(ip, DnsblCheckRequest)` supplies your own zones, timeout, and an async allowlist predicate (called with the canonical address, so `::ffff:1.2.3.4` and `1.2.3.4` compare equal). A check cancelled by its token fails with `netutils.cancelled`.
- **Disabled is not an exception** — with `dnsbl.enabled` (or `enabled`) off, `net.Dnsbl` is still there: `IsEnabled` is `false` and every check fails with `netutils.dnsbl_disabled` ("DNSBL checking is disabled"). `HasDnsbl` tells you up front.
- **Zone validation** — only well-formed DNS names are queried; a blank line, IP literal or other malformed zone is never sent to the resolver and is reported in `FailedServices`.
- **Private-address short-circuit** — loopback and RFC 1918 / IPv6 local ranges skip DNS and return not blacklisted.
- **IP geolocation** — country/city/coordinates/time-zone lookups (City, Enterprise), country only (Country), or autonomous system and ISP (ASN, ISP) via MaxMind GeoLite2/GeoIP2. The edition is read from the database itself.
- **Auto-download** — fetch the `.mmdb` when it is missing, using your MaxMind `AccountId` + `LicenseKey`, only from an `https` URL on a trusted host; only the `.mmdb` is extracted and it replaces the database in one rename.
- **CodeLogic results** — `CheckIpAsync` returns `Result<DnsblCheck>` and `LookupIpAsync` returns `Result<IpLocation>`; failures carry an `Error` with a `netutils.*` code from `NetUtilsErrorCodes`.
- **Localizable messages** — log lines and error messages come from `NetUtilsStrings` (localization section `netutils`).

## Results and errors

A DNSBL check that ran is a success, whatever the verdict: `DnsblCheck.Status` is `NotBlacklisted`, `Blacklisted` or
`Indeterminate` (no zone lists the address, but some zones in `FailedServices` could not be checked). A check or lookup
that could not run is an `Error`:

| Code (`NetUtilsErrorCodes`) | Kind | When |
|------|------|------|
| `netutils.invalid_ip_address` (`InvalidIpAddress`) | `ValidationError` | The text is not an IP address (check or lookup). |
| `netutils.dnsbl_disabled` (`DnsblDisabled`) | `UnavailableError` | DNSBL checking is switched off; no query was sent. |
| `netutils.cancelled` (`Cancelled`) | `UnavailableError` | The caller's token cancelled a check or a download. |
| `netutils.dnsbl_check_failed` (`DnsblCheckFailed`) | `InternalError` | Unexpected exception (e.g. a throwing allowlist); `Details` is the exception type, the rest is logged. |
| `netutils.location_not_found` (`LocationNotFound`) | `NotFoundError` | The database has no entry for the address, or an entry with no country, ASN or ISP. |
| `netutils.geoip_unavailable` (`GeoIpUnavailable`) | `UnavailableError` | The `GeoIpService` has no open database (not initialized, or disposed). |
| `netutils.geoip_lookup_failed` (`GeoIpLookupFailed`) | `InternalError` | The MaxMind reader failed; `Details` is the exception type. |
| `netutils.download_*`, `netutils.checksum_*`, `netutils.invalid_database` | various | GeoIP database download failures (see the configuration table). |

## Configuration

Auto-generated on first run as `config.netutils.json` (section `netutils`). Keys are camelCase and matched case-sensitively, so a PascalCase key is ignored and its default stays active:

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

Changes to this file are applied while the library runs (`IConfigReloadable`): DNSBL settings take effect at once,
GeoIP settings rebuild the service (downloading a database when needed) and swap it in. Read `net.Dnsbl` and
`net.GeoIp` per use rather than caching them.

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Master switch for the library. |
| `Dnsbl.Enabled` | `true` | Enable the DNSBL checker. |
| `Dnsbl.Ipv4Services` | `["zen.spamhaus.org","dnsbl.sorbs.net"]` | Primary IPv4 blacklist zones. |
| `Dnsbl.Ipv4FallbackServices` | `["b.barracudacentral.org"]` | Queried when no primary zone lists the address. |
| `Dnsbl.Ipv6Services` | `["zen.spamhaus.org","dnsbl6.sorbs.net"]` | Primary IPv6 blacklist zones. |
| `Dnsbl.Ipv6FallbackServices` | `["v6.b.barracudacentral.org"]` | IPv6 fallback zones. |
| `Dnsbl.TimeoutSeconds` | `5` | Per-zone DNS timeout; a zone that times out is reported in `FailedServices`. |
| `Dnsbl.ParallelQueries` | `true` | Query the zones of a list concurrently; `false` queries one at a time and stops at the first listing. |
| `Dnsbl.DetailedLogging` | `false` | Log each zone query. |
| `GeoIp.Enabled` | `true` | Enable the GeoIP service. |
| `GeoIp.DatabasePath` | `""` | Explicit `.mmdb` path; blank auto-resolves to `{dataDir}/geoip/{DatabaseType}.mmdb`. |
| `GeoIp.AutoUpdate` | `false` | Refresh the database on startup when credentials are set (a missing database is always downloaded; a failed refresh keeps the old one). |
| `GeoIp.AccountId` | `0` | MaxMind account id (required for download). |
| `GeoIp.LicenseKey` | `""` | MaxMind license key (secret; required for download). |
| `GeoIp.DownloadUrl` | MaxMind, `{DatabaseType}` edition | Download endpoint (`tar.gz` or `zip`); `{DatabaseType}` is replaced with `DatabaseType`. Must be `https` on a host in `TrustedDownloadHosts`, because the credentials are sent to it. |
| `GeoIp.TrustedDownloadHosts` | `["download.maxmind.com"]` | Hosts `DownloadUrl` may use (exact match). |
| `GeoIp.DatabaseType` | `GeoLite2-City` | MaxMind edition id: a City, Country, Enterprise, ASN or ISP edition (`GeoLite2-Country`, `GeoLite2-ASN`, `GeoIP2-ISP`, ...). Names the default file and fills `{DatabaseType}` in `DownloadUrl`; a download must be of the same kind. Letters, digits, `-`, `_`, `.` only. |
| `GeoIp.TimeoutSeconds` | `120` | Time allowed for a whole download: checksum, request and the entire body (GeoLite2-City is about 70 MB). Over it, `netutils.download_timeout`; the existing database stays in use. |
| `GeoIp.MaxDownloadBytes` | `536870912` (512 MB) | Limit for the archive body and again for the unpacked database (`netutils.download_too_large`). |
| `GeoIp.VerifyChecksum` | `true` | Fetch the published `.sha256` (`…download?suffix=tar.gz.sha256` on MaxMind) and refuse a download that does not match (`netutils.checksum_mismatch`). Turn off only for a mirror that publishes none. |

## Documentation

Full guide: **[CL.NetUtils documentation](https://zyntal-com.github.io/CodeLogic.Libs/libs/netutils.html)**

## Requirements

- [CodeLogic 5.0+](https://github.com/zyntal-com/CodeLogic) · .NET 11
- MaxMind.GeoIP2 6.2.0
- A MaxMind GeoLite2/GeoIP2 `.mmdb` for GeoIP (on disk, or auto-downloaded with credentials)

## License

MIT — see [LICENSE](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/LICENSE).
