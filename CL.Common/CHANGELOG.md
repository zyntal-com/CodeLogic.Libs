# CL.Common — Changelog

All notable changes to **CodeLogic.Common** are documented here. Versions follow
[Semantic Versioning](https://semver.org/).

## 5.0 dependency updates (December 2026)

- Upgrade K4os.Compression.LZ4.Streams from 1.3.8 to 1.3.10 and System.IO.Hashing from 11.0.0 to 11.0.1.

## 5.0 cache engine

### Changed

- **`MemoryCache<TKey>` and `MemoryCache` lookups take no lock.** A hit used to take the cache's one lock and update shared counters, so lookups got slower as threads were added (17 million per second on 16 threads against 24 million on one). They now scale with the cores (about 500 million per second on 16 threads, 79 million on one). The public API is unchanged. What can be noticed:
  - **Eviction order.** A full cache drops the lowest priority first, as before; within a priority it drops the oldest entries that were not read recently, instead of exactly the least recently used one. A read marks an entry; an eviction pass spares a marked entry once and clears its mark.
  - **Sliding expiration** is renewed in steps of 1/16 of the window, so an entry can expire up to that much earlier than "window after the last read".
  - **Clock.** With the default `TimeProvider.System`, lifetimes follow the system's monotonic tick count (steps of up to 16 ms, unaffected by clock changes). Any other `TimeProvider` is asked for the time as before.
  - **Statistics** read while other threads use the cache are no longer one atomic snapshot; they are exact once the cache is idle.
  - A full cache with `CompactionPercentage = 0` no longer scans every entry for expired ones on each `Set`.

## 5.0 (2026-11-10)

### Changed

- `System.IO.Hashing` 11.0.0 (was 10.0.9).

- Share log formatting/async-cleanup source helpers across libraries and split oversized source files by operation without new package dependencies.

### Security

- **`HttpHeaderHelper.GetEffectiveClientIp` no longer trusts spoofable headers.** It returned the first
  non-RFC 1918 `X-Forwarded-For` entry from any peer, so every client could choose its own address. New overload
  `GetEffectiveClientIp(remoteIp, xForwardedFor, TrustedProxies)` (and `GetEffectiveClientIpAddress`, returning
  `IPAddress?`) reads the header only when the direct peer is a trusted proxy, walks it right to left skipping
  trusted hops and returns the first untrusted address. New `TrustedProxies` type: `Parse(["10.0.0.0/8",
  "203.0.113.7"])` returns a `Result` (`web.invalid_trusted_proxy`); also `FromAddresses`, `FromNetworks`, `Union`,
  `IsTrusted` and the presets `None`, `Loopback`, `PrivateNetworks`. Every entry is parsed with the new
  `HttpHeaderHelper.TryParseIp` (ports, brackets and quotes stripped, IPv4 shorthand rejected, IPv4-mapped IPv6
  normalised); unparsable values are never returned.
- **`HttpHeaderHelper.IsPrivateIp`** now covers IPv6 (`::1`, `::`, link-local `fe80::/10`, unique-local
  `fc00::/7`), IPv4-mapped IPv6, link-local `169.254/16`, carrier-grade NAT `100.64/10`, all of `127/8` and
  `0/8`. New overload taking an `IPAddress`.
- **Decompression output cap.** `CompressionHelper.DecompressGzip` / `DecompressBrotli` / `DecompressZstandard` /
  `DecompressLz4` / `DecompressString` take an optional `maxOutputBytes` (default
  `CompressionHelper.DefaultMaxDecompressedBytes`, 100 MiB) and fail with `compression.output_limit_exceeded`
  (validation) instead of inflating a decompression bomb into memory.
- **Unbiased random generation.** `PasswordGenerator` and `IdGenerator` mapped random bytes with `byte % pool`,
  making some characters more likely than others (digits 0-5 in PINs, for example). They now use
  `RandomNumberGenerator.GetString` / `GetInt32` / `Shuffle`.
- **Password hashes are self-describing.** `Hashing.HashPassword` writes
  `$pbkdf2-sha256$v1${iterations}${salt}${hash}` and defaults to **600 000** iterations (OWASP guidance for
  PBKDF2-SHA256; was 100 000). `VerifyPassword` reads the count from the hash and still verifies legacy Base64
  salt+hash strings (using its `iterations` argument, default 100 000). New `Hashing.NeedsRehash(hash, iterations
  = 600000)` tells you when to re-hash after a successful login. New constants `DefaultPasswordIterations`,
  `LegacyPasswordIterations`, `PasswordHashPrefix`.
- `StringValidator.MatchesPattern` runs the caller's regex with a timeout (optional `matchTimeout`, default
  `StringValidator.DefaultMatchTimeout`, 1 s); a timed-out match returns `false` (ReDoS guard).
