# CL.Zwave — Changelog

All notable changes to **CodeLogic.Zwave** are documented here. Versions follow
[Semantic Versioning](https://semver.org/).

## 5.0 (unreleased)

First release. Targets **.NET 11** (`net11.0`) and **CodeLogic 5.0**. The protocol logic is ported from
[zwave-js](https://github.com/zwave-js/zwave-js) (MIT), without its device configuration database or per-device
workarounds.

### Added

- **Library:**
  - `ZwaveLibrary` with `config.zwave.json` (serial port or serial-over-TCP bridge).
  - Network keys in `keys.json`, created on first start.
  - Background reconnect, network cache and health check.
  - Events on the CodeLogic event bus: `ZwaveControllerReadyEvent`, `ZwaveControllerLostEvent`,
    `ZwaveNodeReadyEvent`, `ZwaveNodeStatusEvent`, `ZwaveValueChangedEvent` and `ZwaveValueNotificationEvent`.
  - Without a configured port, the library stays idle and reports `Degraded`.
- **Transport and Serial API:**
  - `SerialPortTransport` and `TcpTransport`.
  - `SerialFrameParser` and `SerialMessage`, including the 700-series ACK workaround.
  - `SerialApiHost`: read loop, ACK/NAK/CAN, retries and callbacks.
  - Typed messages for controller start-up, Long Range basics, SendData (plus Bridge and Multicast), node info and
    application updates.
- **Network management messages:**
  - `AddNodeToNetworkRequest`, `AddNodeDskToNetworkRequest`, `EnableSmartStartListenRequest`.
  - `RemoveNodeFromNetworkRequest`, with the 0x05 stop quirk.
  - Failed nodes, neighbor updates, routing info, (SUC and priority) return routes and priority routes.
  - `SetSucNodeIdRequest`, `SetLearnModeRequest`, `HardResetRequest`.
  - SmartStart application updates.
- **Command classes:**
  - A framework with static registries.
  - Encapsulation: Supervision, Multi Channel, CRC-16, Multi Command and Transport Service.
  - Core, management, application and specialized CCs as the specification defines them, among them Association,
    Multi Channel Association and AGI (with lifeline setup), Battery, Wake Up, Configuration, Notification, Meter,
    Multilevel Sensor, Thermostat*, Door Lock and User Code.
- **Security:**
  - S2 and S0 in both directions: SPAN/MPAN, resync, decryption across the granted classes, S0 nonces and sequenced
    frames.
  - Separate security managers for Long Range.
  - Crypto (`AesCmac`, `CtrDrbg`, `S2Kdf`, `X25519`, `S2Ccm`, S0 OFB/CBC-MAC), checked against NIST, RFC 7748 and
    zwave-js vectors.
- **Driver:**
  - `ZwaveDriver`: a priority queue, automatic encapsulation and report waiting.
  - A wake-up queue for sleeping nodes.
  - `SetValueAsync` (Supervision, optimistic update) and `PollValueAsync`.
  - Basic CC mapping.
- **Nodes:**
  - A generic interview: protocol info, then node info, security classes, Manufacturer Specific, Version, Wake Up,
    endpoints, and the remaining CCs in dependency order.
  - A network cache in `zwave-<homeid>.json`.
- **Inclusion:**
  - `IncludeNodeAsync` with S2 bootstrapping: KEX, Curve25519, the PIN or a known DSK, key transfer and verify.
  - S0 bootstrapping with the temporary key.
  - `ExcludeNodeAsync` and `RemoveFailedNodeAsync`.
  - SmartStart provisioning and automatic inclusion.
- **DSK and QR codes:**
  - `Dsk`: format and parse, PIN, NWI and auth home IDs.
  - `QrCode.Parse` for S2/SmartStart codes (SHA-1 checksum, TLV blocks).
- **Controller NVM and firmware:**
  - NVM messages: `GetNVMId` and `ExtNVM*` (500 series), `NVMOperations` and `ExtendedNVMOperations` (700/800
    series), `FirmwareUpdateNVM`.
  - `ZwaveDriver.BackupNvmRawAsync` and `RestoreNvmRawAsync` (destructive), with chunked transfer and progress; the
    radio is off meanwhile and the controller restarts afterwards. The low-level `ExternalNvm*` methods are public too.
  - `ZwaveDriver.FirmwareUpdateOtw500Async`: OTW update of 500-series controllers. 700/800-series OTW through the
    bootloader and NVM content conversion (zwave-js `nvmedit`) are not included.

### Fixed during development

- **KEX Fail codes:** `KexFailType` values now match the specification. They were shifted in the first codec.
