// CL.Storage public URLs: a Cloudflare Worker that checks signed URLs in front of an R2 bucket binding.
//
// It verifies both CL.Storage schemes (CloudflareHmac and the native Hmac v1), with the same rules as
// StoragePublicUrlPolicy.Verify in C#, and fails closed: a path outside the configured connections, a
// missing or bad token, a missing key, or any error is refused, never served.
//
// Caching: after a request passes, the object is looked up in the edge cache under its canonical URL
// without the query string, so every token for an object shares one cache entry. The check always runs
// first, because a Worker route runs before the cache.
//
// Configuration (see wrangler.toml.example and README.md):
//   CONNECTIONS   (var)    JSON array, one entry per CL.Storage connection served on this host.
//   SIGNING_KEYS  (secret) JSON array [{ "keyId": "k1", "secret": "..." }], the connection's Signing.Keys.
//   BUCKET        (R2 binding) the bucket the objects are read from.
//
// This file is a sample: it is not part of the CL.Storage NuGet package.

const encoder = new TextEncoder();
const strictUtf8 = new TextDecoder("utf-8", { fatal: true });
const MAX_TARGET_LENGTH = 16384;
const HMAC_DOMAIN = "CLS-HMAC-v1\n";
const KEY_ID = /^[A-Za-z0-9._-]{1,32}$/;
const MAC_TEXT = /^[A-Za-z0-9_-]{43}$/;
const DIGITS = /^[0-9]+$/;
const CONTROL = /[\u0000-\u001F\u007F-\u009F]/;
const HMAC_PARAMETERS = new Set(["exp", "kid", "scope", "dl", "disp", "ip"]);

// ── Encoding ────────────────────────────────────────────────────────────────

const isUnreserved = (byte) =>
  (byte >= 0x30 && byte <= 0x39) || (byte >= 0x41 && byte <= 0x5a) || (byte >= 0x61 && byte <= 0x7a) ||
  byte === 0x2d || byte === 0x2e || byte === 0x5f || byte === 0x7e;

/** Percent-encodes once: RFC 3986 unreserved characters stay, every other UTF-8 byte becomes uppercase %XX. */
export function encodeSegment(text) {
  let out = "";
  for (const byte of encoder.encode(text)) {
    out += isUnreserved(byte) ? String.fromCharCode(byte) : "%" + byte.toString(16).toUpperCase().padStart(2, "0");
  }
  return out;
}

/** Strict decoding: every '%' starts two hex digits and the bytes are valid UTF-8; otherwise null. */
export function decodeComponent(raw) {
  const bytes = [];
  for (let index = 0; index < raw.length; index++) {
    if (raw[index] === "%") {
      const hex = raw.slice(index + 1, index + 3);
      if (!/^[0-9A-Fa-f]{2}$/.test(hex)) return null;
      bytes.push(parseInt(hex, 16));
      index += 2;
    } else {
      const codePoint = raw.codePointAt(index);
      if (codePoint > 0xffff) index++;
      bytes.push(...encoder.encode(String.fromCodePoint(codePoint)));
    }
  }
  try {
    return strictUtf8.decode(new Uint8Array(bytes));
  } catch {
    return null;
  }
}

function decodeMac(text) {
  if (!MAC_TEXT.test(text)) return null;
  const binary = atob(text.replace(/-/g, "+").replace(/_/g, "/") + "=");
  const bytes = Uint8Array.from(binary, (character) => character.charCodeAt(0));
  if (bytes.length !== 32) return null;
  // The last character carries two unused bits: only the canonical spelling is accepted.
  const again = btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
  return again === text ? bytes : null;
}

// ── Client addresses ────────────────────────────────────────────────────────