- **`HtmlHelper.Sanitize` runs in linear time**. Its tag regex was quadratic on input such as
  `<a <a <a …` or unbalanced quotes, with no timeout, so a few hundred KB of user HTML could pin a CPU core. Tags
  are now found by a single linear scan (no regex); `StripTags` uses a `NonBacktracking` regex. Output for
  well-formed input is unchanged.
- **`HttpHeaderHelper.GetPrimaryLocale` validates the tag.** It returned raw header text (anything up to the first
  `,`/`;`), which callers put into cookies, paths and culture lookups. Only BCP 47-shaped tags
  (`^[A-Za-z]{1,8}(-[A-Za-z0-9]{1,8})*$`) are considered; otherwise `HttpHeaderHelper.DefaultLocale` (`"en-US"`).
- **`Encryption` blobs are versioned and use 600 000 PBKDF2 iterations** (was 100 000). New blobs start with a
  version byte (`0x01`); `DecryptAes` / `DecryptBytes` still read the unversioned pre-5.0 layout. New constants
  `Encryption.Iterations` and `Encryption.LegacyIterations`.
- `HttpClientHelper` validates request headers (`Headers.Add`), so a value with a line break fails the call instead
  of being sent; `User-Agent`, `Authorization`, `Proxy-Authorization`, `Cookie` and `Referer` stay unvalidated, and
  content headers (`Content-Type`, `Content-Language`, …) go on the body.
- `HttpClientHelper` puts at most `MaxErrorBodyLength` (256) characters of a failed response body into
  `Error.Message`, followed by the full length, instead of the whole body.

### Fixed

- `HtmlHelper.TruncateText` threw `ArgumentOutOfRangeException` when `maxLength` was shorter than the suffix (or negative). It now truncates like `StringHelper.Truncate`: no suffix when it does not fit, an empty string for `maxLength <= 0`.
- `CronParser.GetNextOccurrence(expression, DateTime)` treated a `DateTimeKind.Local` start time as UTC, so the search started hours off. Local times are converted to UTC; unspecified ones are still read as UTC. The overload now shares the time-zone-aware search.

- `CronParser`: when both day-of-month and day-of-week are restricted (neither starts with `*`), a day matches if
  **either** matches, as in standard cron (`0 0 1 * 1` = the 1st and every Monday). It used to require both.
- `CronParser.GetNextOccurrence` fails at once with a validation error when a field can never match (`99 * * * *`,
  `0 0 0 * *`, `0 0 * 13 *`) instead of scanning a year minute by minute and returning an internal error.
- `UrlHelper.ParseQuery` decodes `+` as a space (form encoding) and ignores a `#fragment`; `UrlHelper.Combine`
  treats a null argument as empty instead of throwing.
- `IdGenerator.RandomHex` throws `ArgumentOutOfRangeException` for a zero or negative length, like the other
  generators (it returned `""` or threw from a slice).
