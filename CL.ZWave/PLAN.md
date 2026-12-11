# CL.ZWave: porting plan (full generic port of zwave-js, ordered basic → special)

## Context

`CL.ZWave` (branch `feat/cl-zwave`, commit 06a6f37) has the foundation: Serial API framing (`SerialFrameParser`,
`SerialMessage`) and the S2 crypto (`AesCmac`, `CtrDrbg`, `S2Kdf`, `X25519`, `S2Ccm`, 39 tests). The owner wants a
**complete but not device-specific** port of zwave-js (`../zwave-js`, MIT): no device config database, no compat flags.
Work is ordered **basic commands first, special commands later**, and the port needs a proper **listener** for the
COM port.

Owner decisions (2026-12-10):
- Test hardware: several or unknown sticks (500, 700, 800). Quirks are switched on by detected SDK version, never by
  device.
- **S0 is ported together with S2.**
- **Long Range is part of the basic tiers.**
- **Full generic interview:** node model, interview, value store and events. No device database.

**Status (2026-12-10):**

| Tier | State |
|---|---|
| A: communication core | done; live start-up verified on a 500-series stick |
| B: CC framework, encapsulation, core CCs | done |
| C: S2/S0 runtime | done; S2 verified live (node 11, S2 Unauthenticated) |
| D: node model, interview, cache | done; Association/AGI lifeline, Version/Battery/Wake Up interviewers |
| E: network management | done (mock-tested): inclusion, exclusion, S2/S0 bootstrapping, SmartStart, failed-node removal and replace, neighbor updates, routes, SUC, hard reset, learn mode (joining without keys) |
| F: application CCs | done; Z-Wave Protocol CC skipped (needs `SendProtocolData`), Long Range CC has no commands |
| G: library, docs, packaging | done: `ZWaveLibrary` with a `controllers` array (several sticks), per-controller key store, docs page, packable, in release/docs workflows |
| H: special and advanced | done: specialized CCs, OTA firmware update, diagnostics/RF region/powerlevel, raw NVM backup/restore (500/700/Ext), 500-series OTW. Open: 700/800 OTW via bootloader, NVM content conversion, Zniffer, watchdog, LR channel/shadow IDs |
| Device files (owner request, after H) | done: `<device>.json` + `<device>.app.json` read by generic engine types in `src/Devices` (repository, `DeviceFileHandler`, `FeatureRegistry` with `credentialSlots`, `ViewBuilder`/`GenericViewBuilder`, `WidgetActions`); collection for the owner's six devices in `CL.ZWave/devices` (outside the package); browser demo in `CL.ZWave/demoapp`. First interviews no longer clear user codes. Compat fixes (`compat`: Basic Set mapping, float encoding, no Supervision), optimized settings (`recommended` + `ApplyRecommendedAsync`), serial monitor with decrypted bytes: done |
Read-only identify (`ControllerIdentity.QueryAsync`) verified on a 500-series stick. Next: transaction queues,
waiters, recovery and the full start-up sequence (soft reset, node ID type).

## Architecture (namespaces = folders under `CL.ZWave/src/`)