/** IPv4 dotted, or IPv6 in RFC 5952 form; an IPv4-mapped IPv6 address becomes IPv4. Null when invalid. */
export function canonicalAddress(text) {
  if (typeof text !== "string" || text.length === 0 || text.length > 64) return null;
  const zone = text.indexOf("%");
  if (zone >= 0) text = text.slice(0, zone);
  const v4 = (value) => {
    const parts = value.split(".");
    if (parts.length !== 4 || !parts.every((part) => /^(0|[1-9][0-9]{0,2})$/.test(part) && Number(part) <= 255)) return null;
    return parts.map(Number);
  };
  if (!text.includes(":")) return v4(text)?.join(".") ?? null;

  const halves = text.toLowerCase().split("::");
  if (halves.length > 2) return null;
  const parseGroups = (half) => {
    if (half === "") return [];
    const groups = [];
    const parts = half.split(":");
    for (let index = 0; index < parts.length; index++) {
      const part = parts[index];
      if (index === parts.length - 1 && part.includes(".")) {
        const bytes = v4(part);
        if (!bytes) return null;
        groups.push((bytes[0] << 8) | bytes[1], (bytes[2] << 8) | bytes[3]);
      } else if (/^[0-9a-f]{1,4}$/.test(part)) {
        groups.push(parseInt(part, 16));
      } else {
        return null;
      }
    }
    return groups;
  };
  const head = parseGroups(halves[0]);
  const tail = halves.length === 2 ? parseGroups(halves[1]) : [];
  if (!head || !tail) return null;
  const missing = 8 - head.length - tail.length;
  if (halves.length === 2 ? missing < 1 : missing !== 0) return null;
  const groups = [...head, ...new Array(missing).fill(0), ...tail];

  if (groups.slice(0, 5).every((group) => group === 0) && groups[5] === 0xffff) {
    return [groups[6] >> 8, groups[6] & 0xff, groups[7] >> 8, groups[7] & 0xff].join(".");
  }
  let bestStart = -1;
  let bestLength = 1;
  for (let start = 0; start < 8; ) {
    if (groups[start] !== 0) { start++; continue; }
    let end = start;
    while (end < 8 && groups[end] === 0) end++;
    if (end - start > bestLength) { bestStart = start; bestLength = end - start; }
    start = end;
  }
  const hex = groups.map((group) => group.toString(16));
  if (bestStart < 0) return hex.join(":");
  return hex.slice(0, bestStart).join(":") + "::" + hex.slice(bestStart + bestLength).join(":");
}

// ── Verification ────────────────────────────────────────────────────────────

/**
 * Prepares one connection entry from CONNECTIONS:
 * { urlPathPrefix, scheme: "None" | "CloudflareHmac" | "Hmac", parameterName, lifetimeSeconds,
 *   clockSkewSeconds, signedPrefixes, exemptPrefixes, bucketKeyPrefix }
 */
export function prepareConnection(entry) {
  const prefix = entry.urlPathPrefix ?? "";
  if (prefix !== "" && (!prefix.startsWith("/") || prefix.endsWith("/"))) {
    throw new Error("urlPathPrefix must be empty or start, and not end, with '/'");
  }
  const rootSegments = prefix === "" ? [] : prefix.slice(1).split("/").map(decodeComponent);
  if (rootSegments.some((segment) => !segment)) throw new Error(`urlPathPrefix '${prefix}' is not valid`);
  const scheme = entry.scheme ?? "None";
  if (!["None", "CloudflareHmac", "Hmac"].includes(scheme)) throw new Error(`unknown scheme '${scheme}'`);
  const trim = (value) => value.replace(/^\/+|\/+$/g, "");
  return {
    rootSegments,
    scheme,
    parameterName: entry.parameterName ?? "verify",
    lifetimeSeconds: entry.lifetimeSeconds ?? 7200,
    clockSkewSeconds: entry.clockSkewSeconds ?? 60,
    signedPrefixes: (entry.signedPrefixes ?? []).map(trim),
    exemptPrefixes: (entry.exemptPrefixes ?? []).map(trim),
    bucketKeyPrefix: entry.bucketKeyPrefix ?? (rootSegments.length ? rootSegments.join("/") + "/" : ""),
    keysBinding: entry.keysBinding ?? "SIGNING_KEYS",
  };
}

