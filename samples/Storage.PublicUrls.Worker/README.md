# CL.Storage public URLs: Cloudflare Worker sample

A Worker that checks CL.Storage signed public URLs in front of an R2 bucket, for zones on the Free plan,
where the WAF function `is_timed_hmac_valid_v0` is not available. It also checks the native `Hmac` scheme,
which the WAF function cannot.

This is a sample: it is not part of the CL.Storage NuGet package. See
[Public object URLs](../../docs/libs/storage/public-urls.md) for the whole setup.

## What it does

- Verifies a request with the same rules as `StoragePublicUrlPolicy.Verify` in C#: strict
  percent-decoding, no empty, `.` or `..` segments, the token once and last, canonical base64url MACs,
  WebCrypto's constant-time HMAC verify, clock skew, and both schemes.
- Fails closed: a path outside every configured connection is 404, a missing, bad or expired token is
  403, a malformed request is 400, and missing keys or any error is 500. Nothing is served on a failure.
- Reads the object from the `BUCKET` R2 binding, so the bucket needs no public access.
- Caches at the edge under the object's canonical URL without the query string: every token for an
  object shares one cache entry, and the check always runs before the cache. Range requests skip the cache.
- Adds `Content-Disposition` for `Hmac` tokens that sign a download name or disposition.

## Files

| File | Purpose |
| --- | --- |
| `worker.js` | The Worker (ES module). Also exports `verifyTarget` and helpers for tests. |
| `wrangler.toml.example` | Bindings, the connection list and the custom domain. |
| `check-vectors.mjs` | Checks `worker.js` against the C# known-answer vectors, then runs the fetch handler against an in-memory bucket. |

## Check it

```bash
node samples/Storage.PublicUrls.Worker/check-vectors.mjs
```

The vectors are in `tests/Storage.Tests/PublicUrls/vectors.json`, produced by `make_vectors.py` (Python's
`hmac` and `base64`), and the C# tests assert the same file, so the library, Python and this Worker agree.

## Deploy

1. Copy `wrangler.toml.example` to `wrangler.toml`; set the bucket, the host and `CONNECTIONS`.
2. `npx wrangler secret put SIGNING_KEYS` with `[{"keyId":"k1","secret":"..."}]`, the same keys as the
   connection's `PublicUrl.Signing.Keys`. During a rotation list both keys.
3. `npx wrangler deploy`.
4. In R2, turn off the `r2.dev` URL and remove the bucket's public custom domain: the Worker's custom domain
   replaces it.

## Notes

- The object key is `bucketKeyPrefix + path`, where `bucketKeyPrefix` defaults to the connection's URL
  path prefix (`/uploads` reads `uploads/...`), which is how an R2 custom domain maps paths to keys. Set
  `bucketKeyPrefix` in a `CONNECTIONS` entry when the URL and the key differ.
- `CF-Connecting-IP` is the address for tokens bound to a client (`ip=1`); it is written in RFC 5952 form
  before it is compared, as in C#.
- A Worker on a custom domain can use the Cache API (`caches.default`); on `workers.dev` it cannot, and the
  Worker reads R2 on every request.
- Tested here against the vectors with Node, not on a live zone: check one signed URL, one expired URL and
  one unsigned theme URL with `curl -I` after deploying.