| Folder | Content | zwave-js reference |
|---|---|---|
| `Transport/` | `IZWaveTransport` (Open/Close/WriteAsync/ReadAsync), `SerialPortTransport` (System.IO.Ports, 115200 8N1, DTR off, `BaseStream.ReadAsync`), `TcpTransport` (ser2net/ESPHome) | `serial/src/serialport/*` |
| `Serial/` | done: framing. New: `Host/` (listener, writer, command runner), `Api/<Category>/` typed messages, `MessageRegistry` | `serial/src/message`, `serial/src/serialapi/**`, `driver/SerialAPICommandMachine.ts` |
| `Core/` | `NodeId` + `NodeIdType` (1 or 2 bytes, **16-bit from day one**), `CommandClasses` enum, `NodeInfo` (CC lists with the 0xEF mark and extended 0xF1xx IDs, protocol info, NIF incl. LR), `TransmitOptions/Status`, `TxReport` (incl. LR fields), `MessagePriority`, `SecurityClass`, `ValueId` | `core/src/definitions/*` |
| `CommandClasses/` | CC framework + `Encapsulation/`, `Management/`, `Application/`, `Specialized/` | `cc/src/lib/*`, `cc/src/cc/*` |
| `Security/` | done: crypto. New: `SecurityManager2` (one for classic, one for LR), `SecurityManagerS0`, S0 crypto (AES-OFB and CBC-MAC built on `AesBlock`) | `core/src/security/*` |
| `Driver/` | `ZWaveDriver`: transaction queues, waiters, secure/transport-service send paths, dispatch of received CCs, recovery | `driver/Driver.ts`, `Queue.ts`, `Transaction.ts`, `MessageGenerators.ts` |
| `Controller/` | start-up, inclusion, exclusion, S2/S0 bootstrapping, network management | `controller/Controller.ts` |
| `Nodes/` | `ZWaveNode`, `Endpoint`, interview, value store, events, network cache | `node/Node.ts`, `driver/NetworkCache.ts` |
| root | `ZWaveLibrary : ILibrary`, `ZWaveConfig`, `ZWaveErrors` | `CL.Mqtt/src/MqttLibrary.cs` as the template |

### The listener and the send engine (`Serial/Host/`)

- **Read loop** (one task per open port): `transport.ReadAsync` → `SerialFrameParser.Push` (exists) → for each frame:
  - ACK/NAK/CAN → complete the single pending header waiter.
  - Data → `SerialMessage.Parse` (exists). A bad checksum or truncated frame gets **NAK**. Every valid frame gets
    **ACK at once**, as zwave-js `handleDecodeError` does (it ACKs even unknown and undecodable messages).
  - `Discarded` → log and ignore. This is the only re-sync (INS12350).
  - Valid messages go into a `Channel<SerialMessage>`. The read loop never runs handlers, so a slow handler
    cannot block ACKs.
- **Writer:** one `SemaphoreSlim` around `transport.WriteAsync`, shared by ACK/NAK from the read loop and the
  command runner.
- **Dispatcher task:** reads the channel.
  1. Responses go to the pending-response waiter, or are logged as unexpected.
  2. Requests go to message waiters (callbacks matched by function type + callback ID; ID 0 accepted, a firmware
     bug), then registered request handlers (`ApplicationUpdate`, `SerialApiStarted`, inclusion callbacks), then the
     CC pipeline for `ApplicationCommand` and `BridgeApplicationCommand`:
     transport-service reassembly → S2/S0 decrypt (decode error → Nonce Report) → unwrap encapsulation (OR the
     `EncapsulationFlags`) → partial-CC sessions → command waiters → node handler → events.
- **Command runner** (one Serial API command on the wire, `SerialAPICommandMachine` as an async method): write →
  wait ACK 1600 ms → wait response 10 s → wait callback. SendData waits 30 s for the callback and sends
  `SendDataAbort` at 20 s; a SendData response timeout falls through to the callback wait.
  - Retry rules from `Driver.executeTransaction`:
    - CAN: 3 attempts, 100 ms apart.
    - ACK timeout: 3 attempts.
    - NAK: dropped, no retry.
    - SendData `wasSent=false`: 3 attempts, 500 ms apart.
    - Jammed (status Fail with 0 tx ticks): 5 attempts, 1 s apart.
    - Node no-ACK: up to `maxSendAttempts` (3).
- **Transaction queues:** two `SortedList`-based queues, *immediate* and *normal*, ordered by `MessagePriority` and
  then creation time, each with a gate (controller unresponsive or jammed, sleeping node, poll spacing). Each
  transaction is an `async` method, replacing zwave-js message generators. It can hold the normal queue while waiting
  for a node report (`report` 1 s timeout) without holding the wire, so nonces and Supervision reports go out through
  the immediate queue meanwhile.
- **Waiters:** `WaitForHeader`, `WaitForMessage(predicate, timeout)`, `WaitForCommand(predicate, timeout)` are lists
  of TCS entries with timers that can be refreshed while partial or segmented reports arrive.
