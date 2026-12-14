# CL.ZWave device files

This folder is a collection of device files for applications that use CL.ZWave. The library itself contains no
device files. It contains the generic engine that reads them (`CL.ZWave/src/Devices`). An application points the
driver at one or more folders like this one:

```csharp
var repo = DeviceRepository.Load("my-devices", "path/to/CL.ZWave/devices"); // the first folder wins
var driver = new ZWaveDriver(host, new ZWaveDriverOptions { DeviceRepository = repo });
// or with the library: "deviceFolders": [ "my-devices", "devices" ] in config.zwave.json
```

Each device has two files in a folder per manufacturer:

| File | Read by | Contains |
|---|---|---|
| `<manufacturer>/<device>.json` | the driver | which products it matches, interview adjustments, parameters, associations, value overrides, wake-up queries, features |
| `<manufacturer>/<device>.app.json` | applications | views made of generic widgets (switch, sensor, thermostat, parameters, credential slots, ...) |

Nodes without a file still work: the driver follows the Z-Wave specification, and `ViewBuilder` builds a generic view
from the node's values.

The JSON Schemas in `schema/` give editors completion and checks; the files refer to them with `$schema`.
`manufacturers.json` lists the manufacturer IDs used here. Files in this root folder and in `schema/` are not device
files.

## `<device>.json`

```json
{
  "$schema": "../schema/device.schema.json",
  "id": "wintop/mini-keypad-rfid",
  "manufacturer": "Wintop",
  "name": "Mini Keypad RFID",
  "match": [ { "manufacturerId": "0x0097", "productType": "0x6131", "productId": "0x4501" } ],
  "interview": { "userCodes": "leave" },
  "associations": [ { "group": 1, "label": "Association", "maxNodes": 5, "lifeline": true } ],
  "parameters": [ { "number": 2, "label": "Feedback Time", "size": 1, "unsigned": true, "default": 15 } ],
  "features": [ { "type": "credentialSlots", "id": "slots", "slots": { "from": 1, "to": 10 } } ]
}
```

- **`id`** is `<folder>/<file name>` and must match where the file is.
- **`match`** lists the products, using the Manufacturer Specific IDs (hex strings or numbers).
  - `productType` and `productId` may be left out, to match any.
  - `firmware: { "min", "max" }` limits a match to a firmware range.
  - **Precedence:** the earliest folder wins, then the most specific match.
- **`interview`** adjusts the interview:
  - `skip`: command classes the interview leaves out.
  - `userCodes`: what the first interview does with the codes on a lock or keypad. `leave` (the default) neither
    reads nor deletes them, `query` reads them all, `clear` deletes them all (the zwave-js behaviour).
  - `readParameters` (default true): read the file's parameters after the interview. Configuration CC version 1
    and 2 devices cannot list their parameters themselves.
- **`associations`**: groups with `lifeline: true` are where the controller adds itself, also on devices without
  Z-Wave Plus.
- **`parameters`** give configuration parameters their label, description, range, default, unit and named
  `options`.
  - `bitMask` describes one part of a parameter (partial parameter).
  - `size` is 1, 2 or 4 bytes; 3 for the few devices that use it.
  - `firmware: { "min", "max" }` limits a definition to firmware versions. Two definitions of one parameter must not
    overlap.
- **`recommended: { "value", "reason" }`** on a parameter, or on a `values` entry (e.g. the wake-up interval): the
  setting that makes the device work well with CL.ZWave, and why. Leave it out where the default is fine.
  - Applications show it with the setting, and every device with recommendations gets an "Optimized settings" widget
    that writes the ones that differ ("load optimized settings").
  - The value must fit the parameter: within `min`/`max`, the bit mask, and the options when manual entry is off.
- **`values`** adjust single values:
  - `metadata` overrides label, range, unit, states or `writeable`, e.g. a setpoint range the device cannot report.
  - `preset` stores a value before the interview, and the interviewer trusts it. Example: the supported setpoint
    types of a thermostat that answers wrongly.
- **`poll`**: `[{"value": {...}, "seconds": 300}]`. Values read at an interval for devices that do not report them. It does
  nothing unless the controller option `polling` is on, never applies to devices that sleep, and skips a value that was
  updated within the interval. 60 seconds is the shortest interval.
