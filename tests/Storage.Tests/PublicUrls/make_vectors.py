"""Known-answer vectors for CL.Storage public URL signing, computed independently of the C# code.

Only the Python standard library is used (hmac, hashlib, base64, urllib.parse). Regenerate with:

    python -X utf8 tests/Storage.Tests/PublicUrls/make_vectors.py > tests/Storage.Tests/PublicUrls/vectors.json

The C# tests (PublicUrlVectorTests) and the Worker check (samples/Storage.PublicUrls.Worker/check-vectors.mjs)
both read vectors.json. The secrets are fake test values.

Encoding: every path segment is percent-encoded once with everything outside the RFC 3986 unreserved set
encoded as UTF-8 bytes in uppercase %XX (urllib.parse.quote with safe='').
"""

import base64
import hashlib
import hmac
import json
import sys
from urllib.parse import quote


def enc(segment):
    return quote(segment, safe="")


def b64url(data):
    return base64.urlsafe_b64encode(data).decode("ascii").rstrip("=")


def mac(secret, message):
    return b64url(hmac.new(secret.encode("utf-8"), message.encode("utf-8"), hashlib.sha256).digest())


def url_path(base_segments, prefix_segments, path):
    segments = list(base_segments) + list(prefix_segments) + path.split("/")
    return segments, "/" + "/".join(enc(s) for s in segments)


def cloudflare(v):
    origin, base_segments = v["origin"], v["baseSegments"]
    segments, upath = url_path(base_segments, v["rootPrefix"], v["path"])
    window, lifetime, now = v["windowSeconds"], v["lifetimeSeconds"], v["now"]
    ts = now - now % window
    token = "%d-%s" % (ts, mac(v["secret"], upath + str(ts)))
    return origin + upath + "?" + v["parameterName"] + "=" + token, ts + lifetime


def hmac_v1(v):
    origin, base_segments = v["origin"], v["baseSegments"]
    root = list(base_segments) + list(v["rootPrefix"])
    segments, upath = url_path(base_segments, v["rootPrefix"], v["path"])
    window, lifetime, now = v["windowSeconds"], v["lifetimeSeconds"], v["now"]
    ts = now - now % window
    exp = ts + lifetime
    options = v.get("options") or {}
    query = "exp=%d&kid=%s" % (exp, v["keyId"])
    signed_path = upath
    if options.get("scopePath"):
        n = len(root) + len(options["scopePath"].split("/"))
        query += "&scope=%d" % n
        signed_path = "/" + "/".join(enc(s) for s in segments[:n]) + "/"
    if options.get("downloadName"):
        query += "&dl=" + enc(options["downloadName"])
    if options.get("disposition"):
        query += "&disp=" + options["disposition"].lower()
    address = ""
    if options.get("clientAddress"):
        query += "&ip=1"
        address = options["clientAddress"]
    message = "CLS-HMAC-v1\n" + signed_path + "\n" + query + "\n" + address
    return origin + upath + "?" + query + "&" + v["parameterName"] + "=v1." + mac(v["secret"], message), exp


SECRET_A = "fake-test-secret-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
SECRET_B = "fake-test-secret-BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"
NOW = 1_798_761_600 + 12_345  # 2027-01-01T03:25:45Z

VECTORS = [
    # Typical setup: R2 custom domain, connection prefix "uploads" added by Auto, 6 h window, 12 h lifetime.
    dict(name="cloudflare-basic", scheme="CloudflareHmac", baseUrl="https://r3.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="m/0b3c2a1e-5f6d-4c7b-8a9e-112233445566.webp"),
    dict(name="cloudflare-reserved-characters", scheme="CloudflareHmac", baseUrl="https://r3.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto",
         path="m/Space Name/na\u00efve r\u00e9sum\u00e9+final%20(1)&x=y;z@[]!$'*,~-._.webp"),
    dict(name="cloudflare-non-bmp", scheme="CloudflareHmac", baseUrl="https://r3.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="\U0001F600/\u65e5\u672c\u8a9e.png"),
    # The base URL already ends with the prefix: Auto does not add it again.
    dict(name="cloudflare-base-ends-with-prefix", scheme="CloudflareHmac", baseUrl="https://cdn.example.test/files/uploads/",
         mountPrefix="uploads", appendMountPrefix="Auto", path="a.txt"),
    dict(name="cloudflare-custom-parameter", scheme="CloudflareHmac", baseUrl="https://cdn.example.test/media",
         mountPrefix="", appendMountPrefix="Auto", path="docs/report.pdf", parameterName="t",
         windowSeconds=3600, lifetimeSeconds=7200),
    dict(name="cloudflare-second-key", scheme="CloudflareHmac", baseUrl="https://r3.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="m/x.webp", keyId="k2", secret=SECRET_B),
    dict(name="hmac-basic", scheme="Hmac", baseUrl="https://media.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="m/clip.mp4"),
    dict(name="hmac-download-name", scheme="Hmac", baseUrl="https://media.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="demos/42/match.dem",
         options=dict(downloadName="R\u00e9sum\u00e9 2026 \"final\".dem", disposition="Attachment")),
    dict(name="hmac-inline", scheme="Hmac", baseUrl="https://media.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="m/doc.pdf", options=dict(disposition="Inline")),
    dict(name="hmac-scope", scheme="Hmac", baseUrl="https://media.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="videos/abc/seg-001.ts",
         options=dict(scopePath="videos/abc")),
    dict(name="hmac-client-ipv4", scheme="Hmac", baseUrl="https://media.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="m/private.webp",
         options=dict(clientAddress="203.0.113.7")),
    dict(name="hmac-client-ipv6", scheme="Hmac", baseUrl="https://media.example.test",
         mountPrefix="uploads", appendMountPrefix="Auto", path="m/private.webp",
         options=dict(clientAddress="2001:db8::1")),
]


def main():
    out = []
    for raw in VECTORS:
        v = dict(raw)
        v.setdefault("keyId", "k1")
        v.setdefault("secret", SECRET_A)
        v.setdefault("parameterName", "verify")
        v.setdefault("windowSeconds", 21_600)
        v.setdefault("lifetimeSeconds", 43_200)
        v.setdefault("now", NOW)
        scheme_end = v["baseUrl"].index("://") + 3
        slash = v["baseUrl"].find("/", scheme_end)
        v["origin"] = v["baseUrl"] if slash < 0 else v["baseUrl"][:slash]
        base_path = "" if slash < 0 else v["baseUrl"][slash:].rstrip("/")
        v["baseSegments"] = [s for s in base_path.split("/") if s]
        prefix = [s for s in v["mountPrefix"].split("/") if s]
        ends = len(prefix) <= len(v["baseSegments"]) and v["baseSegments"][len(v["baseSegments"]) - len(prefix):] == prefix
        v["rootPrefix"] = [] if (not prefix or ends) else prefix
        url, expires = cloudflare(v) if v["scheme"] == "CloudflareHmac" else hmac_v1(v)
        for internal in ("origin", "baseSegments", "rootPrefix"):
            del v[internal]
        v["expectedUrl"] = url
        v["expectedExpiresAt"] = expires
        out.append(v)
    json.dump({"generator": "tests/Storage.Tests/PublicUrls/make_vectors.py", "vectors": out},
              sys.stdout, ensure_ascii=False, indent=2)
    sys.stdout.write("\n")


if __name__ == "__main__":
    main()