- **Recovery** (`handleFailedTransaction`):
  - Controller ACK timeout → soft reset → requeue; if the soft reset fails, reopen the port.
  - Callback timeout → soft reset once, then blame the node.
  - Node no-ACK → mark the node dead or asleep.
  - Unexpected `SerialApiStarted` → abort the command in flight and requeue.
  - Port closed unexpectedly → reopen after 1 s.

### Typed messages and CCs

- Serial API message:
  - A `record` per message with `Serialize(ctx)` and a static `Parse(raw, ctx)`.
  - An `ISerialApiCommand` (`ExpectsAck`, `IsExpectedResponse`, `IsExpectedCallback`, `Priority`, `NeedsCallbackId`).
  - `ISuccessIndicator` / `IMultiStageCallback`.
  - **Registration:** `MessageRegistry` is an explicit static table keyed by (type, function). There is no
    reflection, so the library stays trimming- and AOT-friendly. Unknown function types parse as the raw
    `SerialMessage`, never as an error.
- CC framework:
  - `CommandClassFrame` (raw: CC ID 1 or 2 bytes, command, payload, plus the NoOp, TransportService and Proprietary
    special cases from `CCRaw.parse`).
  - An abstract `CommandClass` base with node, endpoint and flags.
  - **Registration:** `CcRegistry` is a static table (ccId, command) → parser, plus each CC's implemented version.
  - Encapsulating CCs implement `IEncapsulatingCc` / `IMultiEncapsulatingCc`.
  - Get/Report pairing: `ExpectedResponse` + `IsExpectedResponse(received)`, including "check encapsulated".
  - Values: `ValueId(cc, endpoint, property, propertyKey)` with metadata.
  - Contexts: `CcParsingContext` / `CcEncodingContext` interfaces like `cc/src/lib/traits.ts`, **without
    `GetDeviceConfig`**. Every device-config branch listed in the research (Basic mapping, Configuration
    paramInformation, MultiChannel endpoint compat, Notification remapping, association overrides, `overrideQueries`)
    is left out on purpose.

## Tiers (each ends green with tests; basic → special)

### Tier A: communication core and controller start-up (incl. Long Range basics)

- Transport, listener, command runner, queues, waiters and recovery, as described above.
- Messages (Tier-1 Serial API):
  - `GetSerialApiCapabilities` (function bitmask: only send supported functions), `GetSerialApiInitData` (old caps
    bit meanings), `GetControllerVersion`, `GetControllerId`, `GetControllerCapabilities`, `GetProtocolVersion`.
  - `SerialApiSetup`: GetSupportedCommands with the bitmask shift before SDK 7.19.1, SetTxStatusReport,
    **SetNodeIdType**, Get/SetRFRegion, GetMaximumPayloadSize, **GetLongRangeMaximumPayloadSize**.
  - `SetSerialApiTimeouts`, `SoftReset`, `SerialApiStarted`, `SetApplicationNodeInformation`, `GetSucNodeId`,
    `GetNodeProtocolInfo` (LR-aware), `RequestNodeInfo`, and `ApplicationUpdateRequest` (NodeInfo received, request
    failed).
  - `ApplicationCommand`, `BridgeApplicationCommand`, `SendData`, `SendDataBridge`, `SendDataMulticast(Bridge)`,
    `SendDataAbort`, `IsFailedNode`, and the `TxReport` parser.
  - **LR basics:** `GetLongRangeNodes`, `GetLongRangeChannel`, and 16-bit node IDs after `SetNodeIdType`, set again
    after every `SerialApiStarted`.
- Start-up sequence (`Driver.initializeControllerAndNodes`, `Controller.queryCapabilities`, `identify`, `configure`):
  1. Open the port (10 attempts).
  2. Mode detection: a NAK probe. Bootloader or CLI is reported as an error for now.
  3. Capabilities, then RF configuration, then our NIF.
  4. Soft reset and `ensureSerialAPI` (wait for `SerialApiStarted`, else poll `GetControllerVersion` with
     2/5/10/15 s back-off).
  5. Node ID type, then identify, then the node list including LR nodes.