const fold = (segment) => {
  const colon = segment.indexOf(":");
  return (colon >= 0 ? segment.slice(0, colon) : segment).replace(/[. ]+$/, "").toUpperCase();
};

function isSigned(connection, storagePath) {
  if (connection.scheme === "None") return false;
  for (const exempt of connection.exemptPrefixes) {
    if (storagePath.length > exempt.length && storagePath[exempt.length] === "/" && storagePath.startsWith(exempt)) return false;
  }
  if (connection.signedPrefixes.length === 0) return true;
  const pathSegments = storagePath.split("/");
  // A signed prefix also matches its look-alikes (case, trailing dots or spaces, ':' suffix): fail closed.
  return connection.signedPrefixes.some((prefix) => {
    const prefixSegments = prefix.split("/");
    return pathSegments.length > prefixSegments.length &&
      prefixSegments.every((segment, index) => fold(segment) === fold(pathSegments[index]));
  });
}

/** Splits and checks a request path. Returns { decoded, encoded } or { malformed: reason }. */
export function parsePath(rawPath) {
  if (rawPath.length < 2 || rawPath[0] !== "/") return { malformed: "the request path must start with '/' and name an object" };
  const decoded = [];
  const encoded = [];
  for (const segment of rawPath.slice(1).split("/")) {
    if (segment.length === 0) return { malformed: "the request path contains an empty segment" };
    if (segment.includes("\\")) return { malformed: "the request path contains a backslash" };
    const value = decodeComponent(segment);
    if (value === null) return { malformed: "the request path has invalid percent-encoding" };
    if (value === "." || value === "..") return { malformed: "the request path contains a '.' or '..' segment" };
    if (CONTROL.test(value) || value.includes("/") || value.includes("\\")) {
      return { malformed: "a request path segment decodes to a control character, '/' or '\\'" };
    }
    decoded.push(value);
    encoded.push(encodeSegment(value));
  }
  return { decoded, encoded };
}

/** Finds the token: it must appear once and be the last parameter. */
function findToken(query, parameterName) {
  const parts = query.split("&");
  let count = 0;
  let index = -1;
  parts.forEach((part, position) => {
    const equals = part.indexOf("=");
    if ((equals < 0 ? part : part.slice(0, equals)) === parameterName) {
      count++;
      index = position;
    }
  });
  if (count === 0) return { kind: "Missing" };
  if (count > 1) return { kind: "Malformed", reason: `the '${parameterName}' parameter appears more than once` };
  if (index !== parts.length - 1) return { kind: "Malformed", reason: `the '${parameterName}' parameter must be the last one` };
  const last = parts[index];
  if (last.length === parameterName.length || last[parameterName.length] !== "=") {
    return { kind: "Malformed", reason: `the '${parameterName}' parameter has no value` };
  }
  return { before: parts.slice(0, index).join("&"), value: last.slice(parameterName.length + 1) };
}

async function hmacKey(secret) {
  return crypto.subtle.importKey("raw", encoder.encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["verify"]);
}

/** Checks a MAC in constant time (WebCrypto's HMAC verify). */
async function macMatches(secret, message, presented) {
  return crypto.subtle.verify("HMAC", await hmacKey(secret), presented, encoder.encode(message));
}

function checkTimes(connection, keyId, issuedAt, expiresAt, now, storagePath) {
  const skew = connection.clockSkewSeconds;
  if (issuedAt > now + skew) return { kind: "NotYetValid", validFrom: issuedAt };
  if (now >= expiresAt + skew) return { kind: "Expired", expiresAt };
  return { kind: "Valid", keyId, expiresAt, path: storagePath };
}