- **`queryOnWakeup`**: values read every time the device wakes up. Some thermostats show an error without it.
- **`compat`**: fixes for devices that do not follow the specification. Each option names a kind of mistake, not a
  device, so every device that makes it uses the same option:
  - `basicSet`: how Basic Set commands from the device are read. `report` (default) as its own state (the Basic current value), `binarySensor`
    as a Binary Sensor report (motion sensors that send Basic Set), `event` as a stateless event (remotes, buttons).
  - `floatEncoding: { "precision", "size" }`: the only number encoding the device accepts in setpoints, e.g.
    `{ "precision": 1, "size": 2 }` sends 21 °C as 21.0 in two bytes.
  - `supervision: false`: never wrap commands in Supervision, for devices that claim it but answer it wrongly.
- **`features`**: device workflows, each a generic type from the feature registry. A file only gives the settings, so
  any device that works the same way can use the type.
- **`credits`** and **`notes`** are for people; the driver ignores them.

Value references, used in `values`, `queryOnWakeup` and app files, look like
`{ "cc": "ThermostatSetpoint", "endpoint": 0, "property": "setpoint", "key": 1 }`. `cc` is a name from
`CL.ZWave.Core.CommandClasses` or an ID such as `"0x43"`. `property` and `key` are the value's property and property
key, as in the driver's value store.

### Feature types

| Type | For | Settings |
|---|---|---|
| `credentialSlots` | keypads and locks that keep tags or codes in User Code slots, including ones that report a read tag and take its raw bytes back (Jeedom/OpenZWave flow) | `slots {from,to}`, `learnFrom {userId}`, `codeLength`, `raw`, `clear` (`zeros`/`status`), `unique`, `learnTimeoutSeconds` |

The actions are `learn {slot}`, `store {slot, code, verify}` (`verify: true` reads the slot back in the same wake-up), `clear {slot}`, `read {slot}` (reads one slot back, e.g. to check a write) and `refresh` (reads all). For raw slots the code is hex.

Applications can add their own types with `FeatureRegistry.Register` before loading files.

## `<device>.app.json`

```json
{
  "$schema": "../schema/device.app.schema.json",
  "device": "telldus/tzwp-102",
  "icon": "plug",
  "category": "energy",
  "views": [
    { "id": "main", "title": "Plug", "widgets": [
      { "type": "switch", "label": "Power" },
      { "type": "meter", "label": "Power", "value": { "cc": "Meter", "property": "value", "key": 66049 }, "unit": "W" }
    ] },
    { "id": "settings", "title": "Settings", "widgets": [ { "type": "parameters" } ] }
  ]
}
```

| Widget | Shows | Needs |
|---|---|---|
| `switch` | on/off | `value` (default Binary Switch `currentValue`, written via `targetValue`) |
| `slider` | a number with a range | `value` (default Multilevel Switch `currentValue`) |
| `sensor`, `meter` | a read-only value with unit | `value` |
| `binarySensor` | on/off from a boolean, or from states listed in `on` | `value` (default: the first Binary Sensor value) |
| `thermostat` | setpoint, mode and temperature | `bindings` `setpoint`, `mode`, `temperature` (defaults: setpoint 1, Thermostat Mode, air temperature) |
| `battery` | battery level | — |
| `select` | a value picked from its states | `value` |
| `parameter` | one configuration parameter | `parameter` |
| `parameters` | every parameter of the device file (or every known one) | — |
| `button` | writes `press` to `target`, or runs a feature action | `target` + `press`, or `feature` + `actions` |
| `event` | the last value(s) of a property, e.g. all variables of a notification type | `value` (without `key`: every key) |
| `info` | text or a value | `text` or `value` |
| `section` | a group of widgets | `widgets` |
| `recommendations` | the "Optimized settings": each recommended setting with its current value, and the action that loads them. Added at the top of the first view when the app file does not place it | — |
| `credentialSlots` | the slots of a `credentialSlots` feature | `feature`, optionally `actions` |

`ViewBuilder.Build(node)` resolves an app file against the node's values. Widgets for values the node does not have
are left out. If nothing of the file applies, the generic view is used.

## The files in this folder

These cover one real network. Parameter data comes from the
[zwave-js device database](https://github.com/zwave-js/zwave-js/tree/master/packages/config/config/devices) (MIT
license, © AlCalzone and the zwave-js contributors), converted to this format. Each file says so in `credits`.

| File | Device |
|---|---|
| `aeotec/zw100-multisensor-6` | Aeotec MultiSensor 6 (ZW100) |
| `danfoss/lc-13` | Danfoss LC-13 Living Connect radiator thermostat |
| `everspring/ac301` | Everspring AC301 radiator valve |
| `everspring/an179` | Everspring AN179 / HAN02 in-wall switch |
| `telldus/tzwp-102` | Telldus TZWP-102 plug-in switch with meter |
| `wintop/mini-keypad-rfid` | Wintop / Zipato Mini Keypad RFID |