- 700-series ACK nibble workaround (`IgnoreAckHighNibble`, enabled after a soft reset on SDK ≥ 7.19).
- **Done when:** a live stick prints the home ID, own node ID, SDK, region and node list (classic + LR); a node can
  be pinged with a NoOperation frame.

### Tier B: CC framework, encapsulation and core CCs

- Framework (above), `NodeInfo` parsing, `CommandClasses` enum.
- Encapsulation:
  - Supervision v2: `sendSupervisedCommand`, session IDs, NoSupport fallback, replying to supervised Gets.
  - Multi Channel v4 and V1.
  - CRC16, Multi Command.
  - **Transport Service v2**, both directions (`TransportServiceMachine.ts`, `maybeTransportServiceGenerator`).
- Partial-CC sessions (`PartialCCSessionManager.ts`).
- Core CCs: NoOperation, Basic, Version, Manufacturer Specific, Z-Wave Plus Info, Application Status (busy →
  resend later), Device Reset Locally, Hail, Binary Switch.
- Send order: payload → Supervision → Multi Channel → CRC16 or security (`Driver.encapsulateCommands`).
- **Done when:** switch a non-secure device, read Version and Manufacturer Specific, and a Supervision round trip
  works against the mock node.

### Tier C: security runtime, S2 and S0 (keys known)

- `SecurityManager2` (SPAN/MPAN tables, sequence numbers, 500 ms previous-SPAN grace), **plus a second instance for
  Long Range** (16-bit IDs in the AAD).
- Security 2 CC:
  - Nonce Get/Report (SOS/MOS), Message Encapsulation and extensions (SPAN, MGRP, MPAN, MOS).
  - Decryption across granted classes, Commands Supported Get/Report.
  - S2 send path: Nonce Get when there is no SPAN or the class is wrong; verify-delivery race; one resend after a
    Nonce Report.
  - S2 multicast with singlecast follow-ups.
- `SecurityManagerS0` and Security CC (0x98): nonce table with 5 s nonce expiry, Nonce Get answered with immediate
  priority, Command Encapsulation (+ Nonce Get variant), Commands Supported. S0 crypto: AES-OFB + CBC-MAC, with the
  existing zwave-js `computeMAC` vectors.
- Network key import (S0, S2 Unauthenticated, Authenticated, Access Control, LR Authenticated, LR Access Control) so
  that existing networks work before inclusion exists.
- **Done when:** the mock-node S2 and S0 conversation tests pass (sync, collision, duplicate, resync), and a real
  device included elsewhere with the same keys can be controlled.

### Tier D: node model and the generic interview

- `ZWaveNode` / `Endpoint`: protocol info, listening/FLiRS/sleeping, status (alive/dead/asleep), supported CCs per
  endpoint with secure flags, and a value store (`ValueId` → value + metadata).
- Interview (`Node.interviewInternal`, no device config):
  1. ProtocolInfo → NodeInfo → CommandClasses.
  2. On the root endpoint: S2, S0, Manufacturer Specific, Version, Wake Up, Multi Channel endpoints, then the
     remaining CCs in the topological order of `determineRequiredCCInterviews`.
  3. Each endpoint, then Basic last.
- Lifeline and association by spec defaults: Association, Multi Channel Association, Association Group Info (group 1
  lifeline, AGI profile).
- Wake Up and sleeping nodes: a wake-up queue, sending the node back to sleep, Wake Up Interval.
- Battery.
- Network cache: nodes, granted security classes, interview stage, values. JSON in the library's data folder.
- Events: node added, removed, ready, dead, alive, asleep, awake; value updated; notifications.
- **Done when:** a full interview of a real switch and of a sleeping sensor survives a restart through the cache.

### Tier E: network management and secure bootstrapping

- Inclusion and exclusion:
  - `AddNodeToNetwork` (all modes, discovery timeout formula), `RemoveNodeFromNetwork` (status 0x05 quirk).
  - The Stop flow; including controllers.