- `HttpHeaderHelper.IsBot` / `IsMobile` and `StringValidator` use source-generated regexes (`[GeneratedRegex]`).
- `ConfigureAwait(false)` on the awaits of `HttpClientHelper`, `FileSystem`, `JsonHelper`, `NetworkUtils`;
  `CommonLibrary` lifecycle methods no longer use `async`.
- `StringHelper.Truncate` no longer throws when `maxLength` is smaller than the suffix; the result never exceeds
  `maxLength` (clipped without the suffix when it does not fit; empty for `maxLength <= 0`).
- `DateTimeHelper.NextBusinessDay`: the XML doc claimed it returns the same day for a business day; the method
  (and the docs site) always returned the first Monday-Friday strictly after the date. The doc now says so; the
  behaviour is unchanged.

- `FastHash.XxHash128` is about 10x faster (~70 ns instead of ~700 ns per call on .NET 11): `XxHash128.HashToUInt128` has a large fixed cost, so the hash is now computed into bytes and read back. The values are unchanged.
- `StringHelper` (`ToSlug`, `ToPascalCase`, `ToSnakeCase`, `ToKebabCase`, `StripHtml`, `WordCount`, `ExtractNumbers`) uses source-generated regexes (`[GeneratedRegex]`) instead of looking each pattern up in the static `Regex` cache and running it through the interpreter on every call. Output is unchanged.

### Documentation

- The docs' API tables now use the real parameter names (`DecryptAes(cipherText, …)`, `JsonHelper.Serialize(obj, …)`,
  `DecompressString(compressed, …)`, `DateTimeHelper.ToIso8601(dt)`, `AssemblyHelper.GetName(obj)`, …) and list the error codes
  of JSON, conversion, compression, HTTP, networking, file and scheduling failures.
- Corrected: `AssemblyHelper.GetFileMetadata` loads the assembly; `CronParser.GetNextOccurrence(expression, from)`
  returns the next minute strictly after `from`; `JsonHelper.Merge` is a shallow, top-level merge. The
  `TypeConverter.TryConvert` example used `out long?`, which does not compile.
- The `HtmlHelper` table is whole again (a paragraph had split it), and the ping example matches the union with
  `switch`. The README's relative link to the guide, which is broken on nuget.org, is removed.
- XML docs: `IdGenerator.NewGuid` returns a lowercase GUID, `DateTimeHelper.ToRelativeString` says "a day ago"
  (never "yesterday"), and `TypeConverter.Convert` supports what `Convert.ChangeType` handles (no enums or
  `TypeConverter` types).

### Breaking

- **Library ID is `CL.Common`** (was `cl.common`), like every other library. Its folder is `Libraries/CL.Common` on every file system; CodeLogic 5 renames an existing `CL.common` folder on case-sensitive file systems. Code that looked the library up by its old ID with an ordinal comparison must use the new one.

- **`HttpClientHelper` errors follow the HTTP status.** A non-success response used to be an `InternalError` with code `internal` whatever the status. Now the code is `http.{status}` (`HttpClientHelper.StatusErrorCode`) and the kind follows the status: 400/422 `ValidationError`, 401/403 `UnauthorizedError`, 404/410 `NotFoundError`, 409/412 `ConflictError`, 408/504 `TimeoutError`, 429/502/503 `UnavailableError`, anything else `InternalError`. A request without a response is a `TimeoutError` (`connection.timeout`), an `UnavailableError` (`connection.failed`) for transport failures, or a `ValidationError` (`invalid_argument`) for an invalid URL or header. Code that checked `Error.Code == "internal"` must switch on the kind or the new codes.

- **`HttpHeaderHelper.GetEffectiveClientIp(remoteIp, xForwardedFor)` behaviour change.** It now behaves like the
  new overload with `TrustedProxies.PrivateNetworks`: the header is honoured only when the direct peer is a
  loopback/private/link-local address; a public peer is returned as is. If your reverse proxy has a public
  address, pass it explicitly: `GetEffectiveClientIp(remote, xff, TrustedProxies.Parse([...]).ValueOrThrow())`.
  The result is always a normalised address (`::ffff:1.2.3.4` becomes `1.2.3.4`, ports stripped) or `"0.0.0.0"`
  when the remote address is missing or unparsable (it used to echo the raw string).
