# Z-Wave

> Z-Wave networks with a 500, 700 or 800-series USB stick or a serial-over-TCP bridge. The driver is ported from
> [zwave-js](https://github.com/zwave-js/zwave-js).

| Page | What is in it |
|---|---|
| This page | setting up, security, keys, options |
| [Devices and direct control](zwave-devices.md) | adding with S2 and SmartStart, sleeping devices, association groups, locks and codes |
| [Mesh, firmware and maintenance](zwave-maintenance.md) | repair, device firmware, the stick's firmware and backup, joining another network |
| [Driver and command classes](zwave-advanced.md) | what is below the device model |

## Setting up

```json
{ "networks": [ { "name": "House", "protocol": "zwave", "port": "COM3" } ] }
```

On Linux, use the path under `/dev/serial/by-id/`: it stays the same when you plug the stick elsewhere.

`home.Guides.Start("addNetwork")` does it for a person: it finds the stick, reads it without changing it, asks for the keys of a network
that is already on it, and asks for the radio region.

At the first start the driver reads the stick, then interviews every node: which command classes it has, its values and its settings.
The result is cached, so later starts are quick. Battery devices are interviewed when they wake up.

## What the controller does by itself

- After a device is added, it gets a route back to the controller.
- A stick takes the SUC role when the network has none, so devices learn about changed routes.
- A removed device is taken out of the association groups of the others.
- It answers other nodes about itself: version, manufacturer, time, its own associations.
- Quiet devices are pinged, dead ones are pinged again with back-off, and old values are read again.

## Security and keys

| Class | Used for |
|---|---|
| S2 Access Control | locks, garage doors |
| S2 Authenticated | devices checked with their code |
| S2 Unauthenticated | encrypted, without that check |
| S0 | old secure devices |

The keys are in `keys.json` in the folder of the network. Missing keys are made at the first start. Long Range devices have keys of their
own.

```json
{
  "S2Unauthenticated": "...", "S2Authenticated": "...", "S2AccessControl": "...", "S0Legacy": "...",
  "LongRangeS2Authenticated": "...", "LongRangeS2AccessControl": "..."
}
```

> [!CAUTION]
> **Taking over an existing network:** put its keys in `keys.json` (32 hexadecimal characters each) before the first start, or use the guide
> `addNetwork`, which reads the text of the PC Controller, zwave-js-ui or Home Assistant. With new keys, devices that were added with S2 or
> S0 stop answering.

A command for a device that was added securely fails when its key is missing. It is never sent in plain.

## Options

In the part `zwave` of a network, or with `home.SetOptionsAsync`.

| Option | Default | |
|---|---|---|
| `interviewOnStart` | true | read new and unfinished nodes after the start |
| `reinterviewOnStart` | false | read every node from the beginning at every start |
| `skipSleepingOnStart` | false | leave battery devices out of that |
| `useCache` | true | keep what was read between restarts |
| `refreshOnConnect` | true | read changing values after a start or reconnect |
| `refreshStaleValues` | true | read values that were not reported for hours or days |
| `healthMinutes` | 60 | ping silent nodes; 0 turns it off |
| `polling`, `pollsPerMinute` | false, 6 | read values of devices that do not report them |
| `advertiseNodeInformation` | true | what other nodes see of the controller |
| `lookupUserIdInNotificationEvents` | false | add the user's code to lock events; codes are secrets |
| `reportTimeoutMs` | 1000 | how long to wait for a report |
| `sendAttempts` | 3 | tries when a node does not acknowledge |
| `bootloaderMode` | `Recover` | what to do with a stick that is in its bootloader |
| `serialLog` | false | write every frame to a file; it has codes in clear text |

## Not tested with real hardware

The driver is covered by tests against simulated sticks and nodes. The SUC role, return routes, association groups, SmartStart and firmware
updates through `IFirmwareUpdate` have not been tried on a real network yet. Back up a network you care about first: the
[stick backup](zwave-maintenance.md#backup-and-restore-of-the-stick) and `keys.json`.