- **S2 bootstrapping:**
  - KEX Get/Report/Set, Public Key Report (2 hidden bytes, 5-digit PIN), ECDH, temp SPAN, KEX echo.
  - Network Key Get/Report/Verify and Transfer End, KEX Fail.
  - TA1–TA5 and TAI1/TAI2 timeouts.
  - Application callbacks (grant classes, enter DSK).
- **S0 bootstrapping:** Scheme Get/Report, Network Key Set/Verify, with the temporary all-zero key.
- SmartStart:
  - DSK and QR code parsing (`core/src/dsk`, `core/src/qr`), provisioning list.
  - `AddNodeDSKToNetwork`, SmartStart listen, the 0x85/0x87 ApplicationUpdate types (classic + LR inclusion).
- Failed nodes: `RemoveFailedNode`, `ReplaceFailedNode`, `IsFailedNode`.
- Routes: `RequestNodeNeighborUpdate` (multi-stage callback), `GetRoutingInfo`, Assign/Delete (SUC) Return Route,
  priority routes (the `SetPriorityRoute` response quirk).
- Controller roles: `SetSucNodeId`, `HardReset`, `SetLearnMode` (join another network).
- **Done when:** a real S2 device is included as S2 Authenticated with its PIN, S0 inclusion works against the mock
  node, and exclusion and removal of a failed node work.

### Tier F: common application CCs (generic, spec-only)

Multilevel Switch, Binary Sensor, Multilevel Sensor (scales), Meter, Notification (event tables from the spec, no
remapping), Configuration (V3/V4 discovery only), Central Scene, Indicator, Protection, Clock, Time, Time Parameters,
Node Naming, Language, Alarm Sensor, Lock, Powerlevel, Inclusion Controller, Z-Wave Protocol / Long Range CC.

### Tier G: CodeLogic library, ready to release

- `ZWaveLibrary`, built on `CL.Mqtt/src/MqttLibrary.cs`:
  - Configure, Initialize, Start (open the port and start up), Stop.
  - Health check: port open, controller responsive, queue not stuck.
  - Config is `config.zwave.json`: port or TCP host, timeouts, the classes to grant, and the inclusion policy.
- Key storage: the six network keys are generated on first start, stored outside the plain config, and never
  logged.
- Docs, CHANGELOG, `docs/libs/zwave.md`. Switch `IsPackable` on and add the library to `release.yml`, `docs.yml`
  and `ci-tests.yml`.

### Tier H: special and advanced (after the first release)

- Specialized CCs: Door Lock (+ Logging), User Code, User Credential, Schedule Entry Lock, Entry Control, Barrier
  Operator, Color Switch, Sound Switch, Window Covering, Basic Window Covering, Thermostat*, Climate Control
  Schedule, Humidity Control*, Irrigation, Energy Production, Scene*.
- Firmware Update Meta Data (OTA) and controller OTW. **OTA done** (CC v8, `UpdateFirmwareAsync`, `FirmwareFile`); OTW done for 500 series (`FirmwareUpdateOtw500Async`), 700/800 bootloader open.
- NVM (`nvm/` folder: backup and restore). **Raw backup/restore done** (`ZWaveDriver.Nvm.cs`); content conversion (`nvmedit`) open.
- Diagnostics: `GetBackgroundRssi`, `SendTestFrame`, `SetRFReceiveMode`. **Done** (`ZWaveDriver.Diagnostics.cs`).
- Power and region: powerlevel sub-commands, region info. **Done** (8/16-bit TX power, LR max TX power, supported regions, region info, set region without the soft reset).
- LR extras: Set LR channel, max TX power, shadow node IDs.
- Watchdog, `EnterBootloader` and the bootloader/CLI parsers, `Shutdown`.
- Manufacturer Proprietary (generic only).
- Zniffer.

### Tier I: state database (after the first release; owner request 2026-12-11)

Goal: every value has a known freshness, and the library brings stale state back to the truth by itself, on
start-up, after the stick was gone, and for devices that do not report on their own. Built on what exists:
the node value store, the network cache, `RefreshValuesAsync` per CC, the wake-up hook, the `Poll` priority.

