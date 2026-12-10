# CL.Zwave: porting plan

Goal: a Z-Wave **controller host** for CodeLogic 5 that talks to a USB stick over the Serial API and supports
**Security S2**. It is written from scratch in C#, uses the zwave-js sources (MIT, `../zwave-js`) and the specs
in `../zwave-js/specs` as the reference, and has no Z-Wave dependencies: `System.IO.Ports` for the port and
`System.Security.Cryptography` for AES/CCM. CMAC, CTR_DRBG and X25519 are our own code.

**Out of scope for now** (backlog at the end): the device config database, the full command class catalog, S0,
Long Range, SmartStart, OTA/OTW firmware updates, NVM backup and restore, Zniffer.

## Principles

- **Port behavior, not structure.** zwave-js is built around Node streams, decorators and a 10 000-line `Driver`.
  We keep its protocol logic, timeouts and workarounds, and build the plumbing the .NET way: one read loop, a
  `Channel<T>` for the send queue, `TaskCompletionSource` for responses and callbacks, and CodeLogic `Result<T>` for
  expected failures (`ZwaveErrors` codes).
- **Every ported type says where it came from** (`<remarks>Ported from zwave-js …</remarks>`), so the reference can be
  compared when zwave-js fixes something.
- **Test vectors first.** Each layer gets tests from known data before it touches hardware: NIST/RFC vectors,
  frames captured by zwave-js and OZW, and cross-check vectors from `tests/Zwave.Tests/Vectors/gen-s2-vectors.mjs`.