- **`Hashing.HashPassword` output format changed** (see Security). Hashes from 4.x still verify; code that
  parsed the old Base64 layout itself, or verifies with another stack, must handle the new format.
- **`Encryption` output format changed**: new blobs carry a version byte and use 600 000 iterations. 5.0 decrypts
  both formats; 4.x cannot decrypt blobs written by 5.0. `DecryptAes` throws `CryptographicException` (not
  `FormatException`) for invalid Base64, as its documentation said.
- **`ICache<TKey>.Set` / `MemoryCache.Set` return `bool`**: `false` when the entry is larger than `SizeLimit` and was
  not stored (it used to be dropped silently). Source compatible for callers; custom `ICache` implementations
  must change their signature.
- `HttpHeaderHelper.GetPrimaryLocale` returns `"en-US"` for headers whose preferred entry is not a well-formed
  language tag (including `*`) instead of echoing it.
- `CompressionHelper.Decompress*` reject output above 100 MiB by default; pass `maxOutputBytes` for larger
  payloads. The new optional parameters are source compatible but change the method signatures (recompile).

- Targets **.NET 11** (`net11.0`) and requires **CodeLogic 5.0** (`[5.0.0, 6.0.0)`). On .NET 10, stay on
  4.9.x. CodeLogic 5 makes `Result<T>` / `Result` C# 15 unions and `Error` a closed record with
  kind subtypes (`NotFoundError`, `ValidationError`, ...). Results can now be matched
  exhaustively with `switch`.
- `NetworkPing.PingAsync` returns `Result<PingResponse>` instead of `Result<PingResult>`. The old
  `PingResult(bool Success, long RoundTripMs, string Host)` reported "no reply" as a *successful* result
  with `Success = false`; now success always means the host replied, and
  `PingResponse(string Host, string Address, long RoundTripMs)` adds the answering address. No reply is a
  failure: `TimeoutError` `networking.ping_timeout`, `UnavailableError` `networking.ping_unreachable`
  (unreachable host/network or unresolvable name; `Details` carries the `IPStatus`), otherwise
  `InternalError` `networking.ping_failed`.
- **Imaging moved to the new `CodeLogic.Imaging` package.** `CL.Common.Imaging.CLU_Imaging`,
  `ImageProcessOptions`, `ProcessedImage` and `ImageFormat` are gone from CL.Common, and so is the SkiaSharp
  dependency. See `MIGRATION.md` in CodeLogic.Imaging for the old → new mapping.
- **Newtonsoft.Json dependency removed** (nothing used it; `JsonHelper` is System.Text.Json).
- **`ICache` / `MemoryCache` replaced.** The Task-based `ICache` (`SetAsync`/`GetAsync`/`ExistsAsync`/
  `RemoveAsync`/`RemoveByPrefixAsync`/`ClearAsync`/`GetCountAsync`) and `MemoryCache(TimeSpan? cleanupInterval)`
  are gone. Use `ICache<TKey>` / `MemoryCache<TKey>` or the string-keyed `ICache` / `MemoryCache`:
  `SetAsync(k, v, ttl)` → `Set(k, v, new CacheEntryOptions { AbsoluteExpiration = ttl })`;
  `GetAsync<T>(k)` → `TryGet<T>(k, out var v)`; `ExistsAsync(k)` → `TryGet<object>(k, out _)`;
  `RemoveAsync` → `Remove`; `RemoveByPrefixAsync` → `RemoveByPrefix`; `ClearAsync` → `Clear`;
  `GetCountAsync()` → `GetStatistics().Count`. The cleanup interval is `MemoryCacheOptions.ExpirationScanInterval`.