async function verifyCloudflare(connection, keys, request, token) {
  const value = token.value;
  if (value.length !== 54 || value[10] !== "-" || !DIGITS.test(value.slice(0, 10))) {
    return { kind: "Malformed", reason: "the token is not '<10-digit timestamp>-<43-character MAC>'" };
  }
  const presented = decodeMac(value.slice(11));
  if (!presented) return { kind: "Malformed", reason: "the token's MAC is not URL-safe base64 of 32 bytes" };
  const timestamp = value.slice(0, 10);
  const message = request.urlPath + (token.before ? "?" + token.before : "") + timestamp;
  for (const key of keys) {
    if (await macMatches(key.secret, message, presented)) {
      const issuedAt = Number(timestamp);
      return checkTimes(connection, key.keyId, issuedAt, issuedAt + connection.lifetimeSeconds, request.now, request.storagePath);
    }
  }
  return { kind: "BadSignature" };
}

async function verifyHmac(connection, keys, request, token) {
  if (!token.value.startsWith("v1.")) return { kind: "Malformed", reason: "the token is not a version 1 token ('v1.')" };
  const presented = decodeMac(token.value.slice(3));
  if (!presented) return { kind: "Malformed", reason: "the token's MAC is not URL-safe base64 of 32 bytes" };

  const fields = new Map();
  let downloadName = null;
  for (const part of token.before.split("&")) {
    const equals = part.indexOf("=");
    const name = equals < 0 ? part : part.slice(0, equals);
    const text = equals < 0 ? null : part.slice(equals + 1);
    if (fields.has(name)) return { kind: "Malformed", reason: "a parameter appears more than once" };
    let valid = false;
    switch (name) {
      case "exp": valid = text !== null && text.length >= 1 && text.length <= 12 && DIGITS.test(text); break;
      case "kid": valid = text !== null && KEY_ID.test(text); break;
      case "scope": valid = text !== null && text.length >= 1 && text.length <= 3 && DIGITS.test(text); break;
      case "dl": {
        const decoded = text === null ? null : decodeComponent(text);
        valid = !!decoded && decoded.length <= 255 && !CONTROL.test(decoded) && !decoded.includes("/") && !decoded.includes("\\");
        if (valid) downloadName = decoded;
        break;
      }
      case "disp": valid = text === "inline" || text === "attachment"; break;
      case "ip": valid = text === "1"; break;
    }
    if (!valid) {
      return { kind: "Malformed", reason: HMAC_PARAMETERS.has(name) ? `the '${name}' parameter has an invalid value` : "the query has an unexpected parameter" };
    }
    fields.set(name, text);
  }
  if (!fields.has("exp") || !fields.has("kid")) return { kind: "Malformed", reason: "the token needs 'exp' and 'kid'" };

  let signedPath = request.urlPath;
  let scopePath = null;
  if (fields.has("scope")) {
    const count = Number(fields.get("scope"));
    const root = connection.rootSegments.length;
    if (count <= root || count >= request.encoded.length) return { kind: "Malformed", reason: "the token's scope does not cover this object" };
    signedPath = "/" + request.encoded.slice(0, count).join("/") + "/";
    scopePath = request.decoded.slice(root, count).join("/");
  }
  const bound = fields.has("ip");
  if (bound && request.clientAddress === null) {
    return { kind: "Malformed", reason: "the token is bound to a client address, but none was given" };
  }
  const key = keys.find((candidate) => candidate.keyId === fields.get("kid"));
  if (!key) return { kind: "UnknownKey", keyId: fields.get("kid") };

  const message = HMAC_DOMAIN + signedPath + "\n" + token.before + "\n" + (bound ? request.clientAddress : "");
  if (!(await macMatches(key.secret, message, presented))) return { kind: "BadSignature" };

  const expiresAt = Number(fields.get("exp"));
  const result = checkTimes(connection, key.keyId, expiresAt - connection.lifetimeSeconds, expiresAt, request.now, request.storagePath);
  if (result.kind !== "Valid") return result;
  return {
    ...result,
    downloadName,
    disposition: fields.get("disp") ?? null,
    scopePath,
  };
}

