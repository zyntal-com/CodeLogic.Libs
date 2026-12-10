# CL.Zwave

> A Z-Wave controller: Serial API host, Security S2 and S0, node interview, values, events, inclusion and SmartStart.

`CL.Zwave` connects a CodeLogic application to a Z-Wave network through a USB controller stick (500, 700 and 800
series) or a serial-over-TCP bridge (ser2net, ESPHome). It is a port of
[zwave-js](https://github.com/zwave-js/zwave-js) without its device configuration database. Every device is handled
generically, as the Z-Wave specification describes it, and there are no per-device workarounds. Failures you should
expect return `Result` / `Result<T>` with one of the `ZwaveErrors` codes. Exceptions are only for bugs.

| | |
|---|---|
| **Package** | [`CodeLogic.Zwave`](https://www.nuget.org/packages/CodeLogic.Zwave) |
| **Library class** | `CL.Zwave.Library.ZwaveLibrary` |
| **Config file** | `config.zwave.json` |
| **Data files** | `keys.json` (network keys), `zwave-<homeid>.json` (network cache), both in the library's data directory |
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
```

**What each phase does:**

- **First run:**
  - writes `config.zwave.json` with no port;
  - the library stays idle and the health check reports `Degraded` until `port` or `tcpHost` is set.
- **Initialize:**
  - validates the configuration;
  - loads `keys.json`, creating any missing key (six keys: S2 Unauthenticated, S2 Authenticated, S2 Access Control,
    S0, LR S2 Authenticated and LR S2 Access Control).
- **Start:**
  1. opens the controller and reads its identity (read-only queries);
  2. restores the network cache;
  3. interviews nodes that are not ready, in the background.

  A missing or unplugged controller does not fail the start: the library retries every `reconnectSeconds`.
- **Stop:** saves the network cache and closes the port.

> **Back up `keys.json`.** Devices included with these keys can only be controlled with them. To take over an existing
> network, put its keys in the file (hex, 32 characters each) before the first start.

## Configuration

```json
{
  "enabled": true,
  "port": "COM3",
  "tcpHost": "",
  "tcpPort": 6638,
  "interviewOnStart": true,
  "useCache": true,
  "reportTimeoutMs": 1000,
  "sendAttempts": 3,
  "reconnectSeconds": 10
}
```

| Field | Default | Meaning |
|---|---|---|
| `port` | `""` | Serial port: `COM3`, `/dev/ttyUSB0`, `/dev/serial/by-id/...`. |
| `tcpHost`, `tcpPort` | `""`, 6638 | Serial-over-TCP bridge, used when `port` is empty. |
| `interviewOnStart` | `true` | Interview new or unfinished nodes after start-up. |
| `useCache` | `true` | Keep interview results between restarts. |
| `reportTimeoutMs` | 1000 | How long to wait for a node's report. |
| `sendAttempts` | 3 | Attempts when a node does not acknowledge. |
| `reconnectSeconds` | 10 | Retry interval while the controller is missing. |

## Library surface

| Member | Purpose |
|---|---|
| `Driver` | The `ZwaveDriver` while the controller is connected, else `null`. |
| `IsConnected`, `LastError` | Connection state. |
| `SetValueAsync(node, valueId, value)` | Writes a value (see [Values](#values)). |
| `PollValueAsync(node, valueId)` | Reads a value from the node. |
| `SaveCacheAsync()` | Saves the network cache now. |
| `InclusionUserCallbacks` | Default S2 callbacks for inclusions that do not pass their own. Set them before Start. |
| `HealthCheckAsync()` | `Healthy` when connected; `Degraded` when nodes are dead, the queue is long, or no port is set; `Unhealthy` when the controller cannot be reached. |

The driver also works without the CodeLogic runtime, for tools and tests:

```csharp
var host = new SerialApiHost(new SerialPortTransport("COM3"));
(await host.StartAsync()).ThrowIfFailure();
var driver = new ZwaveDriver(host, new ZwaveDriverOptions { NetworkKeys = keys });
(await driver.StartAsync()).ThrowIfFailure();
```

## Events

The library publishes these records on the CodeLogic event bus. `ZwaveDriver` raises the same information as .NET
events (`ValueChanged`, `ValueNotification`, `NodeStatusChanged`, `NodeReady`, `NodeAdded`, `NodeRemoved`).

| Event | When |
|---|---|
| `ZwaveControllerReadyEvent` | The controller is open: home ID, own node ID, node count. |
| `ZwaveControllerLostEvent` | The connection broke; the library reconnects. |
| `ZwaveNodeReadyEvent` | A node finished its interview. |
| `ZwaveNodeStatusEvent` | A node became alive, dead, asleep or awake. |
| `ZwaveValueChangedEvent` | A value changed (report, or an optimistic update after a successful set). |
| `ZwaveValueNotificationEvent` | A stateless event value, e.g. Central Scene key presses. |

```csharp
events.Subscribe<ZwaveValueChangedEvent>(e => logger.Info($"node {e.NodeId}: {e.ValueId} = {e.Value}"));
```

## Values

Each command class (CC) names its values with a `ValueId`: CC, endpoint, property and an optional property key. The CC
classes have helpers for these IDs, such as `BinarySwitchCc.TargetValue()` and `ThermostatSetpointCc.Setpoint(type)`.
Values are filled in by the interview and kept current by reports from the nodes.

```csharp
await zwave.SetValueAsync(5, BinarySwitchCc.TargetValue(), true);
await zwave.SetValueAsync(6, ThermostatSetpointCc.Setpoint(1), 23.0);    // heating setpoint, °C
var level = await zwave.PollValueAsync(7, BatteryCc.Level());
var node = zwave.Driver!.Nodes[5];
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
var driver = zwave.Driver!;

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

Only one network operation (inclusion, exclusion, failed-node removal) runs at a time. A second one returns
`zwave.network_busy`.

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

Interview results are saved as JSON in `zwave-<homeid>.json`:

- protocol info and device classes;
- supported CCs and their versions;
- granted security classes;
- the interview stage and values.

The cache is written after each node becomes ready and at stop. A cache from another network (different home ID) is
ignored.

## What is not included

- **No device configuration database:** parameter descriptions, labels and per-device quirks are not part of the
  library.
- **Joining another network:** joining as a secondary controller with S2 is not supported.

## Credits

Ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT, Copyright © 2018-2024 AlCalzone). Types ported
from it name their zwave-js source in their XML documentation.