- **Hardware tests skip themselves** unless `CL_ZWAVE_TEST_PORT` is set (as the other libraries' live tests do).
- **Not packable** (`IsPackable=false`) until phase 6. It stays out of `release.yml` and `docs.yml` until then.

## Layers

```
 ZwaveLibrary (ILibrary, config.zwave.json, health, events)        phase 6
 Controller / Node model, inclusion, exclusion, S2 bootstrapping   phases 2, 5
 Security S2: SecurityManager2, encapsulation, nonce sync          phase 4
 Command classes: CC frame, typed commands for a few CCs           phase 3
 Serial API commands: typed request/response/callback messages     phase 2
 Serial API host: ACK, retries, callback IDs, queue, dispatch      phase 1
 Framing: SerialFrameParser, SerialMessage, checksum               done
 Transport: SerialPortTransport | TcpTransport | in-memory fake    phase 1
 Crypto: AES-CMAC, CTR_DRBG, S2 KDF, X25519, AES-CCM               done
```

## Phases

### Phase 0: skeleton, framing and crypto (done)

| Ours | zwave-js |
|------|----------|
| `Serial/SerialFrameParser` | `serial/src/parsers/SerialAPIParser.ts` |
| `Serial/SerialMessage` (+ checksum) | `serial/src/message/Message.ts` (`MessageRaw`, `computeChecksum`) |
| `Serial/FunctionType`, `MessageType`, `SerialFrameHeader` | `serial/src/message/Constants.ts`, `MessageHeaders.ts` |
| `Security/AesCmac` | `core/src/crypto/operations.ts` `computeCMAC` |
| `Security/CtrDrbg` | `core/src/security/ctr_drbg.ts` |
| `Security/S2Kdf` | `operations.ts` `computePRK`, `deriveTempKeys`, `deriveNetworkKeys`, `computeNoncePRK`, `deriveMEI` |
| `Security/X25519` | node `crypto` x25519 (own implementation, RFC 7748) |
| `Security/S2Ccm` | `encryptAES128CCM` / `decryptAES128CCM` (.NET `AesCcm`, 13-byte nonce, 8-byte tag) |

39 tests: NIST CMAC and CTR_DRBG vectors, RFC 7748, OZW frames, and node:crypto cross-checks for the KDF, the
SPAN nonce chain and CCM.

### Phase 1: transport and Serial API host

The heart of "basic communication". Reference: `zwave-js/src/lib/driver/SerialAPICommandMachine.ts`,
`MessageGenerators.ts`, `Driver.ts` (send queue, `handleUnsolicitedMessage`), `serial/src/serialport/*`.

- `IZwaveTransport`: open, close, write, and an async stream of received chunks.
  - `SerialPortTransport`: `System.IO.Ports.SerialPort`, 115200 8N1, no handshake. Read with `BaseStream.ReadAsync`
    in one loop, not the `DataReceived` event.
  - `TcpTransport` (ser2net, ESPHome): later in this phase if needed.
  - `FakeTransport` for tests: a scripted controller that ACKs and replies.
- `SerialApiHost`:
  - Send a data frame, then wait up to 1600 ms (`ack`) for ACK. NAK, CAN or timeout means retransmit, up to
    3 attempts with a delay of 100 ms + 1000 ms × (attempt − 1) (INS12350).
  - **ACK every valid data frame** we receive; NAK one with a bad checksum.
  - Command state machine per request: `sending → waitingForACK → waitingForResponse → waitingForCallback`, with
    timeouts response 10 s and SendData callback 65 s (zwave-js defaults). A SendData response timeout falls
    through to waiting for the callback, as in zwave-js.
  - Callback IDs 1–255 (wrapping, never 0). Match responses by function type and callbacks by function type plus
    callback ID; zwave-js also accepts callback ID 0 from buggy firmware.
  - One command in flight at a time (the Serial API is half-duplex at command level). A priority queue in front:
    controller commands before node commands; later, nonce traffic first.
  - Unsolicited requests (`ApplicationCommand`, `BridgeApplicationCommand`, `ApplicationUpdateRequest`,
    `SerialApiStarted`) go to subscribers, which may arrive while a command is in flight.
  - The 700-series ACK-nibble workaround after a soft reset (`SerialFrameParser.IgnoreAckHighNibble`).
- Tests: retransmission on NAK/CAN/timeout, ACK of incoming frames, interleaved unsolicited frames, a callback
  arriving before the response, timeouts.

### Phase 2: controller start-up

Typed messages in `Serial/Api/`, each one record with `Serialize`/`Parse`. Reference: `serial/src/serialapi/**`.

The start-up sequence, as zwave-js runs it (`Controller.ts` `identify` + `interview`):
1. Optional `SoftReset`, wait for `SerialApiStarted` (5 s), else poll.
2. `GetControllerVersion` (library type and version string).
3. `GetControllerId` (home ID, own node ID).
4. `GetSerialApiCapabilities` (firmware version, manufacturer IDs, **supported function bitmask**: send only what
   the stick supports).
5. `GetProtocolVersion` (700+), `SerialApiSetup` (enable TX status reports, read RF region and power).
6. `GetControllerCapabilities` (primary, SUC/SIS, …), `GetSucNodeId`.
7. `GetSerialApiInitData` (node list), then `GetNodeProtocolInfo` for each node.
8. `SetApplicationNodeInformation` (our NIF: generic/specific class and supported CCs, including Security 2).

Acceptance: with a real stick, print the home ID, our node ID, the firmware and the node list.

### Phase 3: sending and receiving command classes (no security)

- `CommandClassFrame` (CC ID, command, payload), and `SendData` with TX options (ACK, AutoRoute, Explore) and the TX
  status report (`SendDataShared.ts`: status, transmit time, RSSI, routing).
- `ApplicationCommand` parsing (receive status flags, source node, frame type, RSSI), plus the bridge variant.
- Typed commands for the bootstrap set: NoOperation (ping), Basic, Binary Switch, Version, Manufacturer Specific,
  Supervision (Get/Report: wraps a Set and reports success). Request/report pairing on top of SendData, with the
  `report` timeout.
- `RequestNodeInfo` and the NIF in `ApplicationUpdateRequest`.

Acceptance: switch a non-secure device on and off and read its state; ping a node.

### Phase 4: Security S2 at runtime (keys known)

Reference: `core/src/security/Manager2.ts`, `cc/src/cc/Security2CC.ts`, `cc/src/lib/Security2/Extension.ts`,
`Driver.ts` (nonce handling around `sendCommand` / `handleSecurity2…`).

- `SecurityManager2`: network keys per class (S2 Unauthenticated, Authenticated, Access Control), SPAN table
  (`None → LocalEI/RemoteEI → SPAN`), own and peer sequence numbers with duplicate detection, the 500 ms grace for the
  previous SPAN, MPAN state (multicast can wait).
- Security 2 CC (0x9F):
  - **Nonce Get / Nonce Report** (SOS/MOS flags, receiver EI).
  - **Message Encapsulation**: `seq, flags, [unencrypted extensions], ciphertext, tag`. AAD =
    `sender, destination, homeId, length, seq, flags, unencrypted extensions`. Extensions: SPAN (sender EI), MGRP,
    MOS, MPAN.
  - Decryption with retry over the granted classes when the class is unknown, as zwave-js `decryptSinglecast`.
  - Commands Supported Get/Report.
- Driver rules: no SPAN → Nonce Get first, then encapsulate with a SPAN extension; a frame that fails to decrypt →
  Nonce Report SOS with a fresh receiver EI; resend once after a resync.
- Key import: read the S2 keys of an existing network (for example from Z-Wave JS UI settings) so we can talk to
  devices that are already included before phase 5 exists.
- Tests: two `SecurityManager2` instances (controller and simulated node) exchanging real frames through the fake
  transport; the SPAN sync, collision and duplicate cases from `Manager2.test.ts` and `Security2CC` tests.

Acceptance: control an S2 device that was included by another controller with the same keys.

### Phase 5: inclusion, exclusion and S2 bootstrapping

Reference: `Controller.ts` `beginInclusion`, `secureBootstrapS2` (≈ lines 4281–4880), `AddNodeToNetworkRequest.ts`,
`RemoveNodeFromNetworkRequest.ts`.

- `AddNodeToNetwork` / `RemoveNodeFromNetwork` state machines (learn ready → node found → adding → protocol done
  → done), stop and timeouts.
- S2 bootstrapping as including controller: KEX Get → KEX Report → user grants classes and accepts CSA → KEX Set →
  Public Key Report both ways (the node hides its first 2 bytes when authenticated; the user enters the 5-digit PIN)
  → ECDH → temp keys → (temp SPAN) KEX Set echo / KEX Report echo → for each granted key: Network Key Get → Network
  Key Report → Network Key Verify (under the new key) → Transfer End. KEX Fail on any mismatch.
  - Timeouts TA1–TA5 10 s, TAI1/TAI2 240 s (`cc/src/lib/Security2/shared.ts`).
  - Callbacks for the application: grant security classes, enter the DSK PIN.
- DSK formatting (`core/src/dsk`) and QR parsing can follow with SmartStart.

Acceptance: include a real S2 device as S2 Authenticated with its PIN and control it; exclude it.

### Phase 6: CodeLogic library

- `ZwaveLibrary : ILibrary` like `MqttLibrary`: `config.zwave.json` (port or TCP host, timeouts, which classes to
  grant), lifecycle (open and start-up in Start, clean close in Stop), health check (port open, controller
  responsive).
- Key storage: generate the four network keys on first start, store them outside the plain config (CodeLogic
  secrets or a protected file), and never log them.
- Network cache (nodes, granted security classes, SPAN-relevant state that must survive restarts), events
  (node added/removed, value reports, TX failures), README, `docs/libs/zwave.md`, CHANGELOG.
- Switch `IsPackable` on, add the library to `release.yml`, `docs.yml` and `ci-tests.yml`.

## Backlog (after phase 6)

Multi Channel encapsulation, Transport Service (segmentation of large S2 frames), multicast/MPAN, S0
(`SecurityCC.ts`, `Manager.ts`), Wake Up and battery nodes, more CCs (Multilevel Switch/Sensor, Meter, Notification,
Configuration, Association), SmartStart and QR codes, Long Range (16-bit node IDs in AAD, LR security manager),
NVM backup, firmware updates, routing and health checks.

## Open questions for the owner

1. Which stick do you use for testing (500, 700 or 800 series, vendor)? It decides the start-up quirks.
2. Which S2 devices do you have for phase 4–5 tests, and is there an existing network (Z-Wave JS UI) whose keys we
   can import?
3. Do we need S0 for old locks, or is S2-only fine for the first release?
4. Long Range: needed for the first release?
