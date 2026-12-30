# CL.DeviceProtocols

> Z-Wave and Zigbee for CodeLogic 5 applications. Your code works with devices, not with protocols: a lamp is turned on in the same way
> whatever it speaks.

```sh
dotnet add package CodeLogic.DeviceProtocols --prerelease
dotnet add package CodeLogic.DeviceProtocols.Catalog --prerelease   # optional: the product classes
```

| | [Z-Wave](zwave.md) | [Zigbee](../zigbee.md) |
|---|---|---|
| **Sticks** | 500, 700 and 800 series | Silicon Labs (EmberZNet 7.4 or later) and Texas Instruments (Z-Stack 3.x.0, 3.0.x and 1.2) |
| **Security** | S2 and S0, SmartStart | network key, install codes |
| **Taking over a network** | keys of the PC Controller, zwave-js-ui, Home Assistant | the network on the stick, or a backup of Zigbee2MQTT or Home Assistant |
| **Ported from** | [zwave-js](https://github.com/zwave-js/zwave-js) | [zigbee-herdsman](https://github.com/Koenkk/zigbee-herdsman) |

> [!WARNING]
> These are preview packages. Zigbee has only been tested against simulated sticks and devices, not real ones. In Z-Wave, the SUC role,
> return routes and association groups are new and have also only been tested against simulated devices.

## How it works

```
your application
      │   devices, states, functions, events, guides        ← the same for every protocol
DeviceProtocolsLibrary
      ├── Network "House"   (Z-Wave)  ── stick on COM3
      └── Network "Garden"  (Zigbee)  ── bridge on 192.168.1.20:6638
                 │
          Device classes:  your own  →  the catalogue  →  what the device tells about itself
```

- The **library** runs any number of **networks**. A network is one stick (or serial-over-TCP bridge) and everything that belongs to it:
  its keys, its devices and their names.
- Every node of a network is a [**Device**](devices.md) with the same shape: what it is (`Info`), what can be set (`Settings`), what it can
  do (`Functions` and contracts such as `ISwitch`), and what it is right now (`States`).
- A device works without a class. A class from [CL.DeviceProtocols.Catalog](../device-catalog.md) or [from you](own-devices.md) adds what
  the device cannot tell about itself: names, settings, instructions and fixes.
- What happens is published on the CodeLogic event bus, with [the same events](events.md) for every protocol.

## Quick start

```csharp
using CodeLogic;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Catalog;   // package CodeLogic.DeviceProtocols.Catalog
using static CodeLogic.CodeLogic;

var started = await InitializeAsync(o => o.AppVersion = "1.0.0");
if (!started.Success) return;

await Libraries.LoadAsync<DeviceProtocolsLibrary>();
await ConfigureAsync();                      // the first run writes config.deviceprotocols.json
var home = Libraries.Get<DeviceProtocolsLibrary>()!;
home.UseCatalog();                           // the products of the catalogue; before the start
await StartAsync();

GetEventBus().Subscribe<StateChangedEvent>(e => Console.WriteLine($"{e.Device.Name}: {e.State.Label} is {e.State.Value} {e.State.Unit}"));
foreach (var device in home.Devices) Console.WriteLine($"{device.Path}: {device.Info.FullName}");

await home.RunAsync("Kitchen/Lamp", "turnOn");
Console.ReadLine();
await StopAsync();
```

Then tell it where your stick is, and start it again:

```json
{
  "networks": [
    { "name": "House", "protocol": "zwave", "port": "COM3" },
    { "name": "Garden", "protocol": "zigbee", "tcpHost": "192.168.1.20", "tcpPort": 6638 }
  ]
}
```

Or let a person do it: `home.Guides.Start("addNetwork")` finds the stick, says what is on it, and takes over or makes a network.
See [Guides](guides.md).

> [!IMPORTANT]
> **Back up the folder of each network** in the data directory of the library. It has the network keys. Without them the devices must be
> added again. See [Configuration and data](configuration.md#data-folder).

## Namespaces

The examples in these pages leave out most `using` lines.

| Namespace | What is in it |
|---|---|
| `CL.DeviceProtocols` | the library, networks, devices, contracts, settings, events |
| `CL.DeviceProtocols.Home` | `HomeObject`, summaries |
| `CL.DeviceProtocols.Guides` | guides and their steps |
| `CL.DeviceProtocols.Catalog`, `.Catalog.<Brand>` | `UseCatalog()` and the product classes |
| `CL.DeviceProtocols.Protocols.ZWave.Library` | `ZWaveNetwork`, Z-Wave events |
| `CL.DeviceProtocols.Protocols.ZWave.Driver` | `ZWaveDriver`, `HealOptions` |
| `CL.DeviceProtocols.Protocols.ZWave.Cc.Application`, `.Management`, `.Specialized` | command classes |
| `CL.DeviceProtocols.Protocols.ZWave.Controller` | `JoinNetworkOptions` |
| `CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability` | `RFRegion` |
| `CL.DeviceProtocols.Protocols.ZWave.Devices` | `ZWavePart`, `ZWaveConnection`, `ZWaveParameter` |
| `CL.DeviceProtocols.Protocols.Zigbee.Library` | `ZigbeeNetwork` |
| `CL.DeviceProtocols.Protocols.Zigbee.Devices`, `.Zigbee.Zcl` | `ZigbeePart`, `ZigbeeManufacturer`, `ZclType` |

## Where to go next

| You want to | Read |
|---|---|
| set up sticks and options | [Configuration and data](configuration.md) |
| use devices: switch, dim, read, configure | [The device contract](devices.md) |
| names, rooms, events, rules and scenes | [Home, events and rules](events.md) |
| add, replace and remove devices from a user interface | [Adding devices and guides](guides.md) |
| support a product yourself | [Your own device classes](own-devices.md) |
| Z-Wave: security, SmartStart, direct control, repair, firmware | [Z-Wave](zwave.md) |
| Zigbee: sticks, channels, backups | [Zigbee](../zigbee.md) |
| move from `CodeLogic.ZWave` | [Coming from CodeLogic.ZWave](migration.md) |

## Demo and sample

- [The demo app](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/CL.DeviceProtocols/demoapp) is a web page with rooms, devices,
  guides, rules and a map of the network. `dotnet run -c Release -- --simulate` runs it without a stick.
- [The home automation sample](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/samples/DeviceProtocols.HomeAutomation) is a console
  application with rules, a scene and guides in one file.

## Credits

The Z-Wave part is ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT, Copyright © 2018-2024 AlCalzone), the Zigbee part
from [zigbee-herdsman](https://github.com/Koenkk/zigbee-herdsman) (MIT, Copyright © 2019 Jack Wu, Simen Li, Hedy Wang and Koen Kanters).
The licenses are in `THIRD-PARTY-NOTICES.md` of the package.
