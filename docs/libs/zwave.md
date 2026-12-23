# CL.ZWave

> A Z-Wave controller: Serial API host, Security S2 and S0, node interview, values, events, inclusion and SmartStart.

`CL.ZWave` connects a CodeLogic application to one or more Z-Wave networks, each through a USB controller stick
(500, 700 and 800 series) or a serial-over-TCP bridge (ser2net, ESPHome). It is a port of
[zwave-js](https://github.com/zwave-js/zwave-js) without its device configuration database. Every device is handled
generically, as the Z-Wave specification describes it. Device knowledge, such as parameter names, quirks, keypad
workflows and views for applications, comes from [device files](#device-files) that the application supplies. Failures
you should expect return `Result` / `Result<T>` with one of the `ZWaveErrors` codes. Exceptions are only for bugs.

| | |
|---|---|
| **Package** | [`CodeLogic.ZWave`](https://www.nuget.org/packages/CodeLogic.ZWave) |
| **Library class** | `CL.ZWave.Library.ZWaveLibrary` |
| **Config file** | `config.zwave.json` |
| **Data files** | Per controller, in `<data>/<name>/`: `keys.json` (network keys), `zwave-<homeid>.json` (network cache) and `keys-<homeid>.json` (keys of a [joined network](#joining-another-network)) |
| **Dependencies** | System.IO.Ports |

## Install & load

```bash
dotnet add package CodeLogic.ZWave
```

```csharp
using CL.ZWave.Library;

await Libraries.LoadAsync<ZWaveLibrary>();
await CodeLogic.ConfigureAsync();
await CodeLogic.StartAsync();

var zwave = Libraries.Get<ZWaveLibrary>();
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
    Unauthenticated, S2 Authenticated, S2 Access Control, S0, LR S2 Authenticated and LR S2 Access Control. The private key
    behind the controller's own DSK is in the file too.
- **Start:** starts the controllers in parallel. For each one it:
  1. opens it and reads its identity. It also switches on transmit reports, which the
     [mesh](#mesh) information needs, and 16-bit node IDs in a Long Range region;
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
  "deviceFolders": [ "my-devices", "devices" ],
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
| `deviceFolders` | `[]` | Folders with [device files](#device-files), relative to the application's base directory. The first folder wins. |
| `controllers` | one `Default` entry | The controllers, as an array. |

Each entry in `controllers`:

| Field | Default | Meaning |
|---|---|---|
| `name` | | Unique name of 1–40 letters, digits, `-` or `_`. Used in code, events and logs, and as its data folder name. |
| `enabled` | `true` | Whether this controller is used. |
| `port` | `""` | Serial port: `COM3`, `/dev/ttyUSB0`, `/dev/serial/by-id/...`. |
| `tcpHost`, `tcpPort` | `""`, 6638 | Serial-over-TCP bridge, used when `port` is empty. |
| `interviewOnStart` | `true` | Interview new or unfinished nodes after start-up. |
| `reinterviewOnStart` | `false` | Interview every node from scratch after start-up (slow; sleeping nodes wait for their wake-up). Replaces the refresh for that start. |
| `skipSleepingOnStart` | `false` | Leave battery devices out of the start-up interview and re-interview, so nothing waits for them. |
| `healthMinutes` | 60 | Ping a node that can be reached after this many silent minutes, so a dead node is noticed; 0 is off. See [Value state](#value-state). |
| `polling`, `pollsPerMinute` | `false`, 6 | Read the values that device files list under `poll` at their interval, at most this many per minute. See [Value state](#value-state). |
| `refreshOnConnect` | `true` | Read the changing values of every node after start-up and after a reconnect ([state](#value-state)). |
| `refreshStaleValues` | `true` | Read battery (after 7 days), meter, sensor and notification values (after 6 hours) that were not reported for that long ([state](#value-state)). |
| `lookupUserIdInNotificationEvents` | `false` | Add the stored user status and code to notifications that name a user ([locks](#users-and-codes-on-locks)). |
| `bootloaderMode` | `recover` | A 700/800-series stick found in its bootloader: `recover` starts its firmware, `allow` also connects when there is none so that one can be [flashed](#firmware-of-the-stick), `stay` leaves it there. |
| `advertiseNodeInformation` | `true` | Tell the stick at every connect what to show other nodes about the controller. It writes that to the stick, which uses it after its next restart. |
| `useCache` | `true` | Keep interview results between restarts. |
| `reportTimeoutMs` | 1000 | How long to wait for a node's report. |
| `sendAttempts` | 3 | Attempts when a node does not acknowledge. |
| `reconnectSeconds` | 10 | Retry interval while the controller is missing. |
| `serialLog` | `false` | Write every frame and decoded node command to `logs/zwave-serial-<name>.log` (10 MB files, 5 kept). It holds user codes and tags in clear text. |

Validation rejects duplicate names (ignoring case), two enabled controllers on the same port or host, and a
`defaultController` that is not in the list.

## Library surface

`ZWaveLibrary`:

| Member | Purpose |
|---|---|
| `Controller()` | `Result<ZWaveController>`: the default controller, or `zwave.controller_not_found`. |
| `Controller(name)` | `Result<ZWaveController>`: a configured, enabled controller by name (ignoring case). |
| `Controllers` | Every started controller by name. |
| `SetValueAsync`, `PollValueAsync` | Shortcuts to the default controller. |
| `InclusionUserCallbacks` | Default S2 callbacks for inclusions that do not pass their own, on every controller. Set them before Start. |
| `DeviceRepository` | The [device files](#device-files) of every controller: the `deviceFolders`, after anything the application added first. |
| `Devices` | [Device handlers](#device-handlers) written in code; checked before device files. Add them before Start. |
| `HealthCheckAsync()` | The worst status of all controllers, with a summary of each. |
| `LogWritten` | Every log line of every controller as a `ZWaveLogEntry`, for live log views. Attach before Start to get the start-up lines. While attached, Debug and Trace lines are produced even when the log level keeps them out of the files. |

`ZWaveController`, one per stick:

| Member | Purpose |
|---|---|
| `Name`, `Config` | Its entry in the configuration. |
| `Driver` | The `ZWaveDriver` while connected, else `null`. Inclusion, exclusion and everything else go through it. |
| `IsConnected`, `LastError` | Connection state. |
| `SetValueAsync(node, valueId, value)` | Writes a value (see [Values](#values)). |
| `SetGroupValueAsync(nodes, valueId, value)` | Writes a value on several nodes, or on all (see [Groups of nodes](#groups-of-nodes)). |
| `PollValueAsync(node, valueId)` | Reads a value from the node. |
| `GetViews(node)` | The node's views for an application: from its app file, or generic (see [Views](#views)). |
| `InvokeAsync(node, action)` | Runs a widget action: a value write or read, or a feature action. |
| `SaveCacheAsync()` | Saves the network cache now. |
| `Health()` | `Healthy` when connected; `Degraded` when nodes are dead or the queue is long; `Unhealthy` when not connected. |

The driver also works without the CodeLogic runtime, for tools and tests:

```csharp
var host = new SerialApiHost(new SerialPortTransport("COM3"));
(await host.StartAsync()).ThrowIfFailure();
var driver = new ZWaveDriver(host, new ZWaveDriverOptions { NetworkKeys = keys });
(await driver.StartAsync()).ThrowIfFailure();
```

## Events

The library publishes these records on the CodeLogic event bus. Each one carries `Controller`, the name of the
controller whose network it comes from, because node IDs repeat across networks. `ZWaveDriver` raises the same
information as .NET events (`ValueChanged`, `ValueNotification`, `NodeStatusChanged`, `NodeReady`, `NodeAdded`,
`NodeRemoved`).

| Event | When |
|---|---|
| `ZWaveControllerReadyEvent` | The controller is open: home ID, own node ID, node count. |
| `ZWaveControllerLostEvent` | The connection broke; the library reconnects. |
| `ZWaveNodeReadyEvent` | A node finished its interview. |
| `ZWaveNodeStatusEvent` | A node became alive, dead, asleep or awake. |
| `ZWaveValueChangedEvent` | A value changed (report, or an optimistic update after a successful set). `Source` says which. |
| `ZWaveValueConfirmedEvent` | A value from the cache, or one set by a command, was reported with the same value: it is confirmed now. |
| `ZWaveNodeRefreshedEvent` | A node's values were read again: after connect, at wake-up or on request. |
| `ZWaveValueNotificationEvent` | A stateless event value, e.g. Central Scene key presses. |
| `ZWaveNodeNotificationEvent` | Something that is not a value: a low battery, dimming by a button, a user or credential changed on a lock, a link test. `Name` is one of `NodeNotifications`, `Command` has the details (it may hold a credential: do not log its data). |
| `ZWaveIdentifyRequestedEvent` | A node asks the controller to identify itself, for example by blinking a light. |
| `ZWaveControllerModeEvent` | The stick entered or left its bootloader, or did not come back after a restart. |
| `ZWaveControllerFirmwareProgressEvent`, `ZWaveControllerFirmwareFinishedEvent` | A firmware update of the stick. |
| `ZWaveAccessControlEvent` | A user or credential of a lock was added, changed or deleted, or learning one went on. |
| `ZWaveNetworkJoinedEvent`, `ZWaveNetworkLeftEvent` | [Joining another network](#joining-another-network) ended, with the granted security classes, or leaving it. |
| `ZWaveNodeAddedEvent`, `ZWaveNodeRemovedEvent` | Inclusion, exclusion, another controller, or a device that was reset changed the network. |
| `ZWaveFeatureEvent` | A [device-file feature](#features) reported something, e.g. `credentialRead` when a keypad read a tag. |

```csharp
events.Subscribe<ZWaveValueChangedEvent>(e => logger.Info($"{e.Controller} node {e.NodeId}: {e.ValueId} = {e.Value}"));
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

### Value state

Every stored value knows how much to trust it: `node.GetState(valueId)` returns a `ValueState`.

| Member | Meaning |
|---|---|
| `UpdatedAt` | When the value was last stored; `Age(now)` gives how old it is. Unknown for a cache written by an older version. |
| `Source` | `Report` (the node sent it), `Poll`, `Refresh`, `Set` (stored when a command went out, before the node reported back) or `Cache` (from the last run). |
| `Confirmed` | True once the node itself reported the value in this run. False for values from the cache and for values set by a command that the node has not reported back. |

After a restart, a value is `Confirmed = false` until the node reports it. A report with the same value raises
`ZWaveValueConfirmedEvent`; a different value raises `ZWaveValueChangedEvent`. The age is kept in the cache.

**Refresh.** `RefreshAsync(nodeId?)` on a controller (or `ZWaveDriver.RefreshAsync`) reads the values that change by
themselves again, as zwave-js `refreshValues` does: switch and sensor state, meters, thermostat state, locks, battery.
The controller does this for every interviewed node after each connect (`refreshOnConnect`).

- The reads go out at the lowest priority, so they never delay a command.
- A sleeping node is read at its next wake-up (`IsRefreshPending(nodeId)`).
- Settings and stored data (Configuration, associations, user codes) are not part of it: read those on request.
- A node that does not answer is marked dead and not asked again in that round.

A view widget's `BoundValue` carries the `ValueState` of its value as `State`, so a UI can show how old a value is and
mark it unconfirmed, as the demo does.

**Reading back.** A set that the node did not confirm (no Supervision) is read back: after 1 second for things that change
at once, else 5 seconds, plus the transition time. A report with the expected value saves that read. User codes and
Protection are never assumed to be set, garage doors only when confirmed, and "on at the last level" (255) is read.

**Old values.** With `refreshStaleValues`, a battery level older than 7 days and meters, sensors and polled notifications
older than 6 hours are read again: once an hour for nodes that can be reached, at wake-up for sleeping ones.

**Health.** A node that can be reached and was silent for `healthMinutes` gets a No Operation ping at the lowest
priority. An answer keeps it alive; no answer marks it dead and its values become unconfirmed (`Confirmed = false`). A
dead node is pinged again after 1, 2, 4 … minutes (never later than `healthMinutes`), and when it answers it is
refreshed. Nodes that sleep are not pinged.

**Sleeping nodes that never wake.** An interview waits for a sleeping node's wake-up for two of its wake-up intervals
(24 hours while the interval is not known yet, for instance a node that was never interviewed). After that the node is
marked dead, its values become unconfirmed and the interview stops waiting. The node is not given up: when it wakes
later, it is alive again and its interview continues where it stopped. A node that was never interviewed starts its
interview at its first wake-up, also when no interview was waiting.

**Polling** is off by default. With `polling` on, the values a device file lists under `poll` are read at their interval
(60 seconds at the least), at the lowest priority, within `pollsPerMinute`. A value that a report or an earlier poll
updated within its interval is skipped, so devices that report are never polled. Devices that sleep and dead nodes are
never polled.

```csharp
var r = await zwave.Controller()!.Value!.RefreshAsync();   // every node
await garage.RefreshAsync(7);                              // one node
var state = house.Driver!.Nodes[5].GetState(BinarySwitchCc.CurrentValue());
```

## Groups of nodes

One command for several nodes, sent as one multicast or broadcast where possible, so that lights change together:

```csharp
var controller = zwave.Controller("House").ValueOrThrow();
var r = await controller.SetGroupValueAsync([4, 7, 9], BinarySwitchCc.TargetValue(), true);
var all = await controller.SetGroupValueAsync(null, BasicCc.TargetValue(), 0);   // every node: all off

foreach (var missed in r.ValueOrThrow().Missed) Console.WriteLine($"{missed.NodeId}: {missed.Status}");
```

`GroupSendResult` has a status for every node: `Confirmed`, `Working`, `Sent` (it does not say whether it did it),
`Failed`, `Asleep` or `NotSupported`. The result is a failure only when no node got it.

- Nodes are split by security class, and by the bytes they need (a configuration parameter of another size, for
  example). A node that cannot share a frame, such as one with S0, gets its own. zwave-js leaves S0 nodes out.
- With S2, a follow-up goes to every node after the multicast. It tells whether the node did it, and keeps the node able to
  decrypt the next one. So a group does not save radio time; it removes the delay between the nodes.
- Long Range nodes get a broadcast or single frames; there is no multicast for them.
- Sleeping nodes are not waited for: they are reported as `Asleep` and get nothing.
- Nodes in a multicast are not read back afterwards, except when "on at the last level" (255) leaves the level unknown.
- Command classes that belong to one device (associations, user codes, door locks) are refused.

`ZWaveDriver.GetMulticastGroup` and `GetBroadcastGroup` return a `VirtualNode` with the values the group shares
(`GetValues`). `SendToGroupAsync` sends any command that does not ask for a report.

## Users and codes on locks

One API for the users and credentials of locks and keypads. It works the same for User Credential CC and for User Code CC of
older devices:

```csharp
var lockApi = controller.GetAccessControl(12).ValueOrThrow();

var users = await lockApi.GetUsersAsync();              // asks the lock; GetUsersCached() reads what is stored
var added = await lockApi.AddUserAsync(3, new SetUserOptions { Active = true },
    new NewCredential(UserCredentialType.PINCode, 3, "4711"));

if (added.IsFailure) { /* the call was invalid, or the lock could not be reached */ }
else if (added.Value! is not { User: SetUserResult.Ok, Credential: SetCredentialResult.Ok }) { /* the lock refused it: occupied, duplicate code, ... */ }
```

- **Check both.** An `Error` means that nothing was done. What the lock answered is the value, and a refusal is not an error.
- With User Code CC, a user and its code are one thing: the slot is the user ID, and deleting either deletes both. There are
  no names or learning. A change the lock did not confirm is read back.
- `AccessControlChanged` on the driver and `ZWaveAccessControlEvent` on the bus tell what was added, changed or deleted, also
  when it happened at the lock.
- Codes are secrets. The types mask them in `ToString`, and this API does not log them. The [serial trace](#serial-trace)
  shows the bytes of every command, codes included.
- `lookupUserIdInNotificationEvents` adds the stored status and code of the user to a notification such as "unlocked with
  the keypad". It is off, because the events then carry codes.

## Ventilation, schedules, AV keys and older classes

These command classes are not in zwave-js. They follow the public Z-Wave specification and have only been tested with
simulated devices.

| Command class | Values that can be set | Good to know |
|---|---|---|
| `HrvControlCc` | `mode`, `bypass`, `ventilationRate` | The device ignores bypass and rate unless the mode is Manual. |
| `HrvStatusCc` | none | Temperatures, humidity and filter life, as far as the device has them. |
| `ScheduleCc` | `enabled` per schedule | See below. |
| `SimpleAVControlCc` | `key` | `supportedKeys` lists the keys. 1 to 40 have names (`SimpleAVKey`), the others are numbers. |
| `AllSwitchCc` | `mode` | Send `AllSwitchOn` and `AllSwitchOff` to a node or a group. |
| `PulseMeterCc` | none | `pulseCount`. |
| `MoveToPositionWindowCoveringCc` | `targetValue` | 0 closed to 99 open. |
| `SensorConfigurationCc` | `triggerValue`, `useCurrentValue`, `restoreDefault` | Only the sensor type that the device reports. |

The interview reads the state of the schedules, not what is in them. Schedules are created, read and removed with commands:

```csharp
// Mondays to Fridays at 6:30 for two hours
var start = new ScheduleStart
{
    Weekdays = ScheduleWeekdays.Monday | ScheduleWeekdays.Tuesday | ScheduleWeekdays.Wednesday
        | ScheduleWeekdays.Thursday | ScheduleWeekdays.Friday,
    Hour = 6, Minute = 30,
};
await driver.SendCommandAsync(new ScheduleSet(1, start, ScheduleDuration.Hours(2), [new BinarySwitchSet(true)]) { NodeId = 12 });
```

- The device does this by itself, and goes back to its earlier state afterwards. It needs the right time (Clock or Time CC).
- `startOptions` tells which start times the device can handle. Intervals and "time from now" need version 3.
- `ScheduleGet` reads one schedule, `ScheduleRemove` deletes one, or all with ID 0.
- `ScheduleDuration.UntilNextSchedule` uses the number 1. The specification leaves that number out, so check it on your
  device.

## Parameters of old devices

Devices with Configuration version 3 or later list their parameters in the interview. For older ones, use a device file,
or let the driver ask for every number:

```csharp
var found = await controller.Driver!.ScanConfigurationParametersAsync(9, last: 100);   // number → size in bytes
```

Each number that does not exist costs one report timeout, so all 255 take several minutes. The scan only reads. Found
parameters become values that can be set, and stay in the network cache.

## Security

S2 and S0 run automatically in both directions:

- **Sending:** commands go out with the node's highest granted class.
- **Nonces:** the S2 SPAN exchange and resync, and S0 nonces.
- **Transport:** Transport Service for large frames, Supervision and Multi Channel encapsulation.
- **Receiving:** commands that come with less security than the node was granted are dropped, because anybody could have
  sent them: all plain or lower-class commands of an S2 node, and of an S0 node those it lists as secure.

## The controller as a node

Other nodes may ask the controller things. The driver answers them with the security the question came with:

- what it is: Z-Wave Plus Info, Version, Manufacturer Specific, the supported command classes, firmware meta data;
- time, date and time zone. A node that sends a wrong clock by itself is corrected;
- its lifeline (Association, Multi Channel Association, AGI) with room for one node: `ControllerAssociations`, kept in the network cache;
- Indicator "identify" (`IdentifyRequested`) and Powerlevel, including link tests.

A supervised command gets an honest status: `Fail` when it could not be done, `NoSupport` when it is not known. A device
that reports it was reset is removed from the network. When another controller includes a node and the stick is the SIS,
the driver secures and interviews that node on request (Inclusion Controller).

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

### Joining another network

Another controller can include this one as a secondary controller, with S2 or S0:

```csharp
var r = await house.JoinNetworkAsync(new JoinNetworkOptions
{
    ShowDsk = dsk => Console.WriteLine($"Enter {dsk[..5]} at the other controller"),
    HideDsk = () => Console.WriteLine("Done"),
});
// Now start the inclusion at the other controller. ZWaveNetworkJoinedEvent tells how it ended.
```

- Only a controller without nodes of its own can join (or a secondary one that is not the SUC). `StopJoiningNetworkAsync` stops
  waiting.
- The other controller only offers security when the stick's node information lists it. That needs `advertiseNodeInformation`
  and one restart of the stick.
- The other user decides which classes to grant. For S2 Authenticated and Access Control they enter the first five digits of
  the DSK, also in `house.Dsk`.
- The keys are stored in `keys-<homeid>.json`. **Back that file up:** the other controller does not send them again. `keys.json`
  stays as it is and is used again when the stick is reset.
- `LeaveNetworkAsync` lets the other controller exclude this one again. Start the exclusion there too.
  `ZWaveNetworkLeftEvent` tells how it ended.
- Without a key exchange the event comes after 30 seconds, with no classes and no failure.

## Mesh

The library keeps what it learns about how nodes are reached, and can tell what is wrong and what would help.

| What | Where |
|---|---|
| Route statistics | `node.Statistics`: frames sent, dropped and received, round trip, smoothed signal, the last working route (`Lwr`) and the one before (`Nlwr`) with repeaters, data rate and signal per hop. Filled from the transmit report of every frame. |
| Neighbour tables | `node.Neighbors` and `NeighborsUpdatedAt`. `RefreshNeighborsAsync()` reads them from the controller; it sends nothing to the nodes (at most once a minute unless forced). Done after every connect when `refreshOnConnect` is on. |
| Moved nodes | `node.MoveSuspicion`: set when a node's neighbours changed a lot, when a node that was reached directly now needs a repeater, or when its route changed together with a signal shift of 20 dB or more. `ZWaveNodeMovedEvent` is published. A successful `RebuildNodeRoutesAsync` clears it. |
| Analysis | `AnalyzeMesh()` returns a score, hops per node, the links to draw and **findings** with a plain reason and a `SuggestedAction`. Rules: dead node, moved node, no neighbours, no direct link and one repeater (or none), single point of failure, weak signal, failed hop, backup route only, long route, battery node or dead node on a route, unreliable node, a battery node that stopped waking up, one-way links, repeater load, missing or old neighbour tables. Thresholds are in `MeshAnalyzerOptions`. `MeshAnalyzer.Analyze(snapshot)` is pure and works on any `MeshSnapshot`. |
| Link test | `TestLinkAsync(nodeId, count)`: No Operation frames at the lowest priority; success rate, timing, route and signal. A node that sleeps must be awake. |
| Healing | `HealNetworkAsync(options, progress, ct)` rebuilds the routes node by node, closest to the controller first. Battery nodes are done at their wake-up, each waiting on its own; a node that falls asleep half way continues where it stopped at its next wake-up (`WakeUpRounds`, default 4), and one whose neighbour update worked but not the rest is reported as `Partial`. Progress lists the nodes still waiting. One run at a time. **It writes to the controller and the nodes.** The library has no timer: an application decides when to run it. |

All of it is saved in the network cache, so the view is not empty after a restart.

```csharp
var mesh = zwave.AnalyzeMesh().Value!;
foreach (var f in mesh.Findings.Where(f => f.Severity >= FindingSeverity.Warning))
    Console.WriteLine($"{f.Severity}: {f.Title} - {f.Why} ({f.Action})");

var run = await zwave.HealNetworkAsync(new HealOptions { OnlyFlagged = true });   // when YOU decide
```

| Event | When |
|---|---|
| `ZWaveNodeRoutesChangedEvent` | A node's last working route changed (not for signal alone). |
| `ZWaveNeighborsRefreshedEvent` | The neighbour tables were read; lists the nodes found to have moved. |
| `ZWaveNodeMovedEvent` | A node is thought to have moved. |
| `ZWaveHealProgressEvent` | A heal run made progress. |

## Firmware of the stick

```csharp
var file = await File.ReadAllBytesAsync("ZST39_v1.40.gbl");
var r = await controller.UpdateControllerFirmwareAsync("ZST39_v1.40.gbl", file, new Progress<ControllerFirmwareUpdateProgress>(p => Show(p.Progress)));

if (r.IsFailure) { /* it could not start, or was cancelled */ }
else if (!r.Value!.Success) { /* it failed: see Status, Message and Mode */ }
```

700/800-series sticks take a `.gbl` file through their bootloader; 500-series sticks take the image into their memory. The driver
picks the right way. Commands to nodes wait meanwhile, and the library connects again afterwards.

> [!WARNING]
> The file must be made for exactly this stick. The bootloader erases the old firmware with the first block, so after a failed or
> cancelled update the stick has no working firmware until an update succeeds. The file format is checked before anything is erased;
> whether the file fits the stick is checked by the bootloader, which is after that.

`Mode` tells what the stick runs. In the bootloader (`SerialMode.Bootloader`) only a firmware can be sent. After a failed update, start
another one; the library keeps the stick reachable for that. If the application was restarted in between, set `bootloaderMode` to
`allow` first. `EnterBootloaderAsync` and `LeaveBootloaderAsync` do the steps by hand.

## Commands to the stick

| Call | Meaning |
|---|---|
| `house.ShutdownAsync()` | Prepares a 700/800-series stick for being unplugged and stops the controller. |
| `house.Driver.SetLongRangeChannelAsync(LongRangeChannel.A)` | Long Range channel A, B, or `Auto` when the stick supports it. `GetLongRangeChannelAsync` reads it. |
| `house.Driver.StartWatchdogAsync()` | Restarts a 700/800-series stick that hangs. Recent firmware does this on its own. Call it after every connect; it is off after a restart of the application. |

## Moving a network to another stick

The stick's memory (NVM) holds the network: home ID, node list and routes. A backup from any 500, 700 or 800-series stick can be restored
on any other; it is converted to the format of the stick it is written to:

```csharp
var backup = (await oldStick.Driver!.BackupNvmRawAsync()).ValueOrThrow();
await File.WriteAllBytesAsync("old-stick.bin", backup);

(await newStick.Driver!.RestoreNvmAsync(backup)).ThrowIfFailure();
```

> [!WARNING]
> A restore replaces the network of the target stick. If it is interrupted while writing, the stick can become unusable. Make a backup
> of the target first, and never run two sticks with the same network at once.

- Nothing is written when the present memory cannot be read or the backup cannot be converted. 500-series sticks need SDK 6.61 or
  newer. When the format of both the backup and the stick is unknown, only the size is checked.
- The security keys are not in the backup: copy `keys.json` too.
- Some 800-series sticks do not tell their SDK version. The backup is then written in the oldest format, which their firmware
  upgrades. Try this on a spare stick first.
- `RestoreNvmRawAsync` writes a backup as it is, for the same kind of stick. `EditNvmAsync` changes single values.
  `NvmConverter`, `NvmEditor` and `NvmJson` in `CL.ZWave.Nvm` work on files, without a stick; the JSON is that of zwave-js.

## Network cache

Interview results are saved as JSON in `<name>/zwave-<homeid>.json`:

- protocol info and device classes;
- supported CCs and their versions;
- granted security classes;
- the interview stage, the values and their metadata (labels, ranges, states);
- the controller's own associations.

The cache is written after each node becomes ready, when the controller's associations change, and at stop. A cache from another network (different home ID) is
ignored.

## Serial trace

Each frame on the wire is described in one line, for example `» REQ SendData node 12 · WakeUp 0x08 · cb 0x0A | 01 09 00 13 …`.
Next to the frames, the driver traces each node command as it understood it, after decryption and unwrapping, for
example `« node 12 UserCodeReport userId=0 userIdStatus=Enabled rawCode=…`. Encrypted frames are only named on the
frame line; their content shows on the command line.

- **Log files:** with `serialLog: true` on a controller, both kinds go to a file of their own through the CodeLogic
  logger. Frames are also logged at Trace level in the library log.
- **Live:** `ZWaveLibrary.SerialTraced` (controller name and `SerialTraceEntry`), `ZWaveController.SerialTraced`, or
  without the library `SerialApiHost.FrameTraced` and `ZWaveDriver.CommandTraced`. Attach before Start to see the
  start-up frames.
- **Decoding:** `SerialTraceDecoder.Frame` and `.Command`. Decoding is read-only and best effort; it never touches
  security state.

## Device files

The library contains no device data, only the engine that reads it. Device knowledge lives in JSON files that the
application supplies. There are two per device, in a folder per manufacturer:

| File | Read by | Contains |
|---|---|---|
| `<manufacturer>/<device>.json` | the driver | products it matches, interview adjustments, parameters, associations, value overrides, wake-up queries, features |
| `<manufacturer>/<device>.app.json` | applications | views made of generic widgets |

- **Starting collection:** the repository's `CL.ZWave/devices` folder. Its `README.md` describes the format, and
  `schema/` holds JSON Schemas for editors.
- **Loading folders:** through `deviceFolders`, or in code:

```csharp
var repo = DeviceRepository.Load("my-devices", "devices");       // the first folder wins
var driver = new ZWaveDriver(host, new ZWaveDriverOptions { DeviceRepository = repo });
// with the library: zwave.DeviceRepository.AddFolder(...) before Start, or "deviceFolders" in the config
foreach (var e in repo.Errors) logger.Warning(e.ToString()); // a bad file is skipped, with its field path
```

- **When a file is attached:** once Manufacturer Specific is known, during the interview or from the cache. The
  driver picks the file from the earliest folder, then the most specific match. Firmware ranges are checked when the
  version is known.
- **What it changes:** the node gets a `DeviceFileHandler`, which applies:
  - `interview.skip`: CCs left out of the interview.
  - `interview.userCodes`: first interview leaves the codes (`leave`, the default), reads them (`query`) or deletes them
    (`clear`). zwave-js deletes them; CL.ZWave only does so when asked here or with
    `UserCodeCc.ClearUserCodesOnFirstInterview`.
  - `associations` with `lifeline: true`: the controller is added to these groups, also on devices without Z-Wave
    Plus.
  - `parameters`: label, range, default, unit and options as value metadata.
    - Bit-mask partials and firmware ranges are supported.
    - With `interview.readParameters` (the default), the values are read after the interview. Configuration CC v1
      and v2 cannot list their parameters themselves.
  - `values`: metadata overrides (such as a setpoint range), and presets that an interviewer trusts instead of
    probing (such as the supported setpoint types).
  - `queryOnWakeup`: values read at every wake-up.
  - `compat`: fixes for devices that do not follow the specification (see below).
  - `recommended { value, reason }` on parameters and values: the optimized settings (see below).
  - `features`: device workflows, each a generic type.
- **Node API:** `node.DeviceFile`, `node.AppFile`, `node.GetFeature<T>(id)`.

### Compat

Device quirks are fixed by kind, not by device: each `compat` option is generic code (`CL.ZWave.Devices.Compat`),
and every device that makes the same mistake uses the same option. They correspond to zwave-js compat flags.

| Option | Fixes | zwave-js | Example |
|---|---|---|---|
| `basicSet: "binarySensor"` | Basic Set is really a sensor state (motion) | `mapBasicSet` | Aeotec MultiSensor 6 |
| `basicSet: "event"` | Basic Set is a button press, not a state | `mapBasicSet` | remotes |
| `floatEncoding: { precision, size }` | the device only accepts one number encoding in setpoints | `overrideFloatEncoding` | Everspring AC301 |
| `supervision: false` | the device claims Supervision but answers it wrongly | removed Supervision CC | Everspring AC301 |

Without `compat`, Basic commands are read as zwave-js reads them: a Basic Report is mapped onto the CC the device
class stands for (Binary Sensor, Binary Switch, Multilevel Switch), and a Basic Set is the Basic current value.

### Optimized settings

A device file can recommend settings that make the device report reliably with CL.ZWave, each with its reason. The
files in `CL.ZWave/devices` do this for all six devices: the MultiSensor 6 (motion as Binary Sensor reports, all
readings in the timed reports), the TZWP-102 (status and power reports), the AC301 (temperature report period), the
LC-13 and the keypad (wake-up interval) and the AN179 (shortest report delay).

- `DeviceFileHandler.Recommendations` lists them for a node, with the current value and whether it is in place.
- `ApplyRecommendedAsync` writes the ones that differ. A sleeping device gets them all at its next wake-up.
- Views: every such device gets a `recommendations` widget ("Optimized settings") at the top of its first view, and
  parameter widgets carry `Recommended`. `WidgetActionKind.Recommended` runs the apply from an application.
- The wake-up interval can now be written like any value (`WakeUpCc.WakeUpInterval`); the controller is set as the
  node to notify.

### Features

A feature type is generic code that any device file can use with its own settings. The library registers
`credentialSlots`; applications add their own types with `FeatureRegistry.Register`.

**`credentialSlots`:** User Code slots that hold tags or codes, optionally learned from what the device reads. It
covers keypads such as the Wintop/Zipato Mini Keypad RFID:

- When someone presses **Home** and swipes a tag, the keypad reports the raw bytes as user 0.
- Writing those exact bytes into slot 1–10 makes it accept the tag. This is the Jeedom/OpenZWave flow.
- The keypad sleeps, so writes go out at its next wake-up (**Home**, **1**, **Enter**).

```json
"features": [ { "type": "credentialSlots", "id": "slots", "learnFrom": { "userId": 0 },
                "slots": { "from": 1, "to": 10 }, "codeLength": 10, "raw": true, "clear": "zeros", "unique": true } ]
```

```csharp
var slots = driver.Nodes[12].GetFeature<CredentialSlotsFeature>("slots")!;
var learned = await slots.LearnAsync(slot: 3);           // then: Home + swipe, then Home, 1, Enter
await slots.StoreAsync(4, Convert.FromHexString("0102030405060708090A")); // e.g. tags exported from Jeedom
await slots.ClearAsync(5);
slots.CredentialRead += bytes => logger.Info($"read {Convert.ToHexString(bytes)}");
```

Every read is also reported as the feature event `credentialRead` (`driver.FeatureEvent`, or `ZWaveFeatureEvent` on
the event bus). Its data holds the credential as text, `learning`, and `slot`: the slot that already holds it, or
null. A credential the device already knows is not read out: the Mini Keypad RFID reports an Access Control event
("Keypad unlock operation", user N) instead, which the feature reports as `credentialUsed` with the `slot`. Writes and
reads of slots report `slotsChanged`.

The same actions are available to applications as `learn`, `store`, `clear`, `read` (one slot) and `refresh` (all) through
`InvokeAsync(node, new WidgetAction(WidgetActionKind.Feature, Feature: "slots", Action: "learn", Argument: ...))`.

### Views

`ViewBuilder.Build(node)` (or `controller.GetViews(node)`) returns a `NodeView`: the views of the node's app file,
resolved against its values.

- **Each widget comes with:** its current value and metadata (unit, range, states, writeable), the value it writes
  to, its actions, and any feature state. Widgets for values the node does not have are left out.
- **Nodes without an app file** get a generic view:
  - switches, dimmers and thermostats;
  - sensors, meters and notification states;
  - the battery;
  - a settings view with every configuration parameter.
- **Widget types:** `switch`, `slider`, `sensor`, `binarySensor`, `meter`, `thermostat`, `battery`, `select`,
  `parameter`, `parameters`, `button`, `event`, `info`, `section`, `credentialSlots` and `recommendations`.
- **Writes, reads and feature actions** go through `controller.InvokeAsync(node, WidgetAction)`.
- **Demo:** `CL.ZWave/demoapp` is a small ASP.NET Core app that draws these views in a browser. It is read-only unless
  started with `--allow-writes`.

## Device handlers

For the rare case that a file cannot express, a **device handler** is device-specific C# code, attached to nodes by
manufacturer and product ID. Code handlers are checked before device files. A handler can:

- leave a CC out of the interview (`SkipInterview`);
- run extra queries or settings once the interview is done (`OnInterviewCompleteAsync`);
- take over received commands that the device sends in a non-standard way (`OnCommandReceived`, return `true` to skip
  the generic value handling);
- react to wake-ups (`OnWakeUp`);
- map received commands to other values (`MapValues`), change commands before they are sent (`OnSendingCommand`) or
  turn off Supervision (`UseSupervision`): the hooks the `compat` options use;
- supply interview overrides (`LifelineGroups`, `UserCodes`, `IsPreset`).

```csharp
public sealed class MySwitch : DeviceHandler
{
    public override bool SkipInterview(CommandClasses cc, byte endpoint) => cc == CommandClasses.Indicator;
}

zwave.Devices.Add(new DeviceDefinition("My switch", [new DeviceMatch(0x0123, 0x0001, 0x0002)], () => new MySwitch()));
// or, without the library: new ZWaveDriverOptions { Devices = [ ... ] }
```

Get a node's handler with `node.Device` or `node.GetDevice<T>()`.

### Libraries for one manufacturer

CL.ZWave has nothing in it that belongs to one manufacturer. What a manufacturer adds goes into a library of its own, with
device handlers. `GetDefinition` says how a command class works on that device; null means the standard way:

| The device has | The handler returns |
|---|---|
| more commands in a standard class | `BinarySwitchCc.Definition.WithCommands(...)` |
| another way to set, read or interview it | `BinarySwitchCc.Definition with { SetValue = ... }` |
| data behind Manufacturer Proprietary | `ManufacturerProprietaryCc.Definition.WithCommands(...)`, with the parser under 0 |
| a command class of its own | a new `CcDefinition` |

```csharp
public sealed class AcmeBlind : DeviceHandler
{
    private static readonly CcDefinition Switch = BinarySwitchCc.Definition.WithCommands(new Dictionary<byte, CcParser>
    {
        [0x12] = (frame, _) => new TiltReport(frame.Reader().ReadByte()),   // your own CommandClass, with GetValues()
    }) with
    {
        SetValue = (id, value, options) => id.Property == "tilt"
            ? new RawCommand(CommandClasses.BinarySwitch, 0x10, new[] { (byte)Cch.ToInt(value) })
            : BinarySwitchCc.Definition.SetValue!(id, value, options),
    };

    public override CcDefinition? GetDefinition(CommandClasses cc) => cc == CommandClasses.BinarySwitch ? Switch : null;
}
```

- **Values** from these commands work like all others: `SetValueAsync`, polling, groups, events and the network cache.
- **Only that device** is changed. Until its manufacturer and product are known, the standard version is used.
- **Locked:** security, Supervision, Multi Channel and the other wrapper classes. Commands to a secure node stay encrypted.
- **Errors** in the library are logged and do not stop the driver.
- **Together with a device file:** a node has one handler, and code comes before files. To add code to a device file, write a
  [feature](#features); it has `GetDefinition` too.
- **Without a library:** `RawCommand` sends any command to any device, and can wait for an answer:

```csharp
var answer = await driver.SendCommandAsync(new RawCommand(CommandClasses.BinarySwitch, 0x11, reportCommand: 0x12) { NodeId = 5 });
```

`tests/ZWave.TestDevice` is a complete example for a device that does not exist.

**Firmware files** in a manufacturer's own format are added with `FirmwareFile.Register`. `CL.ZWave.Aeotec` does this for Aeotec's
updaters; it is not published as a package yet.

## What is not included

- **No built-in device database:** the library ships no device files. The `CL.ZWave/devices` collection covers a few
  devices, converted from the zwave-js database. Of the zwave-js compat flags, only the ones device files can express
  are supported: lifeline groups, wake-up queries, preset query results, metadata overrides and [compat](#compat).
- **Zniffer:** listening to the radio traffic of other networks.

## Credits

Ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT, Copyright © 2018-2024 AlCalzone). Types ported
from it name their zwave-js source in their XML documentation.