- **Trimming annotations.** The reflection-based `JsonHelper` and `HttpClientHelper` overloads are marked
  `[RequiresUnreferencedCode]` / `[RequiresDynamicCode]`; `ReflectionHelper` name-based member access,
  `AssemblyHelper.LoadFrom` / `GetFileMetadata` / `GetImplementors` / `GetTypesWithAttribute` are
  `[RequiresUnreferencedCode]`. Trimmed and Native AOT apps now get analyzer warnings where they call them.
  `ReflectionHelper.CreateInstance<T>` / `CreateInstance(Type, …)` / `ToDictionary<T>` /
  `HasDefaultConstructor(Type)` gained `[DynamicallyAccessedMembers]` on their type parameter.
- `AssemblyHelper.GetFileMetadata` reports `Location` as the full path of the file passed in (single-file safe).

### Added

- **Trim- and Native-AOT-compatible** (`IsAotCompatible`): the package builds with no trimming, AOT or single-file
  analyzer warnings.
- `JsonHelper.Serialize` / `Deserialize` / `SerializeToFile` / `DeserializeFromFile` overloads taking a
  source-generated `JsonTypeInfo<T>` (and `Serialize` / `Deserialize` taking a `JsonSerializerContext`); the file
  overloads stream and accept a `CancellationToken`. `HttpClientHelper.GetJsonAsync` / `PostJsonAsync` /
  `PutJsonAsync` gain `JsonTypeInfo<T>` overloads.
- **`CL.Common.Resilience`**: `RetryPolicy` (`RetryOptions`, `BackoffKind` Constant/Linear/Exponential/
  DecorrelatedJitter, jitter from an injectable `Random`, `Retrying` event, `GetDelay`) and `CircuitBreaker`
  (`CircuitBreakerOptions` with consecutive-failure or failure-ratio trigger, half-open trial limit, `StateChanged`,
  allocation-free `TryAcquire` / `CircuitLease`, `Isolate` / `Reset`). Errors: `resilience.circuit_open`,
  `resilience.retries_exhausted` (last error as `InnerError`), `resilience.cancelled`,
  `resilience.unhandled_exception`. Both take an optional `TimeProvider`.
- **`CL.Common.Scheduling.JobScheduler`**: `JobSchedule.Interval` / `Cron` (with time zone) / `Once` (a C# 15
  closed hierarchy), `JobOptions` (overlap, timeout, jitter), max concurrency, pause/resume, `TriggerAsync`,
  `JobCompleted`, `Jobs` snapshot, drain-then-cancel `StopAsync`. A throwing job becomes the run's error
  (`scheduling.job_failed`). Timers come from the `TimeProvider`.
- **`CL.Common.Caching` v2**: `ICache<TKey>`, `MemoryCache<TKey>` and string-keyed `ICache` / `MemoryCache` with
  absolute/sliding expiration, tags (reverse index), `SizeLimit` / `MaxEntries` with priority-aware approximate-LRU
  compaction, stampede-protected `GetOrCreateAsync`, `RemoveByPrefix`, span-key `TryGet`, `CacheStatistics`.
- **`CL.Common.Hashing.FastHash` / `FastHasher`**: XXH3 (64-bit) and XXH128 hashing of bytes and text (no
  allocation), `ToHex`, incremental hasher. Adds the `System.IO.Hashing` dependency.
- **`CL.Common.Threading.AsyncKeyedLock<TKey>`**: async per-key lock with pooled, ref-counted entries.
- `CronParser.GetNextOccurrence(expression, DateTimeOffset from, TimeZoneInfo? timeZone)`: next occurrence with the
  fields evaluated in a time zone.
- `CommonErrors`: the stable error codes of the resilience and scheduling modules.

- `CompressionHelper.CompressZstandard` / `DecompressZstandard` → `Result<byte[]>`: Zstandard via the
  .NET 11 built-in `System.IO.Compression.ZstandardStream` (no extra package). Same shape and error
  handling as the Brotli pair; failures are `compression.zstandard_compress_failed` /
  `compression.zstandard_decompress_failed`.

