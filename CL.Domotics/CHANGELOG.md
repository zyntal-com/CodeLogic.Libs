# CL.ZWave — Changelog

All notable changes to **CodeLogic.ZWave** are documented here. Versions follow
[Semantic Versioning](https://semver.org/).

## 5.0 Zigbee (unreleased)

- **Zigbee networks**, ported from zigbee-herdsman 11.4.2: sticks of Silicon Labs (EmberZNet 7.4 or later) and Texas Instruments (Z-Stack
  3.x.0, 3.0.x and 1.2), over USB or TCP. Devices join, are read, sleep, leave and are replaced. Tested against simulated sticks only.
- The guide "Add a controller" keeps the network on a Zigbee stick, makes a new one, or takes over a backup of Zigbee2MQTT or Home Assistant.
- Backups of Zigbee networks in the open coordinator backup format, at every start and once a day.
- `ZigbeeManufacturer`: hooks for what a manufacturer does in its own way. CL.Domotics itself knows none.
- `IWhiteLight` and the function `setColorTemperature`, for both protocols where a device has it.
- **Changed:** `IZWaveTransport` is `IByteTransport`, and the transports are in `CL.Domotics.Transport`.
- **Fixed (Z-Wave):** when a second key of a keypad was used while its status was being read, the old status stayed.
- Not included: Green Power, touchlink, firmware updates of devices, alarm keypads, PIN codes, weekly schedules.

## 5.0 command class parity (unreleased)

Every command class was compared with zwave-js, both what it sends and what it does. All 69 classes that zwave-js
implements are here, with the same versions and commands, and 8 more. Product-specific behaviour is not part of this.

### Security

- Commands that come with less security than the node was granted are dropped. They were accepted, so a plain, forged
  report could change the state of an S2 device.
- An interview no longer forgets a node's security class when one answer gets lost.
- A command for a node that was included with S2 or S0 fails with `zwave.security_not_initialized` when the network key for
  it is missing. It was sent in plain, where anyone could read it: a door code, for one.

### Added

- **The controller answers other nodes:** Z-Wave Plus Info, Version, Manufacturer Specific, supported command classes, time,
  associations, AGI, Indicator and Powerlevel. Before, such questions got no answer.
- **Groups:** `SetGroupValueAsync` and `SendToGroupAsync` control several nodes, or all, with one multicast or broadcast,
  also encrypted with S2. The result says what happened per node.
- **Access control:** `GetAccessControl` gives one API for users, codes and other credentials on locks, for both User Credential
  and User Code, with `ZWaveAccessControlEvent` for changes. New option `lookupUserIdInNotificationEvents`, off.
- **Firmware of the stick:** `UpdateControllerFirmwareAsync` updates 700/800-series sticks through their bootloader and 500-series
  sticks as before. A stick found in its bootloader is started again (`bootloaderMode`); `Mode` tells what it runs.
- **NVM conversion:** `RestoreNvmAsync` restores a backup from any 500, 700 or 800-series stick on any other. `EditNvmAsync`
  changes single values. `CL.ZWave.Nvm` reads, writes and converts backup files.
- **Joining another network:** `JoinNetworkAsync` lets another controller include this one, with S2 or S0. The received keys go
  to `keys-<homeid>.json`; `keys.json` is not changed. `Dsk` is what the other user enters, `ZWaveNetworkJoinedEvent` tells how
  it ended. `keys.json` gets a new entry `LearnModePrivateKey`, which belongs to the DSK.
- **Leaving it again:** `LeaveNetworkAsync` lets the other controller exclude this one; `ZWaveNetworkLeftEvent` tells how it ended.
- Transmit reports (route, signal strength and time of each frame) are switched on at every connect, for sticks that need it.
- **Controller commands:** `GetLongRangeChannelAsync` and `SetLongRangeChannelAsync`, `StartWatchdogAsync` and
  `StopWatchdogAsync`, and `ShutdownAsync` before the stick is unplugged.
- **Command classes that zwave-js does not have**, built from the public Z-Wave specification: HRV Status and HRV Control
  (heat recovery ventilation), Schedule (versions 1 to 4), Simple AV Control, and for old devices All Switch, Pulse Meter,
  Move To Position Window Covering and Sensor Configuration. Not tried on real devices. Nodes that were interviewed before
  need a new interview to get their values.
- **Device libs:** `DeviceHandler.GetDefinition` gives a device its own version of a command class: extra commands, another way to
  set, read or interview it, or a class of the manufacturer. Its values work like all others, also with `SetValueAsync` and in
  groups. Other devices keep the standard version. Security and wrapper classes are locked, and encryption cannot be turned off.
- **Devices as classes:** `GetDevice` gives a `Device` for every node, with `Info`, `Settings` (by name, checked before they are
  sent) and `Functions` that an application can list and run. `GenericDevice` is for devices that no class knows. Derive from
  `Device` for your own.
- **For home automation applications:** `GetDevices`, `FindDevice` by name, `GetAll<ISwitch>`, and names that are kept. Devices belong to
  objects of the home (`zwave.Objects`): a tree of buildings, floors and rooms, with icons, colours and a summary for each (`GetSummary`).
  `device.States` has what a device is now under the same names for every device, with one event per change
  (`ZWaveStateChangedEvent`) and one for buttons (`ZWaveButtonEvent`). `RunAsync` and `RunForAllAsync` run functions by name, for a device,
  a part of the home or all, and do not wait for sleeping devices. `AddDeviceAsync`, `RemoveDeviceAsync` and `ReplaceDeviceAsync` do the whole job in one call.
  Example: `samples/ZWave.HomeAutomation`.
- A device that a newer device package knows gets its class and its settings at the next start. `checkForNewDevices` tells when there
  is a newer package; off by default.
- **What devices can do, as contracts:** `device.As<IThermostat>()`, and `ISwitch`, `IDimmer`, `IColorLight`, `ICover`, `ILock`, `ISiren`,
  `IMeter`, `ISensor`, `IDetector`, `IButtons` and `IBattery`. They work for every device, also unknown ones, and each endpoint has its own.
  `Functions` has the same by name (`turnOn`, `setLevel`, `setTemperature` ...).
- **Settings** know what they are for (`Settings.For(SettingPurpose.AutoOff)`), which firmware has them (`When`), values with gaps, and
  whether they are hidden or can destroy something. `DeviceInfo` has the manual, instructions, and names of buttons and endpoints.
- **`DeviceQuirks`:** 24 options for devices that break the rules, such as missing or faulty command classes, old alarm numbers and swapped
  endpoints. `Answer` answers a question for a device that answers it wrongly.
- Parameters whose answer got lost in the interview are read once more.
- The network cache keeps the firmware versions. For a cache of an earlier version each device is asked once.
- **Devices as JSON:** `DescribeDevices` gives every device of the network as plain data: what it is, its settings, functions and
  views. With `devicesFile` each controller keeps it in `devices.json`, for applications in other languages. Off by default. No live
  values, no codes.
- `RawCommand` sends any command as bytes and can wait for an answer.
- `FirmwareFile.Register` adds firmware file formats.
- `ValueMetadata.MinLength` and `MaxLength` for codes and hex colors.
- `ScanConfigurationParametersAsync` finds the parameters of devices with Configuration version 1 or 2.
- The controller's own associations are kept in the network cache.
- **Events:** `ZWaveNodeNotificationEvent` (low battery, dimming by a button, users and credentials changed on a lock, link
  tests) and `ZWaveIdentifyRequestedEvent`; `ZWaveDriver.NodeNotification` and `IdentifyRequested`.
- **Options:** `refreshStaleValues` and `advertiseNodeInformation`, both on. The second one writes to the stick.
- A set that nobody confirmed is read back (`VerifyDelay`, `VerifyDelayFast`).
- A device that was reset is removed from the network. Nodes that another controller adds are secured and interviewed.
- Z-Wave Protocol (0x01) and Long Range (0x04) commands, for reading traces.
- The controller joins the association group that sends Central Scene or Entry Control commands.
- `IPartialReport`: reports split over several frames are merged. Only the first frame was used, which cut off long
  parameter names and association lists.
- The network cache keeps value metadata and more value types, so labels, ranges and parameter formats survive a restart.

### Changed

- **Breaking: no more JSON device files.** `DeviceRepository`, `deviceFolders`, `DeviceFile`, `FeatureRegistry` and the folder
  `CL.ZWave/devices` are gone. The six devices are classes in the new package CodeLogic.ZWave.Devices: install it and call
  `zwave.UseDevices()` before Start. Turn a file of your own into a class that derives from `Device`.
  - `node.DeviceFile` → `node.GetDevice<LC13>()` or `GetDevice(nodeId)`; `GetFeature<CredentialSlotsFeature>("slots")` →
    `GetDevice<MiniKeypadRfid>().Slots`.
  - `ZWaveFeatureEvent` → `ZWaveDeviceEvent`, `driver.FeatureEvent` → `driver.DeviceEvent`; `Feature` is now `Source`.
  - `WidgetAction`: the kind `Feature` is now `Function`, with the name in `Function`.
  - `DeviceFileHandler` → `Device`, which has `Recommendations` and `ApplyRecommendedAsync`; `DeviceCompat` → `DeviceQuirks`;
    `BasicSetMapping` and `BasicSetMapper` → `BasicSetMeaning`; `FloatEncoding` and `FloatEncodingOverride` → `NumberEncoding`.
  - Gone with the files: `DeviceFileReader`, `DeviceFileError`, `DeviceAppFile`, `IDeviceFeatureType`, `FeatureEventArgs`,
    `FeatureActionResult`, `FeatureMessage` and `FeatureJson`.
- **Breaking:** `SecurityManager2.TempKeys` is a `ConcurrentDictionary`: it is read while frames are received.
- **Breaking:** the reader for Aeotec's firmware updaters (`.exe`, `.ex_`) is in CodeLogic.ZWave.Devices too, and
  `FirmwareFileFormat.Aeotec` is gone. `UseDevices()` turns it on.
- `ZWaveDriver.NetworkJoined` comes after the key exchange, or after 30 s when the other controller starts none.
- A supervised command gets `Fail` or `NoSupport` when that is the truth. It was always answered with success.
- A node without Version CC is assumed to have the newest version of each class, as in zwave-js.
- Multilevel Switch is not offered next to Window Covering. Basic is tried when nothing better exists.
- The device ID keys of Manufacturer Specific are `SerialNumber` and `PseudoRandom`.
- `BatteryReport` keeps the last level when the device only says "low".

### Fixed

- **Settings that are a part of a parameter:**
  - A part with more than one bit has a sign unless it is unsigned, as in zwave-js: -1 can be set and is read as -1.
  - The parts a parameter has follow the firmware once that is known, and after a firmware update. Parts that only some
    versions have were left out, and written as 0 with the next change of another part.
- Parameters of 3 bytes are written with 3 bytes.
- The firmware version has its patch number when the device tells it (Version CC version 3), so settings, fixes and device
  classes for e.g. 1.0.24 to 1.0.26 apply.
- A battery device whose wake-up interval could not be read in the interview gets this controller as the destination of its
  wake-up notifications when it is next seen awake. The interval is never guessed.
- Lifelines: a device class can ask for an association with endpoint 0 (`DeviceAssociation.EndpointOnly`), and the endpoint
  association on the root no longer replaces a node association that the class asks for.
- Locks with User Code CC:
  - When a change was sent and reading it back failed, the result is `ErrorUnknown`, not an error that reads as "nothing happened".
  - Deleting all codes without Supervision reads one known code back before it counts as done.
  - Reading all users forgets the stored ones that a lock with bulk reports no longer has.
- A damaged network cache or names file gives its error instead of an exception at start.
- A handler of `JoinNetworkFinished`, `NetworkJoined`, `NetworkLeft` or `LeavingNetworkFailed` that throws no longer stops the rest.

- **Door Lock:** a target mode of 256 wrapped to 0 and unlocked the door. Values out of range are refused, here and in
  all other classes. Lock settings can be written.
- **Notification:** the lock state follows Access Control events, "idle" resets only what is active, and "all user codes
  deleted" clears the stored codes.
- **Central Scene and Entry Control:** repeated commands are raised once. A held key whose release got lost is released.
- **Thermostat and Humidity setpoints:** a value was always sent as Celsius; it goes out in the unit the device uses.
- **Protection:** setting one of `local` and `rf` reset the other, and timeouts in minutes were off by one.
- **User Code and User Credential:** codes are read again after an incomplete walk, and removed users disappear.
- **Configuration:** versions 1 and 2 keep the size of a parameter.
- **Switches:** 255 ("last level") is sent as 255 and not stored as a level.
- A command that a device works on for long, like moving a blind, no longer blocks the commands to other nodes.
- **Long Range:** the stick was never switched to 16-bit node IDs, so commands to Long Range nodes went to a wrong ID. It is
  switched at every start in a Long Range region, and again after the stick restarted on its own.
- A stick without its own protocol version (500 series) did not answer when a node asked the controller for its version.
- **Interviews that were cut off** (the application stopped, the stick was unplugged, the node stopped answering) marked the
  node as complete, with the missing values never read. They continue later now. A node that was affected needs a new interview
  (`reinterviewOnStart`).
- When a battery device did not report its wake-up interval during the interview, 6 hours were written to it. It is asked three
  times now, and then left as it is.
- S2 nodes were asked without encryption for command classes they also support without it, and the plain answer was dropped.
- An S2 key exchange with a public key that gives a predictable secret is refused.
- Long Range nodes get frames up to their own maximum size, and a frame just too long for an explorer frame is sent without it.
- A busy node is asked again after the time it names; a node that rejects a command gives an error at once.
- After a reconnect, the health, polling and refresh loops of the old connection stop.
- Many smaller differences in optional fields, reserved values and stored states.

## 5.0 dependency updates (December 2026)

- Upgrade System.IO.Ports from 11.0.0 to 11.0.1.

## 5.0 (unreleased)

First release. Targets **.NET 11** (`net11.0`) and **CodeLogic 5.0**. The protocol logic is ported from
[zwave-js](https://github.com/zwave-js/zwave-js) (MIT), without its device configuration database. Device knowledge
comes from JSON device files that the application supplies.

### Added

- **Value state:** each stored value has `UpdatedAt`, `Source` and `Confirmed` (`ZWaveNode.GetState`), kept in the
  network cache. Values from the cache are unconfirmed until the node reports them: `ZWaveValueConfirmedEvent` for the
  same value, `ZWaveValueChangedEvent` (now with `Source`) for a different one.
- **Options:** `reinterviewOnStart` (interview every node from scratch after start-up), `skipSleepingOnStart` (leave
  battery devices out of the start-up interview), `polling` and `pollsPerMinute`. A node waiting for a wake-up shows
  `WaitingForWakeUp`.
- **Polling (opt-in):** a device file can list values under `poll` with an interval (60 s at the least). With `polling`
  on, due values are read at the lowest priority within the per-minute budget; values updated within the interval,
  sleeping nodes and dead nodes are skipped. The network cache now keeps list values (supported sensor types, scales).
- **Views:** `BoundValue.State` carries each value's `ValueState`, so a UI can show its age and whether it is confirmed.
  The demo shows "2 min ago" and an "unconfirmed" mark on its cards, a Refresh button per node and "Refresh all".
- **Demo:** a Mesh page (own SVG graph, findings, link test, heal with a schedule that lives in the demo), a Batteries page and a proper top menu with links to the project.
- **Mesh:** route statistics from transmit reports (`ZWaveNode.Statistics`), neighbour tables (`RefreshNeighborsAsync`),
  moved-node detection (`MoveSuspicion`, `ZWaveNodeMovedEvent`), `AnalyzeMesh` with findings and suggested actions,
  `TestLinkAsync` and `HealNetworkAsync` (no timer in the library). All kept in the network cache.
- **Wake-up timeout:** an interview waits two wake-up intervals (24 h when unknown) for a sleeping node, then marks it
  dead instead of waiting for ever. When the node wakes, it is alive again and its interview continues.
- **Health:** `healthMinutes` (default 60, 0 is off): a node that can be reached and was silent that long gets a No Operation ping at the lowest priority. No answer marks it dead and its values unconfirmed; dead nodes are pinged with back-off and refreshed when they answer. `ZWaveNode.LastSeen` is new.
- **Refresh:** `RefreshAsync` reads the changing values of one node or all nodes at the lowest priority, sleeping nodes
  at their next wake-up (`ZWaveNodeRefreshedEvent`). The controller option `refreshOnConnect` (default on) does it
  after every connect.
- **Library:**
  - `ZWaveLibrary` with any number of controllers, configured as the `controllers` array in `config.zwave.json`.
    Each entry is a serial port or a serial-over-TCP bridge and is reached with `Controller(name)` or
    `Controller()` (the default).
  - `ZWaveController` per stick: network keys in `<name>/keys.json` (created on first start), its own network
    cache, background reconnect and health.
  - Events on the CodeLogic event bus, each carrying the controller's name: `ZWaveControllerReadyEvent`,
    `ZWaveControllerLostEvent`, `ZWaveNodeReadyEvent`, `ZWaveNodeStatusEvent`, `ZWaveValueChangedEvent`,
    `ZWaveValueNotificationEvent`, `ZWaveNodeAddedEvent`, `ZWaveNodeRemovedEvent` and `ZWaveFeatureEvent`.
  - `ZWaveLibrary.LogWritten` and `ZWaveController.LogWritten`: every log line of a controller, for live log views.
  - **Serial trace:**
    - One decoded line per frame (`SerialApiHost.FrameTraced`) and per node command after decryption
      (`ZWaveDriver.CommandTraced`), through `SerialTraceDecoder`. A command line ends with the command's plain
      bytes (`CommandClass.ReceivedBytes` for received ones), so encrypted payloads can be checked by hand.
    - Network keys never reach the trace: key properties show as `(hidden)`, and S0/S2 commands carry no bytes.
    - Live through `ZWaveLibrary.SerialTraced` / `ZWaveController.SerialTraced`.
    - Written to `logs/zwave-serial-<name>.log` with the controller option `serialLog`.
  - A controller without a configured port stays idle and reports `Degraded`.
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
  - `ZWaveDriver`: a priority queue, automatic encapsulation and report waiting.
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
  - `ZWaveDriver.BackupNvmRawAsync` and `RestoreNvmRawAsync` (destructive), with chunked transfer and progress; the
    radio is off meanwhile and the controller restarts afterwards. The low-level `ExternalNvm*` methods are public too.
  - `ZWaveDriver.FirmwareUpdateOtw500Async`: OTW update of 500-series controllers. See above for the
    700/800 series.

- **Network maintenance:**
  - `ZWaveDriver.RequestNodeNeighborUpdateAsync`, `GetNodeNeighborsAsync` and `RebuildNodeRoutesAsync`.
  - Assign and delete (SUC and priority) return routes; `SetPriorityRouteAsync` (with the 8-bit node ID
    workaround), `RemovePriorityRouteAsync` and `GetPriorityRouteAsync`.
  - `SetSucNodeIdAsync`, `IsFailedNodeAsync`, `HardResetAsync`.
  - `ReplaceFailedNodeAsync`, with S2/S0 bootstrapping of the replacement.
  - Learn mode: `BeginJoiningNetworkAsync`, `StopJoiningNetworkAsync`, `NetworkJoined`, `JoiningNetworkFailed`.
  - New error codes: `zwave.argument_invalid`, `neighbor_update_failed`, `route_failed`, `rebuild_routes_failed`,
    `set_suc_failed`, `replace_failed_node_failed`, `join_network_failed`.
- **Inclusion Controller CC (0x74):** Initiate and Complete commands.

- **OTA firmware updates:**
  - Firmware Update Meta Data CC (v8, all commands, interviewer).
  - `ZWaveDriver.UpdateFirmwareAsync` for one or more targets: the fragment size follows the payload limit minus
    encapsulation, CRC-16 per fragment, progress and finished events, the Status Report wait time, resume and
    non-secure transfer, `AbortFirmwareUpdateAsync`, and a new interview afterwards.
  - The controller answers meta data, request and prepare queries as a target that cannot be updated.
  - `FirmwareFile` reads .bin, .hex (Intel HEX), .ota/.otz, .gbl, Aeotec .exe updaters and ZIP archives with one
    firmware file. Encrypted .hec files are rejected.
- **Controller diagnostics:**
  - `GetBackgroundRssiRequest`, `SetRFReceiveModeRequest`, `SendTestFrameRequest`.
  - SerialApiSetup TX power (8 and 16 bit), Long Range maximum TX power, supported regions, region info and set
    region.
  - `ZWaveDriver` wrappers: `GetBackgroundRssiAsync`, `SetRFReceiveModeAsync`, `SendTestFrameAsync`,
    `Get/SetPowerlevelAsync`, `Get/SetMaxLongRangePowerlevelAsync`, `Get/SetRFRegionAsync`,
    `GetSupportedRFRegionsAsync` and `GetRFRegionInfoAsync`.

- **Device files:**
  - **Two JSON formats:**
    - `<device>.json` for the driver: product match with firmware ranges, interview skip, user code handling,
      lifeline groups, parameters (partials, firmware ranges), value metadata overrides and presets, wake-up
      queries, features.
    - `<device>.app.json` for applications: views of generic widgets.
  - **Loading:**
    - `DeviceFileReader` validates both formats and reports every problem with its JSON path.
    - `DeviceRepository` loads application folders: the first folder wins, then the most specific match.
    - Configured with `deviceFolders`, or through `ZWaveLibrary.DeviceRepository` and
      `ZWaveDriverOptions.DeviceRepository`.
  - **Applying a file:** `DeviceFileHandler` applies it to matching nodes. Interviewers read its overrides through
    `ICcInterviewContext.Device` (`IDeviceInterviewOverrides`).
  - **Compat:** device quirks fixed by kind, each option generic code in `CL.ZWave.Devices.Compat`:
    - `basicSet` (`report`, `binarySensor`, `event`): how Basic Set from the device is read (zwave-js `mapBasicSet`).
    - `floatEncoding { precision, size }`: the one number encoding a device accepts in setpoints (zwave-js
      `overrideFloatEncoding`).
    - `supervision: false`: no Supervision for devices that answer it wrongly.
    - Used by the MultiSensor 6 (`basicSet: binarySensor`) and the AC301 (`floatEncoding`, `supervision: false`) files.
  - **Optimized settings:** `recommended { value, reason }` on parameters and values.
    - `DeviceFileHandler.Recommendations` and `ApplyRecommendedAsync` (writes only what differs).
    - The `recommendations` widget, added to every device page that has some, and `WidgetActionKind.Recommended`.
    - The six files got descriptions for every parameter, and recommendations.
  - **Features:** generic types in `FeatureRegistry`, which applications can extend. Features report events through
    `ZWaveDriver.FeatureEvent`. The first is `credentialSlots`,
    User Code slots for tags or codes, including the Mini Keypad RFID learn flow with raw bytes.
  - **Views:**
    - `ViewBuilder` resolves app files against node values; `GenericViewBuilder` covers nodes without one.
    - `WidgetActions` routes writes, reads and feature actions.
    - Controller access: `ZWaveController.GetViews` and `InvokeAsync`.
  - **Collection and demo (repository only, not in the package):**
    - `CL.ZWave/devices` holds the files for six devices, converted from the zwave-js database, plus JSON Schemas
      and a format guide.
    - `CL.ZWave/demoapp` draws the views in a browser, read-only by default.
- **Device handlers:** `DeviceHandler`, `DeviceDefinition`, `DeviceMatch` and `DeviceId` are for device-specific C#
  code, checked before device files.
  - Hooks: interview skip, after-interview step, command interception, wake-up, interview overrides, value mapping
    (`MapValues`), outgoing commands (`OnSendingCommand`) and `UseSupervision`.
  - Registered through `ZWaveLibrary.Devices` or `ZWaveDriverOptions.Devices`.
- **User Code CC:**
  - `UserCodeReport.RawCode` holds the bytes as received; `UserCodeSet.Raw` sends a Set with exact bytes.
  - A first interview no longer deletes all user codes, unlike zwave-js. Turn that on with
    `UserCodeCc.ClearUserCodesOnFirstInterview`, or with `interview.userCodes: "clear"` in a device file.

### Fixed during development

- **Configuration writes:**
  - Parameters were sent with the smallest size that holds the value, not their real size (e.g. 600 in 2 bytes for
    a 4-byte parameter); devices ignore such Sets. The size and format come from the device or the device file now.
  - Partial (bit field) parameters could not be written. They are written as the whole parameter, combined with the
    stored values of the other fields; when a field was never read, the write is refused instead of zeroing it.
  - Reports of parameters with bit fields are stored as their fields, as in zwave-js.

- **Wake-up interval:** it could only be read. It is now writeable like other values (Wake Up Interval Set with the
  controller as the node to notify).
- **Basic mapping:** Basic commands were mapped onto the first supported CC that takes Basic values, so a sensor
  with Binary Sensor support had any Basic Set stored as its sensor state. They are now read as zwave-js reads them:
  a Basic Report is mapped onto the CC the device class stands for, and a Basic Set is the Basic current value.
  Devices that mean something else use `compat.basicSet`.
- **KEX Fail codes:** `KexFailType` values now match the specification. They were shifted in the first codec.
