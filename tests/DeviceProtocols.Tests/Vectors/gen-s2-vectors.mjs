// Generates the cross-check vectors in S2CryptoTests from node:crypto (AES, X25519, CCM) and the formulas in
// zwave-js packages/core/src/crypto/operations.ts. Run: node gen-s2-vectors.mjs
import crypto from "node:crypto";
const H = (s) => Buffer.from(s, "hex");
const ecb = (b, k) => { const c = crypto.createCipheriv("aes-128-ecb", k, null); c.setAutoPadding(false); return Buffer.concat([c.update(b), c.final()]); };
const xor = (a, b) => Buffer.from(a.map((v, i) => v ^ b[i]));
const shl = (b) => { const r = Buffer.alloc(b.length); for (let i = 0; i < b.length - 1; i++) r[i] = ((b[i] << 1) | (b[i + 1] >> 7)) & 0xff; r[b.length - 1] = (b[b.length - 1] << 1) & 0xff; return r; };
const R = H("00000000000000000000000000000087");
function cmac(m, k) {
  const L = ecb(Buffer.alloc(16), k);
  const k1 = L[0] & 0x80 ? xor(shl(L), R) : shl(L); const k2 = k1[0] & 0x80 ? xor(shl(k1), R) : shl(k1);
  const n = Math.max(1, Math.ceil(m.length / 16)); const complete = m.length > 0 && m.length % 16 === 0;
  let last = m.subarray((n - 1) * 16); if (!complete) { const p = Buffer.alloc(16); last.copy(p); p[last.length] = 0x80; last = p; }
  let x = Buffer.alloc(16); for (let i = 0; i < n - 1; i++) x = ecb(xor(x, m.subarray(i * 16, i * 16 + 16)), k);
  return ecb(xor(x, xor(complete ? k1 : k2, last)), k);
}
const C = (n, v) => Buffer.alloc(n, v);
const cat = (...a) => Buffer.concat(a.map((x) => Buffer.isBuffer(x) ? x : Buffer.from(x)));
const pnk = H("0102030405060708090a0b0c0d0e0f10");
const nk = C(15, 0x55);
const t1 = cmac(cat(nk, [1]), pnk), t2 = cmac(cat(t1, nk, [2]), pnk), t3 = cmac(cat(t2, nk, [3]), pnk), t4 = cmac(cat(t3, nk, [4]), pnk);
console.log("keyCCM", t1.toString("hex")); console.log("keyMPAN", t4.toString("hex")); console.log("pers", cat(t2, t3).toString("hex"));
// X25519 with node crypto
const pkcs8 = (k) => crypto.createPrivateKey({ key: cat(H("302e020100300506032b656e04220420"), k), format: "der", type: "pkcs8" });
const spki = (k) => crypto.createPublicKey({ key: cat(H("302a300506032b656e032100"), k), format: "der", type: "spki" });
const a = H("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a"), b = H("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
const pubA = crypto.createPublicKey(pkcs8(a)).export({ format: "der", type: "spki" }).subarray(-32);
const pubB = crypto.createPublicKey(pkcs8(b)).export({ format: "der", type: "spki" }).subarray(-32);
const shared = crypto.diffieHellman({ privateKey: pkcs8(a), publicKey: spki(pubB) });
console.log("pubA", pubA.toString("hex")); console.log("pubB", pubB.toString("hex")); console.log("shared", shared.toString("hex"));
const prk = cmac(cat(shared, pubA, pubB), C(16, 0x33)); console.log("prk", prk.toString("hex"));
const te = C(15, 0x88); const u1 = cmac(cat(te, [1]), prk), u2 = cmac(cat(u1, te, [2]), prk), u3 = cmac(cat(u2, te, [3]), prk);
console.log("tempCCM", u1.toString("hex")); console.log("tempPers", cat(u2, u3).toString("hex"));
const sei = H("000102030405060708090a0b0c0d0e0f"), rei = H("f0e0d0c0b0a090807060504030201000");
const nprk = cmac(cat(sei, rei), C(16, 0x26)); const ei = C(15, 0x88);
const m1 = cmac(cat(ei, [0], ei, [1]), nprk), m2 = cmac(cat(m1, ei, [2]), nprk);
console.log("noncePRK", nprk.toString("hex")); console.log("MEI", cat(m1, m2).toString("hex"));
// CTR_DRBG(MEI, pers) -> first 16 bytes -> nonce 13
function drbg(entropy, pers) { let key = Buffer.alloc(16), v = Buffer.alloc(16); const inc = (b) => { for (let i = 15; i >= 0; i--) { b[i] = (b[i] + 1) & 0xff; if (b[i]) break; } };
  const upd = (data) => { let t = Buffer.alloc(0); while (t.length < 32) { inc(v); t = cat(t, ecb(v, key)); } if (data) t = xor(t, data); key = t.subarray(0, 16); v = Buffer.from(t.subarray(16)); };
  const e = Buffer.from(entropy); for (let i = 0; i < pers.length; i++) e[i] ^= pers[i]; upd(e);
  return { gen(n) { let t = Buffer.alloc(0); while (t.length < n) { inc(v); t = cat(t, ecb(v, key)); } upd(null); return t.subarray(0, n); } }; }
const g = drbg(cat(m1, m2), cat(t2, t3)); console.log("span1", g.gen(16).subarray(0, 13).toString("hex")); console.log("span2", g.gen(16).subarray(0, 13).toString("hex"));
const ccm = crypto.createCipheriv("aes-128-ccm", t1, H("00112233445566778899aabbcc"), { authTagLength: 8 });
ccm.setAAD(H("0102c0ffee00000a"), { plaintextLength: 3 }); const ct = cat(ccm.update(H("200100")), ccm.final());
console.log("ccm", ct.toString("hex"), ccm.getAuthTag().toString("hex"));