1. **Value state (done).** Each stored value gets `UpdatedAt` (when last set), `Source` (`Report`, `Poll`, `Refresh`,
   `Cache`, `Set`) and `Confirmed` (false for values loaded from the cache or set but not yet reported back).
   `ZWaveNode.GetState(valueId)` returns value plus state; the cache keeps `updatedAt`, so the age survives a
   restart. Events: `ZWaveValueChangedEvent` gains the source; a new `ZWaveValueConfirmedEvent` when a cached
   value is confirmed unchanged (so a page can drop a "not confirmed" mark without a value change).
2. **Refresh round on connect (done)** (config `refreshOnConnect`, default on). After start-up and after every reconnect:
   - listening and FLiRS nodes: one node at a time, at `Poll` priority, run each CC's `RefreshValuesAsync`
     (the "dynamic" values only, as zwave-js `refreshValues`); a node that does not answer is marked dead;
   - sleeping nodes: the refresh is queued and runs at the node's next wake-up (with the wake-up queue);
   - progress event `ZWaveRefreshEvent` (node, done/total) and a `RefreshAsync(nodeId?)` API for on demand.
3. **Polling, opt-in (done; `"poll": [{value, seconds}]` list, no per-CC default).** A device file value or parameter may carry `"poll": <seconds>`; the controller config may
   set a default for all values of a CC (e.g. Meter). A poll is skipped when the value was updated (by any
   source) within the interval: devices that report are never polled. Never for sleeping nodes. A minimum
   interval (60 s) and a global budget (max polls per minute) protect the radio.
4. **Health (done).** Mains nodes silent for `healthMinutes` (default 60) get a NoOperation ping at `Poll` priority;
   status events follow. A dead node is pinged with back-off, and its values are marked unconfirmed until it
   answers again.
5. **Demo (done; per-value poll settings are not shown).** Value age ("2 min ago") and an "unconfirmed" mark on cards; a refresh button per node and a
   "Refresh all" with progress; the poll settings shown per value.

Tests: mock network with a fake clock: refresh order and priority, wake-up queueing, skip-if-fresh polling,
budget, health pings and dead/alive, cache round-trip of `updatedAt`, reconnect triggers a refresh.
Live: restart the demo, pull and re-plug the stick, check values are confirmed and nothing floods the network.

## Testing

- **Unit tests** per message and CC: zwave-js `*.test.ts` frames as byte vectors, spec examples, and node:crypto
  cross-checks (`tests/ZWave.Tests/Vectors/gen-s2-vectors.mjs`, extended for S0 and S2 frames).
- **Mock controller + mock node** (`tests/ZWave.Tests/Mocks/`, after zwave-js `packages/testing`):
  - An in-memory `IZWaveTransport` that answers Serial API commands.
  - Simulated nodes that run *our* CC codec and their own security managers.
  - Tiers A–E are proven end-to-end without hardware: retries, NAK/CAN, timeouts, recovery, interview,
    S2/S0 sync and bootstrapping.
- **Live tests** skip unless `CL_ZWAVE_TEST_PORT` is set (optional `CL_ZWAVE_TEST_S2_KEYS`, `CL_ZWAVE_TEST_NODE`).
  They run per tier on whichever stick is present.
- Build gate on every commit:
  - `dotnet build CL.ZWave/CL.ZWave.csproj -c Release` with 0 warnings.
  - `dotnet test tests/ZWave.Tests -c Release` and the same with `-p:CodeLogicFromNuGet=true`.

## Conventions

- `Result<T>` with `ZWaveErrors` codes for expected failures; throw only for bugs. Cancellation is Unavailable.
- Every ported type names its zwave-js source in `<remarks>`.
- README credits zwave-js (MIT).
- Commit locally per tier step; never push without the owner's go-ahead.

## Verification

1. After Tier A: run the live start-up test against a stick and compare the home ID and node list with what
   another controller shows (e.g. Z-Wave JS UI).
2. After each later tier: its mock end-to-end suite plus its "done when" live check.
3. Before Tier G sign-off: run the full suite in both CodeLogic modes, then a soak test: 1 h of polling and
   switching with S2 devices, checking for no stuck queue and no unexplained resyncs.
