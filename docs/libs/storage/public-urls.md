# Public Object URLs

> URLs for objects served by a CDN or by your own host, with short-lived signed tokens so hotlinks
> expire, and a check of those tokens at the Cloudflare edge, in a Worker, or in your own host.

A connection with a `PublicUrl` section builds the address an object has on a public host, such as an
R2 bucket on a custom domain. Paths you choose carry a token that expires; others, such as theme
assets, stay plain. The same settings verify a request, so the host that serves the bytes (Cloudflare,
a Worker, or your own server) refuses an expired or altered URL.

This is separate from `CreateSignedUrlAsync` (S3 presigned URLs, see
[Files & Attributes](files.md#metadata-tags-versions-and-signed-urls)), which is unchanged: a presigned
URL goes to the bucket's API endpoint, while a public URL goes to your public host and its cache.

## Settings

Every connection type has a `PublicUrl` section, local folders included.

| Setting | Default | Meaning |
|---|---|---|
| `BaseUrl` | none | The public address of the connection's objects. Empty turns public URLs off. |
| `AppendMountPrefix` | `Auto` | Whether the connection's `Prefix` (S3, Azure, GCS, Swift) or `Root` (FTP, SFTP, WebDAV) goes after `BaseUrl`. `Auto` adds the prefix of an object store unless `BaseUrl` already ends with it, and never adds a server path. `Always` and `Never` force it. A local folder has none. |
| `RequireHttps` | `true` | `BaseUrl` must be `https://`. Set `false` for a development host. |
| `Signing.Scheme` | `None` | `None`, `CloudflareHmac` (the format of Cloudflare's WAF function) or `Hmac` (the library's own format, with signed extras). |
| `Signing.Keys` | `[]` | `{ "keyId", "secret" }` entries. The first key signs; every key verifies. Secrets are at least 32 bytes. |
| `Signing.WindowSeconds` | `3600` | Every URL signed within one window is identical, so caches and browsers reuse it. |
| `Signing.LifetimeSeconds` | `7200` | How long a URL works, counted from the start of its window. At least `WindowSeconds + 300`, at most seven days. |
| `Signing.ClockSkewSeconds` | `60` | Tolerance for clocks that disagree, 0 to 900. |
| `Signing.ParameterName` | `verify` | The token's query parameter: 1 to 32 letters, digits, `-` or `_`. |
| `Signing.SignedPrefixes` | `[]` | Connection-relative folders that are signed. Empty signs everything. |
| `Signing.ExemptPrefixes` | `[]` | Folders inside the signed ones that stay plain. |

Validation errors read like `PublicUrl.Signing.Keys[0] ('k1'): Secret must be at least 32 bytes`. They
never contain a secret, and neither does `ToString()`, the connection diagnostics, the connection test
report, the settings schema (secrets are masked) or a log line.

### Example: a media connection and a theme connection on one host

`config.storage.s3.json`, for an R2 bucket on the custom domain `r3.example.com`, where member media
sits under `uploads/` and theme assets under `theme/v2/`:

```json
{
  "connections": {
    "Media": {
      "bucket": "media",
      "prefix": "uploads",
      "serviceUrl": "https://<account-id>.r2.cloudflarestorage.com",
      "region": "auto",
      "authenticationMode": "staticCredentials",
      "accessKey": "<access key>",
      "secretKey": "<secret key>",
      "publicUrl": {
        "baseUrl": "https://r3.example.com",
        "signing": {
          "scheme": "cloudflareHmac",
          "windowSeconds": 21600,
          "lifetimeSeconds": 43200,
          "keys": [ { "keyId": "k1", "secret": "<at least 32 random bytes>" } ]
        }
      }
    },
    "Theme": {
      "bucket": "media",
      "prefix": "theme/v2",
      "serviceUrl": "https://<account-id>.r2.cloudflarestorage.com",
      "region": "auto",
      "authenticationMode": "staticCredentials",
      "accessKey": "<access key>",
      "secretKey": "<secret key>",
      "publicUrl": { "baseUrl": "https://r3.example.com" }
    }
  }
}
```

`Media` URLs are `https://r3.example.com/uploads/m/<id>.webp?verify=<ts>-<mac>`; `Theme` URLs are plain
`https://r3.example.com/theme/v2/css/site.css`. Had `baseUrl` been `https://r3.example.com/uploads`,
`Auto` would not add `uploads` again.

Generate a secret with `openssl rand -base64 48` (or `RandomNumberGenerator.GetBytes(48)` as base64). A
secret may arrive only through a CodeLogic runtime override, for example from an environment variable:
the override is applied before validation and is never written back to the file.

```csharp
libraryManager.OverrideConfig<S3StorageConfig>("CL.Storage", "storage.s3", config =>
    config.Connections["Media"].PublicUrl.Signing.Keys =
    [
        new StorageUrlSigningKeyConfig { KeyId = "k1", Secret = Environment.GetEnvironmentVariable("MEDIA_URL_KEY")! }
    ]);
```

A live configuration change (a new key, base URL or prefix list) applies to the next URL without
reconnecting: the connection's backend is not replaced for a `PublicUrl`-only change.

## Getting URLs

```csharp
IStoragePublicUrlService media = storage.GetPublicUrls("Media");

Result<StoragePublicUrl> url = media.GetPublicUrl("m/0b3c2a1e.webp");
// url.Value.Url       https://r3.example.com/uploads/m/0b3c2a1e.webp?verify=1798761600-…
// url.Value.IsSigned  true;  KeyId "k1";  ExpiresAt 2027-01-01T12:00:00Z

IReadOnlyList<Result<StoragePublicUrl>> urls = media.GetPublicUrls(paths); // one clock reading, in order
Result<string> canonical = media.GetCanonicalUrl("m/0b3c2a1e.webp");      // never signed: purges, logs
StoragePublicUrlInfo info = media.GetPublicUrlInfo().Value!;              // root, host, key IDs, no secrets
```

The same methods are extensions on `IStorageService` (`storage.GetStorage("Media").GetPublicUrl(...)`,
`VerifyPublicUrl`), so code that holds a connection does not need the library. A connection without
`BaseUrl` returns `storage.unsupported`; an invalid path returns `storage.invalid_path`.

Signing is cheap: one `HMACSHA256.HashData` call over a stack buffer per URL, with no key objects.

### How the timestamp is chosen

`ts = floor(now / Window) × Window`, and the URL expires at `ts + Lifetime`. Every page rendered within
one window gets the same URL, so the CDN and the browser cache keep working. A URL handed out at the very
end of a window has `Lifetime − Window` left, which is why `Lifetime` must exceed `Window` by at least
five minutes. With a 6-hour window and a 12-hour lifetime, every URL works for 6 to 12 hours.

## The schemes

### CloudflareHmac

`<path>?verify=<ts>-<mac>`, exactly what Cloudflare's `is_timed_hmac_valid_v0` checks:

- `mac` = HMAC-SHA256(secret, `<path><ts>`), URL-safe base64 without padding (43 characters); `ts` is
  10-digit Unix seconds.
- `<path>` is the URL path as sent: each segment is percent-encoded **once**, with the RFC 3986
  unreserved characters (`A–Z a–z 0–9 - . _ ~`) left as they are and every other UTF-8 byte written as
  uppercase `%XX`. A space is `%20`, `é` is `%C3%A9`, `+` is `%2B`, `%` is `%25`. This form is unchanged by
  Cloudflare's URL normalization, so the edge checks the same bytes the library signed.
- Paths an edge could rewrite are refused when signing: empty segments (`a//b`), `.` and `..`,
  backslashes, control characters, and anything the storage path rules reject.
- The key ID is not in the URL; the verifier tries each key.

### Hmac (native, version 1)

`<path>?exp=<unix>&kid=<id>[&scope=<n>][&dl=<name>][&disp=inline|attachment][&ip=1]&verify=v1.<mac>`

- `mac` = HMAC-SHA256(secret, `"CLS-HMAC-v1\n" + signedPath + "\n" + <the query before verify> + "\n" + <client address or "">`).
- Signed extras, set with `StoragePublicUrlOptions`:
  - `DownloadName` / `Disposition`: the verifier hands back `GetContentDisposition()` to send.
  - `ScopePath`: one token for every object below a folder (HLS segments, for example); `signedPath`
    is then the folder's URL path with a trailing `/`.
  - `ClientAddress`: binds the token to one IP address. Off unless you pass one; mobile clients change
    addresses, so use it only for short-lived downloads.
- The Cloudflare WAF function cannot check this format; use the Worker or your own host.

### S3Query (checked by the S3 server itself)

A standard S3 query-signed GET URL (AWS Signature Version 4, as AWS documents for presigned URLs), which the S3-compatible
server checks itself: AWS S3, SeaweedFS, MinIO, Garage. You need no verifier, Worker or WAF rule, only a base URL that
reaches the server with the `Host` header the URL was signed for (directly, or through a proxy or tunnel that keeps it),
and a URL path that is the server's path-style object path, `/<bucket>/<key>`.

```json
"PublicUrl": {
  "BaseUrl": "https://cdn.example.com/users",
  "Signing": {
    "Scheme": "S3Query",
    "Keys": [ { "KeyId": "<access key id>", "Secret": "<secret access key>" } ],
    "Region": "us-east-1",
    "WindowSeconds": 3600,
    "LifetimeSeconds": 7200,
    "ParameterName": "session"
  }
}
```

The details:

- **Keys:** a key is an S3 access key. Give it read access to the bucket only: anyone who sees a URL sees the key ID,
  and a URL can be used for exactly the object and method it was signed for.
- **Windows:** the signing time is the start of the window, so every URL for an object is identical within a window and
  caches keep hitting. The server accepts it until `X-Amz-Date + X-Amz-Expires` (the lifetime).
- **Bindings:** `StoragePublicUrlOptions.Binding` adds an opaque value, such as a hash of the visitor's session, as the
  `ParameterName` parameter. Signature Version 4 signs every query parameter, so the server refuses the URL when the
  value is changed or removed. Every session then gets its own URLs. That is no access check: anyone holding a URL can
  use it until it expires. It does keep one visitor's URLs out of a shared cache.
- **Methods:** a GET URL is refused for HEAD, as in AWS.
- **R2:** Cloudflare R2 checks these URLs on its S3 API host only, not on a custom domain.
- **Caching:** for private objects, store them with `Cache-Control: private` so a CDN in front does not keep a copy past
  the URL's life.

`Verify` checks these URLs too (the same canonical request), for tests and for hosts that serve the files themselves.

## Verifying a request

`Verify(pathAndQuery, now?, clientAddress?)` returns a closed result:

| Result | Meaning | Serve? |
|---|---|---|
| `Valid(KeyId, ExpiresAt, Path)` | The token is good. `Path` is the storage path to serve. | yes |
| `NotRequired(Path)` | The path is not signed (theme assets, exempt folders). | yes |
| `Missing(Path)` | A signed path without a token. | no (403) |
| `Malformed(Reason)` | Not a URL of this connection, or a broken token. | no (400/404) |
| `Expired(ExpiresAt)` / `NotYetValid(ValidFrom)` | Outside its lifetime, with skew. | no (403) |
| `BadSignature` / `UnknownKey(KeyId)` | Altered, or signed with a key no longer listed. | no (403) |

The MAC is compared with `CryptographicOperations.FixedTimeEquals`, before the times are looked at.
`IsAllowed` is true for `Valid` and `NotRequired`. Pass the **raw** request target, percent-encoding
intact: in ASP.NET Core that is `IHttpRequestFeature.RawTarget`, not `Request.Path`, which is decoded.

### In your own host (local storage)

A host that serves files from a local connection checks the request before it opens the file. The
library has no ASP.NET dependency; this is the whole integration:

```csharp
app.MapGet("/media/{**path}", async (HttpContext http, StorageLibrary storage) =>
{
    var target = http.Features.Get<IHttpRequestFeature>()!.RawTarget;
    var check = storage.GetPublicUrls("Media").Verify(target, clientAddress: http.Connection.RemoteIpAddress);
    switch (check)
    {
        case StoragePublicUrlVerification.Valid valid:
            if (valid.GetContentDisposition() is { } disposition)
                http.Response.Headers.ContentDisposition = disposition;
            return await Serve(valid.Path);
        case StoragePublicUrlVerification.NotRequired open:
            return await Serve(open.Path);
        case StoragePublicUrlVerification.Malformed:
            return Results.NotFound();
        default:
            return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    async Task<IResult> Serve(string path) =>
        await storage.GetStorage("Media").DownloadAsync(path) is { IsSuccess: true } file
            ? Results.Stream(file.Value!)
            : Results.NotFound();
});
```

Here `BaseUrl` is `https://example.com/media`. Serve `valid.Path`, never a path of your own built from the
request: it is the decoded, checked storage path the token covers.

## Cloudflare: checking tokens at the edge

### The WAF rule (Pro plan and up)

Build the rule from the connection, so the prefix, the TTL and the separator always match its settings:

```csharp
var rules = StorageCloudflareRules.Build(storage.GetPublicUrls("Media")).Value!;
Console.WriteLine(rules.WafExpression);
```

For the example above:

```text
(http.host eq "r3.example.com" and starts_with(http.request.uri.path, "/uploads/") and not is_timed_hmac_valid_v0("{{secret:k1}}", http.request.uri, 43200, http.request.timestamp.sec, 8, "s"))
```

- Each key appears as `{{secret:<keyId>}}`. Replace it with the secret when you paste the rule into
  **Security → WAF → Custom rules** (action **Block**), or pass `IncludeSecrets = true` to get it filled
  in, and treat the output as a secret then. `WafRuleJson` is the same rule as a Rulesets API body
  (phase `http_request_firewall_custom`).
- `43200` is the connection's lifetime, `8` is the length of `?verify=`, `"s"` means URL-safe base64
  without padding.
- `SignedPrefixes` become one `starts_with` per prefix, and `ExemptPrefixes` become `not starts_with`.
- `ProtectWholeHost = true` checks every path on the host except `PublicPathPrefixes` (for example
  `["/theme/v2/"]`). It is the stricter choice: a path spelled so that it misses a prefix is blocked
  rather than served.
- Keep **Rules → Settings → Normalize incoming URLs** on (the default). A prefix rule compares the
  normalized path, so `/%75ploads/` is checked as `/uploads/`.

### The Cache Rule

`rules.CacheRuleExpression` is the same host and prefix condition. Under **Caching → Cache Rules**:

- **Cache eligibility:** eligible for cache.
- **Cache key → Query string → Ignore query string**, where your plan offers it, so every token for an
  object shares one cache entry. Otherwise leave the query string in the key: all URLs in one window are
  identical, so the cache still hits once per object per window.
- **Edge TTL** as long as objects never change in place.

The WAF runs before the cache, so a cached object is still served only with a valid token.

### Turn off direct access

In the R2 bucket's settings, turn off the **r2.dev** public URL. Otherwise anyone can fetch
`https://pub-<id>.r2.dev/uploads/...` without a token. Only the custom domain, behind the WAF rule, should
serve the bucket.

### Roll out on a test prefix first

1. Upload a test object to a folder no page uses, such as `uploads/_signing-test/probe.txt`.
2. Add a temporary rule like the one above, with `starts_with(http.request.uri.path, "/uploads/_signing-test/")`.
3. Check the three cases with `curl -I`:
   - the URL from `GetPublicUrl("_signing-test/probe.txt")` returns **200**;
   - the same URL without `?verify=…` returns **403**;
   - the URL with one character of the MAC changed returns **403**.

   The 200 confirms that Cloudflare computes HMAC-SHA256 over `<path><ts>`, as the library does.
   Cloudflare's reference does not name the hash, and its example MACs do not reproduce, so confirm this
   on your zone.
4. Widen the rule to the real prefix and delete the temporary one.

### Rotating keys

The edge must accept a new key before the application signs with it:

1. Add the new key **second** in `Signing.Keys` (`[k1, k2]`): the application still signs with `k1` and
   accepts both. Rebuild the WAF rule; it now blocks only when **neither** key validates
   (`… and not is_timed_hmac_valid_v0(k1 …) and not is_timed_hmac_valid_v0(k2 …)`). Or keep the rules
   separate and OR their conditions: block when `(path matches) and not (valid k1 or valid k2)`.
2. Move the new key **first** (`[k2, k1]`): new URLs use `k2`, old URLs still pass.
3. After one `Lifetime` plus skew, remove `k1` from the settings and the rule.

Configuration changes apply live; no restart is needed.

### Free plan: the Worker alternative

`is_timed_hmac_valid_v0` needs the Pro plan or higher. On the Free plan, put the sample Worker in
[`samples/Storage.PublicUrls.Worker`](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/samples/Storage.PublicUrls.Worker)
on the host. It checks both schemes, reads objects from an R2 binding, fails closed, and caches each
object under its URL without the query string. The bucket then needs no public access at all. The sample
is not in the NuGet package; `check-vectors.mjs` checks it against the library's test vectors with Node.

## Caveats

- **Cached HTML:** a page holds URLs that expire. A page signed at the end of a window keeps them for
  `Lifetime − Window`, so an output cache or CDN cache of HTML must expire within that. With a 6-hour
  window and a 12-hour lifetime, that is one window (6 hours).
- **Tabs left open:** images that load lazily, or a page kept open past the lifetime, fail with 403.
  Reload the URLs from the server (for example, refetch them when the page becomes visible again), or
  choose a longer lifetime.
- **og:image, e-mail and other long-lived links:** don't put a signed URL there. Use a stable URL on your
  site, such as `/m/{id}`, that answers with a redirect (302, short or no caching) to a fresh signed URL.
- **Lifetime ≥ Window + 5 minutes** is enforced; a bigger margin gives slow clients more time.
- **Host names:** the rule compares `http.host` with the host of `BaseUrl` in lowercase. Cloudflare does
  not document whether `http.host` is lowercased; browsers send it lowercased.
- **Cache key:** every window starts new URLs. Without "ignore query string", the edge fetches each object
  once per window.

## Other CDNs

The schemes sit behind an internal `StorageUrlSigner` (one class per `StorageUrlSigningScheme`). nginx
`secure_link`, Bunny token authentication, CloudFront signed URLs and Akamai tokens are not built in; each
would be a new scheme value and signer in the library. Until then, a host in front of any CDN can check the
`Hmac` scheme with `Verify()`, and the Worker sample shows the check in JavaScript.