## 2026-10-27 (4.9.104)

### Added

- `CLU_Imaging.ProcessImage(stream, ImageProcessOptions?)` → `Result<ProcessedImage>` for user uploads:
  checks the pixel count from the header **before** decoding (`MaxPixels`, default
  `CLU_Imaging.DefaultMaxPixels` = 40 megapixels; `imaging.too_large`), turns photos upright from their EXIF
  orientation (`ApplyOrientation`), scales down (never up) into `MaxWidth` × `MaxHeight`, and encodes to
  `Format` (default WebP) at `Quality` (default 85). Re-encoding drops metadata such as GPS positions.
  `ProcessedImage` carries the bytes, the final width and height, and the format.
- `CLU_Imaging.FitWithin(width, height, maxWidth, maxHeight)`: the scaled-down size for a box.
- `ResizeImage(stream, targetWidth, targetHeight, allowCrop, format, quality = 90)`: resize to another
  format than PNG.

### Fixed

- **Decompression bombs.** `ConvertImage` and `ResizeImage` decoded any image, so a small PNG claiming
  50,000 × 50,000 pixels allocated about 10 GB. They now refuse images over `DefaultMaxPixels` with
  `imaging.too_large`; `ProcessImage` makes the limit configurable.
- **Sideways phone photos.** `ConvertImage` and `ResizeImage` ignored the EXIF orientation, so portrait
  photos came out rotated. They now turn the image upright first.
- **`ResizeImage(..., allowCrop: false)` stretched the image** to exactly the target size instead of
  keeping the aspect ratio as documented; it now fits inside the target. The file overload's
  `maintainAspectRatio: true` (which maps to it) is fixed with it, and its doc for `false` now says what it
  does: scale to cover and crop.
- **Crop edges.** The cover-and-crop path truncated the scaled size and could leave a transparent row or
  column; it now rounds up. Resizing uses Mitchell cubic sampling instead of nearest-neighbour.
- `IsValidSize`, `IsValidAspectRatio` and `GetImageDimensions` read only the header instead of decoding the
  whole image (fast, and safe for huge images). Their `catch` no longer swallows `OutOfMemoryException`.

### Upgrade notes

- Images over 40 megapixels now fail `ConvertImage`/`ResizeImage` with `imaging.too_large`. Use
  `ProcessImage` with a larger `MaxPixels` if you need them.
- Output is upright: an EXIF-rotated photo comes out with width and height swapped compared to before.
- `ResizeImage(stream, w, h, allowCrop: false)` (and the file overload with `maintainAspectRatio: true`) may
  return an image smaller than `w` × `h` on one side.
- `GetImageDimensions` reports the stored size (before EXIF orientation), as it did before.

## 2026-10-27

### Security

- `HtmlHelper.Sanitize` is now an allowlist sanitizer. It used to remove only `<script>`/`<style>`
  blocks and double-quoted `on*="…"` attributes, so unquoted or single-quoted handlers
  (`<img src=x onerror=alert(1)>`), `javascript:` links, `<iframe>`, `<object>`, `<svg>`, `<form>` and
  inline styles got through. It now rebuilds the markup: the formatting elements in the new
  `SanitizeAllowedTags` (p, br, b, strong, i, em, lists, headings, blockquote, code, …) without
  attributes, links with an `href` only when it is http, https, mailto or relative (plus
  `rel="nofollow noopener noreferrer"`); script, style, iframe, object, svg and similar elements are
  removed with their content, other tags are removed and their text kept.

### Upgrade notes

- Output changes: attributes (`class`, `style`, `title`, `src`), images, tables and embeds are no longer
  kept. For rich text that needs them, use a full allowlist sanitizer such as CL.WebLogic's
  `WebHtmlSanitizer`.

## 2026-10-24

### Changed