/**
 * Verifies a raw request target (path and query) for one prepared connection, like
 * StoragePublicUrlPolicy.Verify. Returns { kind, ... } with kind Valid, NotRequired, Missing,
 * Malformed, Expired, NotYetValid, BadSignature or UnknownKey.
 */
export async function verifyTarget(connection, keys, target, nowSeconds, clientAddress = null) {
  if (!target) return { kind: "Malformed", reason: "the request target is empty" };
  if (target.length > MAX_TARGET_LENGTH) return { kind: "Malformed", reason: "the request target is too long" };
  if (target.includes("#")) return { kind: "Malformed", reason: "the request target contains a fragment" };
  const queryStart = target.indexOf("?");
  const rawPath = queryStart < 0 ? target : target.slice(0, queryStart);
  const query = queryStart < 0 ? "" : target.slice(queryStart + 1);
  const parsed = parsePath(rawPath);
  if (parsed.malformed) return { kind: "Malformed", reason: parsed.malformed };
  const { decoded, encoded } = parsed;
  const root = connection.rootSegments;
  if (decoded.length <= root.length) return { kind: "Malformed", reason: "the request path does not name an object of this connection" };
  if (!root.every((segment, index) => decoded[index] === segment)) {
    return { kind: "Malformed", reason: "the request path is outside this connection's public URLs" };
  }
  const storagePath = decoded.slice(root.length).join("/");
  if (!isSigned(connection, storagePath)) return { kind: "NotRequired", path: storagePath };
  if (query.length === 0) return { kind: "Missing", path: storagePath };

  const token = findToken(query, connection.parameterName);
  if (token.kind === "Missing") return { kind: "Missing", path: storagePath };
  if (token.kind) return token;
  if (!Array.isArray(keys) || keys.length === 0) throw new Error("no signing keys are configured");

  const address = clientAddress === null ? null : canonicalAddress(clientAddress);
  const request = { urlPath: "/" + encoded.join("/"), encoded, decoded, storagePath, now: nowSeconds, clientAddress: address };
  return connection.scheme === "CloudflareHmac"
    ? verifyCloudflare(connection, keys, request, token)
    : verifyHmac(connection, keys, request, token);
}

