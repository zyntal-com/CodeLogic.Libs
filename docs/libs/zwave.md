# CL.Zwave

> A Z-Wave controller: Serial API host, Security S2 and S0, node interview, values, events, inclusion and SmartStart.

`CL.Zwave` connects a CodeLogic application to one or more Z-Wave networks, each through a USB controller stick
(500, 700 and 800 series) or a serial-over-TCP bridge (ser2net, ESPHome). It is a port of
[zwave-js](https://github.com/zwave-js/zwave-js) without its device configuration database. Every device is handled
generically, as the Z-Wave specification describes it, and there are no per-device workarounds. Failures you should
expect return `Result` / `Result<T>` with one of the `ZwaveErrors` codes. Exceptions are only for bugs.

| | |
|---|---|
| **Package** | [`CodeLogic.Zwave`](https://www.nuget.org/packages/CodeLogic.Zwave) |
| **Library class** | `CL.Zwave.Library.ZwaveLibrary` |
| **Config file** | `config.zwave.json` |
| **Data files** | Per controller, in `<data>/<name>/`: `keys.json` (network keys) and `zwave-<homeid>.json` (network cache) |
| **Dependencies** | System.IO.Ports |

## Install & load

```bash
dotnet add package CodeLogic.Zwave
```

```csharp
using CL.Zwave.Library;

await Libraries.LoadAsync<ZwaveLibrary>();
await CodeLogic.ConfigureAsync();
await CodeLogic.StartAsync();

var zwave = Libraries.Get<ZwaveLibrary>();
var house = zwave.Controller().ValueOrThrow();          // the default controller
var garage = zwave.Controller("Garage").ValueOrThrow(); // by name
```

**What each phase does:**

- **First run:**
  - writes `config.zwave.json` with one controller named `Default` and no port;
  - a controller without `port` or `tcpHost` stays off, and the health check reports `Degraded` until one is set.
- **Initialize:**
  - validates the configuration;
  - for each enabled controller, loads `<name>/keys.json` and creates any missing key. There are six keys: S2
    Unauthenticated, S2 Authenticated, S2 Access Control, S0, LR S2 Authenticated and LR S2 Access Control.
- **Start:** starts the controllers in parallel. For each one it:
  1. opens it and reads its identity (read-only queries);
  2. restores its network cache;
  3. interviews nodes that are not ready, in the background.

  A missing or unplugged controller does not fail the start: it retries every `reconnectSeconds`, independently of the
  others.
- **Stop:** saves each network cache and closes the ports.

Each controller is its own Z-Wave network, with its own keys, nodes and cache. The controller's `name` is also the
name of its folder in the data directory.

> **Back up the `keys.json` files.** Devices included with these keys can only be controlled with them. To take over an
> existing network, put its keys in that controller's file (hex, 32 characters each) before the first start.

## Configuration

```json
{
  "enabled": true,
  "defaultController": "House",
  "controllers": [
    { "name": "House", "port": "COM3" },
    { "name": "Garage", "tcpHost": "192.168.1.20", "tcpPort": 6638, "interviewOnStart": false },
    { "name": "Spare", "port": "/dev/ttyACM1", "enabled": false }
  ]
}
```

| Top-level field | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Master switch for every controller. |
| `defaultController` | `""` | The controller `Controller()` and the library shortcuts use. Empty: the first enabled one. |
| `controllers` | one `Default` entry | The controllers, as an array. |

Each entry in `controllers`:

| Field | Default | Meaning |
|---|---|---|
| `name` | | Unique name of 1–40 letters, digits, `-` or `_`. Used in code, events and logs, and as its data folder name. |
| `enabled` | `true` | Whether this controller is used. |
| `port` | `""` | Serial port: `COM3`, `/dev/ttyUSB0`, `/dev/serial/by-id/...`. |
| `tcpHost`, `tcpPort` | `""`, 6638 | Serial-over-TCP bridge, used when `port` is empty. |
| `interviewOnStart` | `true` | Interview new or unfinished nodes after start-up. |
| `useCache` | `true` | Keep interview results between restarts. |
| `reportTimeoutMs` | 1000 | How long to wait for a node's report. |
| `sendAttempts` | 3 | Attempts when a node does not acknowledge. |
| `reconnectSeconds` | 10 | Retry interval while the controller is missing. |

Validation rejects duplicate names (ignoring case), two enabled controllers on the same port or host, and a
`defaultController` that is not in the list.

## Library surface

`ZwaveLibrary`:

| Member | Purpose |
|---|---|
| `Controller()` | `Result<ZwaveController>`: the default controller, or `zwave.controller_not_found`. |
| `Controller(name)` | `Result<ZwaveController>`: a configured, enabled controller by name (ignoring case). |
| `Controllers` | Every started controller by name. |
| `SetValueAsync`, `PollValueAsync` | Shortcuts to the default controller. |
| `InclusionUserCallbacks` | Default S2 callbacks for inclusions that do not pass their own, on every controller. Set them before Start. |
| `Devices` | Your [device handlers](#device-handlers), checked before the built-in ones. Add them before Start. |
| `HealthCheckAsync()` | The worst status of all controllers, with a summary of each. |

`ZwaveController`, one per stick:

| Member | Purpose |
|---|---|
| `Name`, `Config` | Its entry in the configuration. |
| `Driver` | The `ZwaveDriver` while connected, else `null`. Inclusion, exclusion and everything else go through it. |
| `IsConnected`, `LastError` | Connection state. |
| `SetValueAsync(node, valueId, value)` | Writes a value (see [Values](#values)). |
| `PollValueAsync(node, valueId)` | Reads a value from the node. |
| `SaveCacheAsync()` | Saves the network cache now. |
| `Health()` | `Healthy` when connected; `Degraded` when nodes are dead or the queue is long; `Unhealthy` when not connected. |

The driver also works without the CodeLogic runtime, for tools and tests:

```csharp
var host = new SerialApiHost(new SerialPortTransport("COM3"));
(await host.StartAsync()).ThrowIfFailure();
var driver = new ZwaveDriver(host, new ZwaveDriverOptions { NetworkKeys = keys });
(await driver.StartAsync()).ThrowIfFailure();
```

## Events

The library publishes these records on the CodeLogic event bus. Each one carries `Controller`, the name of the
controller whose network it comes from, because node IDs repeat across networks. `ZwaveDriver` raises the same
information as .NET events (`ValueChanged`, `ValueNotification`, `NodeStatusChanged`, `NodeReady`, `NodeAdded`,
`NodeRemoved`).

| Event | When |
|---|---|
| `ZwaveControllerReadyEvent` | The controller is open: home ID, own node ID, node count. |
| `ZwaveControllerLostEvent` | The connection broke; the library reconnects. |
| `ZwaveNodeReadyEvent` | A node finished its interview. |
| `ZwaveNodeStatusEvent` | A node became alive, dead, asleep or awake. |
| `ZwaveValueChangedEvent` | A value changed (report, or an optimistic update after a successful set). |
| `ZwaveValueNotificationEvent` | A stateless event value, e.g. Central Scene key presses. |
| `ZwaveNodeAddedEvent`, `ZwaveNodeRemovedEvent` | Inclusion or exclusion changed the network. |

```csharp
events.Subscribe<ZwaveValueChangedEvent>(e => logger.Info($"{e.Controller} node {e.NodeId}: {e.ValueId} = {e.Value}"));
```

## Values

Each command class (CC) names its values with a `ValueId`: CC, endpoint, property and an optional property key. The CC
classes have helpers for these IDs, such as `BinarySwitchCc.TargetValue()` and `ThermostatSetpointCc.Setpoint(type)`.
Values are filled in by the interview and kept current by reports from the nodes.

```csharp
await zwave.SetValueAsync(5, BinarySwitchCc.TargetValue(), true);       // default controller
await garage.SetValueAsync(6, ThermostatSetpointCc.Setpoint(1), 23.0);  // heating setpoint, °C, on "Garage"
var level = await garage.PollValueAsync(7, BatteryCc.Level());
var node = house.Driver!.Nodes[5];
var current = node.GetValue(BinarySwitchCc.CurrentValue());
```

**How setting a value works:**

- **Supervision:** used when the node supports it, so the result tells whether the device accepted the command.
- **No Supervision:** the value is updated optimistically, and the driver polls it back where the CC defines a poll.
- **Sleeping nodes:** battery devices that are not listening get the command at their next wake-up. They are sent
  back to sleep when nothing more is queued.

## Security

S2 and S0 run automatically in both directions:

- **Sending:** commands go out with the node's highest granted class.
- **Nonces:** the S2 SPAN exchange and resync, and S0 nonces.
- **Transport:** Transport Service for large frames, Supervision and Multi Channel encapsulation.

## Inclusion and exclusion

```csharp
var driver = zwave.Controller("House").ValueOrThrow().Driver!;

var added = await driver.IncludeNodeAsync(new InclusionOptions
{
    Strategy = InclusionStrategy.Default,     // S2 when supported; S0 only for secure-entry devices
    UserCallbacks = new InclusionUserCallbacks
    {
        GrantSecurityClassesAsync = (requested, ct) => Task.FromResult<InclusionGrant?>(requested),
        ValidateDskAndEnterPinAsync = (dsk, ct) => AskUserForPinAsync(dsk, ct),   // returns the 5-digit PIN
    },
});
// added.Value.Node, .LowSecurity, .Failure (SecurityBootstrapFailure)

var removedId = await driver.ExcludeNodeAsync();
await driver.RemoveFailedNodeAsync(13);    // only when the controller agrees the node is gone
```

On each controller only one network operation (inclusion, exclusion, failed-node removal) runs at a time. A second
one returns `zwave.network_busy`. Different controllers can include devices at the same time.

**S2 bootstrapping:**

1. The key exchange follows the specification: KEX, ECDH on Curve25519, the temporary key, then each granted key is
   sent and verified.
2. For S2 Authenticated and Access Control, the user enters the 5-digit PIN printed on the device. Pass the full DSK in
   `InclusionOptions.Dsk` to skip that prompt.
3. A wrong PIN ends with `SecurityBootstrapFailure.S2IncorrectPin`. The node stays in the network without security.

**S0:** the network key is sent under the temporary all-zero key, as the specification requires.

### SmartStart

```csharp
driver.Provision(new ProvisioningEntry { Dsk = "12345-...", SecurityClasses = [SecurityClass.S2Authenticated] });
await driver.EnableSmartStartAsync();
```

When a provisioned device powers up, it is included and secured with the listed classes without any user action.
`QrCode.Parse` reads the DSK and requested classes from the QR code on the device.

## Network cache

Interview results are saved as JSON in `<name>/zwave-<homeid>.json`:

- protocol info and device classes;
- supported CCs and their versions;
- granted security classes;
- the interview stage and values.

The cache is written after each node becomes ready and at stop. A cache from another network (different home ID) is
ignored.

## Device handlers

Most devices work from the specification alone. Some need device-specific code, for example a keypad that stores raw
RFID tag bytes instead of the ASCII user codes the specification describes. That code lives in a **device handler**:
a class that the driver attaches to every node whose manufacturer, product type and product ID match.

A handler can:

- leave a CC out of the interview (`SkipInterview`);
- run extra queries or settings once the interview is done (`OnInterviewCompleteAsync`);
- take over received commands that the device sends in a non-standard way (`OnCommandReceived`, return `true` to skip
  the generic value handling);
- react to wake-ups (`OnWakeUp`);
- offer operations of its own, such as learning a tag into a keypad slot.

The handler is attached once Manufacturer Specific is known: during the interview, or when the node comes from the
cache. Get it with `node.GetDevice<T>()` or `node.Device`.

### Built-in handlers

| Device | IDs | Handler |
|---|---|---|
| Wintop / Zipato / Vision Mini Keypad RFID | `0x0097`:`0x6131`:`0x4101`, `0x4501`, `0x5501` | `MiniKeypadRfid` |

**Mini Keypad RFID:** ten memory slots, each holding a tag or a code. When someone presses **Home** and swipes a tag
(or types a code and presses **Enter**), the keypad reports the raw bytes it read. The handler writes those exact bytes
into a slot. The keypad sleeps, so writes go out the next time it wakes up: press **Home**, **1**, **Enter**.

```csharp
var keypad = driver.Nodes[12].GetDevice<MiniKeypadRfid>()!;

var learned = await keypad.LearnAsync(slot: 3);           // then: Home + swipe, then Home, 1, Enter
await keypad.StoreAsync(4, Convert.FromHexString("0102030405060708090A")); // e.g. tags exported from Jeedom
await keypad.ClearAsync(5);
foreach (var s in keypad.Slots) logger.Info($"slot {s.Slot}: {(s.IsOccupied ? "in use" : "free")}");
keypad.CredentialRead += bytes => logger.Info($"read {Convert.ToHexString(bytes)}");
```

The same tag or code cannot be stored in two slots; `StoreAsync` refuses it.

### Your own handlers

Derive from `DeviceHandler` and register a `DeviceDefinition`. Application handlers are checked before the built-in
ones, so they can also replace one.

```csharp
public sealed class MySwitch : DeviceHandler
{
    public override bool SkipInterview(CommandClasses cc, byte endpoint) => cc == CommandClasses.Indicator;
}

zwave.Devices.Add(new DeviceDefinition("My switch", [new DeviceMatch(0x0123, 0x0001, 0x0002)], () => new MySwitch()));
// or, without the library: new ZwaveDriverOptions { Devices = [ ... ] }
```

## What is not included

- **No device configuration database:** parameter descriptions, labels and the zwave-js compat flags are not part of
  the library. Device-specific behaviour goes into [device handlers](#device-handlers) instead.
- **Joining another network:** joining as a secondary controller with S2 is not supported.

## Credits

Ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT, Copyright © 2018-2024 AlCalzone). Types ported
from it name their zwave-js source in their XML documentation.
