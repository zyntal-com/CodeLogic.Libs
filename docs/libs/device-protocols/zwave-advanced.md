# Z-Wave driver and command classes

The [device contract](devices.md) is enough for most applications. When a product has something that is not in it, the Z-Wave layer below is
open.

```
Device            ← the same for every protocol
ZWaveNetwork      ← nodes, mesh, stick
ZWaveDriver       ← values, commands, routes, NVM, firmware
command classes   ← the frames
serial API        ← the stick
```

```csharp
var zwave = (ZWaveNetwork)home.Network("House").ValueOrThrow();
var driver = zwave.Driver;                  // null while the stick is not connected
```

## Values

Everything a node has is a *value*, named by command class, property and endpoint, as in zwave-js.

```csharp
await zwave.SetValueAsync(5, BinarySwitchCc.TargetValue(), true);
var current = await zwave.PollValueAsync(5, BinarySwitchCc.CurrentValue());   // ask the node
```

Changes come as `ZWaveValueChangedEvent`, and things without a value, such as scene presses, as `ZWaveValueNotificationEvent` and
`ZWaveNodeNotificationEvent`.

## Command classes

All 69 command classes that zwave-js implements are here, with the same versions and commands, and 8 more built from the public
specification: HRV Status and Control, Schedule, Simple AV Control, All Switch, Pulse Meter, Move To Position Window Covering and Sensor
Configuration. Those 8 have not been tried on real devices.

`driver.SendCommandAsync` sends any command of a class, and a device class can replace a class for one product with
`ZWavePart.GetDefinition`. Security and wrapper classes are locked, and encryption cannot be turned off.

## Following the radio

```csharp
zwave.SerialTraced += entry => Console.WriteLine(entry);
```

The network option `serialLog` writes the same to a file.

> [!CAUTION]
> The trace has user codes and tags in clear text.

## Errors

Errors of the library are the [common ones](configuration.md#errors). What only Z-Wave has is in `ZWaveErrors`, with codes that start with
`deviceprotocols.zwave.`, for example `ack_timeout`, `decrypt_failed`, `qr_code_invalid` or `route_failed`.
