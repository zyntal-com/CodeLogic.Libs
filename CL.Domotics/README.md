# CL.Domotics

Z-Wave and Zigbee for CodeLogic 5 applications. Your code works with devices, not with protocols: a lamp is turned on in the same way
whatever it speaks. It runs one or more networks, each with a USB stick or a serial-over-TCP bridge.

| | Z-Wave | Zigbee |
|---|---|---|
| **Sticks** | 500, 700 and 800 series | Silicon Labs (EmberZNet 7.4 or later) and Texas Instruments (Z-Stack 3.x.0, 3.0.x and 1.2) |
| **Security** | S2 and S0, SmartStart | network key, install codes |
| **Taking over a network** | keys of the PC Controller, zwave-js-ui, Home Assistant | the network on the stick, or a backup of Zigbee2MQTT or Home Assistant |
| **Ported from** | [zwave-js](https://github.com/zwave-js/zwave-js) | [zigbee-herdsman](https://github.com/Koenkk/zigbee-herdsman) |

Zigbee is new and was only tested against simulated sticks so far, not with real ones.

## Quick start

```csharp
using CL.Domotics;
using CL.Domotics.Devices;   // package CodeLogic.Domotics.Devices
using static CodeLogic.CodeLogic;

await Libraries.LoadAsync<DomoticsLibrary>();
await ConfigureAsync();                      // the first run writes config.domotics.json
var home = Libraries.Get<DomoticsLibrary>()!;
home.UseDevices();                           // know 8,316 products; before the start
await StartAsync();

foreach (var device in home.Devices) Console.WriteLine($"{device.Path}: {device.Info.FullName}");
GetEventBus().Subscribe<StateChangedEvent>(e => Console.WriteLine($"{e.Device.Name}: {e.State.Label} is {e.State.Value} {e.State.Unit}"));
await home.RunAsync("Kitchen/Lamp", "turnOn");
```

```json
{
  "networks": [
    { "name": "House", "protocol": "zwave", "port": "COM3" },
    { "name": "Garden", "protocol": "zigbee", "tcpHost": "192.168.1.20", "tcpPort": 6638 }
  ]
}
```

Or let a person do it: `home.Guides.Start("addNetwork")` finds the stick, says what is on it, and takes over or makes a network.
[The demo app](demoapp/) shows it as a web page.

**Back up the folder of each network** in the data directory of the library: it has the network keys. Without them the devices must be added again.

## Devices

Every device has the same three things: what it is (`Info`), what can be set (`Settings`) and what it can do (`Functions`).

```csharp
var device = home.Find("Kitchen/Radiator").ValueOrThrow();
if (device.As<IThermostat>() is { } t) await t.SetTemperatureAsync(21);
foreach (var s in device.Settings) Console.WriteLine($"{s.Label}: {s.Text}");
```

CL.Domotics has what is generic and nothing that belongs to one manufacturer. It runs devices that follow the standard also when no class knows
them. What is special is in [CodeLogic.Domotics.Devices](../CL.Domotics.Devices/), or in your application.

## Documentation

- [Zigbee](../docs/libs/zigbee.md)
- [CL.Domotics.Devices](../docs/libs/zwave-devices.md)

## Credits

The Z-Wave part is ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT, Copyright © 2018-2024 AlCalzone), the Zigbee part from
[zigbee-herdsman](https://github.com/Koenkk/zigbee-herdsman) (MIT, Copyright © 2019 Jack Wu, Simen Li, Hedy Wang and Koen Kanters). The
licenses are in `THIRD-PARTY-NOTICES.md`.