/** The Content-Disposition value for a Valid Hmac result, or null. */
export function contentDisposition(result) {
  if (!result.downloadName && !result.disposition) return null;
  const kind = result.disposition ?? "attachment";
  if (!result.downloadName) return kind;
  const fallback = result.downloadName.replace(/[^\x20-\x7e]|["\\]/g, "_");
  return `${kind}; filename="${fallback}"; filename*=UTF-8''${encodeSegment(result.downloadName)}`;
}

// ── Worker ──────────────────────────────────────────────────────────────────

let prepared = null;

function connectionsOf(env) {
  if (prepared?.source !== env.CONNECTIONS) {
    const entries = JSON.parse(env.CONNECTIONS ?? "[]").map(prepareConnection);
    // The longest root first; a whole-host connection (no root) last.
    entries.sort((a, b) => b.rootSegments.length - a.rootSegments.length);
    prepared = { source: env.CONNECTIONS, entries };
  }
  return prepared.entries;
}

function deny(status, reason, env) {
  const headers = { "Cache-Control": "no-store", "Content-Type": "text/plain; charset=utf-8" };
  if (env.DEBUG === "1" && reason) headers["X-Verify-Result"] = reason;
  return new Response(status === 403 ? "Forbidden" : status === 404 ? "Not Found" : "Error", { status, headers });
}

export default {
  async fetch(request, env, ctx) {
    try {
      if (request.method !== "GET" && request.method !== "HEAD") {
        return new Response("Method Not Allowed", { status: 405, headers: { Allow: "GET, HEAD" } });
      }
      // request.url keeps the path's percent-encoding as Cloudflare received and normalized it.
      const url = request.url;
      const target = url.slice(url.indexOf("/", url.indexOf("://") + 3));
      const rawPath = target.split("?")[0];
      const parsed = parsePath(rawPath);
      if (parsed.malformed) return deny(400, parsed.malformed, env);

      const connection = connectionsOf(env).find((candidate) =>
        parsed.decoded.length > candidate.rootSegments.length &&
        candidate.rootSegments.every((segment, index) => parsed.decoded[index] === segment));
      if (!connection) return deny(404, "outside every connection", env);

      const keys = connection.scheme === "None" ? [] : JSON.parse(env[connection.keysBinding] ?? "[]");
      const now = Math.floor(Date.now() / 1000);
      const result = await verifyTarget(connection, keys, target, now, request.headers.get("CF-Connecting-IP"));
      if (result.kind !== "Valid" && result.kind !== "NotRequired") {
        return deny(result.kind === "Malformed" ? 400 : 403, result.kind + (result.reason ? ": " + result.reason : ""), env);
      }

      const objectKey = connection.bucketKeyPrefix + result.path;
      const response = await serveObject(request, env, ctx, objectKey, new URL(url).origin + "/" + parsed.encoded.join("/"));
      const disposition = result.kind === "Valid" ? contentDisposition(result) : null;
      if (disposition && response.ok) {
        const headers = new Headers(response.headers);
        headers.set("Content-Disposition", disposition);
        return new Response(response.body, { status: response.status, headers });
      }
      return response;
    } catch (error) {
      console.error("public URL check failed", error?.message);
      return deny(500, "error", env);
    }
  },
};

async function serveObject(request, env, ctx, objectKey, canonicalUrl) {
  const cacheable = request.method === "GET" && !request.headers.has("Range");
  // One cache entry per object, whatever the token: the key is the canonical URL without a query.
  const cacheKey = new Request(canonicalUrl, { method: "GET" });
  const cache = typeof caches === "undefined" ? null : caches.default;
  if (cacheable && cache) {
    const hit = await cache.match(cacheKey);
    if (hit) return hit;
  }

  if (request.method === "HEAD") {
    const head = await env.BUCKET.head(objectKey);
    if (!head) return deny(404, "no such object", env);
    return new Response(null, { status: 200, headers: objectHeaders(head, env) });
  }
  const object = await env.BUCKET.get(objectKey, { range: request.headers, onlyIf: request.headers });
  if (!object) return deny(404, "no such object", env);
  const headers = objectHeaders(object, env);
  if (!("body" in object)) {
    // A precondition failed: If-None-Match / If-Modified-Since mean "not modified", the others "failed".
    const notModified = request.headers.has("If-None-Match") || request.headers.has("If-Modified-Since");
    return new Response(null, { status: notModified ? 304 : 412, headers });
  }
  if (object.range && request.headers.has("Range")) {
    const range = object.range;
    const start = range.suffix !== undefined ? Math.max(0, object.size - range.suffix) : range.offset ?? 0;
    const length = range.suffix !== undefined ? object.size - start : range.length ?? object.size - start;
    headers.set("Content-Range", `bytes ${start}-${start + length - 1}/${object.size}`);
    return new Response(object.body, { status: 206, headers });
  }
  const response = new Response(object.body, { status: 200, headers });
  if (cacheable && cache) ctx.waitUntil(cache.put(cacheKey, response.clone()));
  return response;
}

function objectHeaders(object, env) {
  const headers = new Headers();
  object.writeHttpMetadata?.(headers);
  headers.set("ETag", object.httpEtag);
  headers.set("Accept-Ranges", "bytes");
  // Browsers cache per URL, token included; keep it within one window when objects can change in place.
  headers.set("Cache-Control", env.CACHE_CONTROL ?? "public, max-age=3600");
  return headers;
}