- Requires **CodeLogic 4.9+**. The official libraries move to the 4.9 line together with the framework,
  whose live config changes the stateful libraries now use. No API changes in this library.

## 2026-09-12

### Changed

- Unified the version line with the CodeLogic framework on **4.8.x**. Every official
  library and the framework now share one `major.minor`, so a given `4.8.<patch>`
  means the same generation across all packages.
- `version.txt` moved from `4.6` to `4.8`. The patch component remains the CI run
  number, composed at pack time; `AssemblyVersion` stays pinned at `Major.Minor.0.0`
  (now `4.8.0.0`) so every patch in the line loads interchangeably.

## 2026-06-20

### Documentation

- Full rewrite of the README and docs to house style. The README is now concise
  Markdown-only (renders on both GitHub and NuGet): install, quick start showing the
  static helpers and the optional `CommonLibrary` load, a grouped feature list, and a
  link to the docs site. Notes that `CL.Common` is stateless and needs no configuration.
- Expanded the documentation site into a three-page set under `docs/libs/common/`:
  an **Overview** (toolkit map, how static helpers are organized by namespace, the full
  catalog table, health check), **Security & Data** (`Encryption`, `Hashing`,
  `IdGenerator`, `PasswordGenerator`/`PasswordStrength`, `JsonHelper`, `TypeConverter`,
  `CompressionHelper`), and **Utilities** (`StringHelper`/`StringValidator`,
  `DateTimeHelper`, the web helpers, the networking set, `CronParser`, `CLU_Imaging`,
  `ICache`/`MemoryCache`, `FileSystem`, and the reflection helpers). Each page documents
  per-member return types accurately — plain values vs. `Result`/`Result<T>`. No API changes.

## [4.5.2] — 2026-06-20

### Documentation

- Documented the full public surface of the toolkit in the README. Previously only
  imaging, hashing, caching, file handling, compression, and networking were listed;
  the README now also covers **Security** (`Encryption` AES-256-GCM and the `Hashing`
  PBKDF2/HMAC helpers), **Generators** (`IdGenerator`, `PasswordGenerator`),
  **Data** (`JsonHelper`), **Conversion** (`TypeConverter`), **Parser** (`CronParser`),
  **Time** (`DateTimeHelper`), **Strings** (`StringHelper`, `StringValidator`),
  **Web** (`UrlHelper`, `HtmlHelper`, `HttpClientHelper`, `HttpHeaderHelper`),
  the full **Networking** set (`NetworkPing`, `NetworkDns`, `SubnetCalculator`,
  `TraceRoute`), and **Reflection** (`AssemblyHelper`, `ReflectionHelper`).
- Corrected the Quick Start hashing example: the helper is `Hashing.Sha256(...)`
  (no `CLU_Hashing.SHA256` type exists), and clarified that GZip, Brotli, and LZ4
  are all available from `CompressionHelper`. No API changes.

## [4.5.0] — 2026-05-24

### Changed

- **Unified versioning.** All CodeLogic.Libs now share a single version line
  controlled by `version.txt` in the repo root. This is a version alignment
  release — no functional changes to this library.
## [4.0.4] — 2026-04-16

### Changed

- README + manifest refresh across every CodeLogic library for the v4
  baseline. No functional changes vs 4.0.3.
- `LibraryManifest.Version` now reads from the assembly's `AssemblyVersion`
  attribute at runtime instead of a hard-coded string.

## [4.0.2] — 2026-04-09

### Changed

- Aligned with the v4 baseline across all libraries.

## [4.0.0] — 2026-04-09

Major rewrite — republished as v4.0.0 to reset the version line under the
unified v4 baseline. All public APIs refreshed.

### Notes

- Bundles cross-platform native assets transitively for libraries that need
  them (e.g. SkiaSharp for image handling).
- Earlier history is retained in the
  [git log](https://github.com/zyntal-com/CodeLogic.Libs/commits/main/CL.Common).
