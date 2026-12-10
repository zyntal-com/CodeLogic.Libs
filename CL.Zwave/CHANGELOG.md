# CL.Zwave — Changelog

All notable changes to **CodeLogic.Zwave** are documented here. Versions follow
[Semantic Versioning](https://semver.org/).

## 5.0 (unreleased)

Not published yet. Targets **.NET 11** (`net11.0`) and **CodeLogic 5.0**.

### Added

- **Serial API framing:** `SerialFrameParser` (data frames, ACK/NAK/CAN, garbage skipping, the 700-series ACK
  workaround) and `SerialMessage` (parse and serialize with checksum).
- **Security S2 crypto:** `AesCmac`, `CtrDrbg`, `S2Kdf`, `X25519` and `S2Ccm`, checked against NIST and RFC 7748
  vectors and node:crypto cross-check vectors.
- **Association CCs:** Association (v4), Multi Channel Association (v5) and Association Group Information (v3), with
  interviewers and lifeline setup by spec defaults (`AssociationLifeline`); interviewers for Version, Battery and
  Wake Up CC.
