# CL.DeviceProtocols

Z-Wave and Zigbee for CodeLogic 5 applications. Your code works with devices, not with protocols: a lamp is turned on in the same way
whatever it speaks. It runs one or more networks, each with a USB stick or a serial-over-TCP bridge.

| | Z-Wave | Zigbee |
|---|---|---|
| **Sticks** | 500, 700 and 800 series | Silicon Labs (EmberZNet 7.4 or later) and Texas Instruments (Z-Stack 3.x.0, 3.0.x and 1.2) |
| **Security** | S2 and S0, SmartStart | network key, install codes |
| **Taking over a network** | keys of the PC Controller, zwave-js-ui, Home Assistant | the network on the stick, or a backup of Zigbee2MQTT or Home Assistant |
| **Ported from** | [zwave-js](https://github.com/zwave-js/zwave-js) | [zigbee-herdsman](https://github.com/Koenkk/zigbee-herdsman) |

Zigbee is new and was only tested against simulated sticks so far, not with real ones.

This package replaces `CodeLogic.ZWave`. If you used that one, read [Coming from CodeLogic.ZWave](#coming-from-codelogiczwave) before the first start.

```sh
dotnet add package CodeLogic.DeviceProtocols --prerelease
dotnet add package CodeLogic.DeviceProtocols.Catalog --prerelease   # optional: the product classes
```

## Quick start

```csharp
using CodeLogic;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Catalog;   // package CodeLogic.DeviceProtocols.Catalog
using static CodeLogic.CodeLogic;

await Libraries.LoadAsync<DeviceProtocolsLibrary>();
await ConfigureAsync();                      // the first run writes config.deviceprotocols.json
var home = Libraries.Get<DeviceProtocolsLibrary>()!;
home.UseCatalog();                           // know 8,316 products; before the start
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
[The demo app](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/CL.DeviceProtocols/demoapp) shows it as a web page.

**Back up the folder of each network** in the data directory of the library: it has the network keys. Without them the devices must be added again.

## Devices

Every device has the same three things: what it is (`Info`), what can be set (`Settings`) and what it can do (`Functions`).

```csharp
var device = home.Find("Kitchen/Radiator").ValueOrThrow();
if (device.As<IThermostat>() is { } t) await t.SetTemperatureAsync(21);
foreach (var section in device.Settings.Groups)
{
    Console.WriteLine(section.Group.Label);
    foreach (var setting in section.Settings) Console.WriteLine($"  {setting.Label}: {setting.Text}");
}
```

CL.DeviceProtocols has what is generic and nothing that belongs to one manufacturer. It runs devices that follow the standard also when no class knows
them. What is special is in [CodeLogic.DeviceProtocols.Catalog](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/CL.DeviceProtocols.Catalog), or in your application.

## Direct control, firmware and SmartStart

```csharp
// The kitchen switch also works the ceiling light, by radio, when this computer is off too.
var wall = network.Devices.First(d => d.Name == "Kitchen switch");
var lamp = network.Devices.First(d => d.Name == "Ceiling light");
if (wall.As<ILinks>() is { } links)
{
    var group = links.Groups.First(g => !g.IsLifeline);   // e.g. "On/Off Control"; the lifeline is the controller's own
    var linked = await links.LinkAsync(group.Id, lamp);    // links.CanLink(...) says why one is refused
}

// A Z-Wave device that joins by itself as soon as it gets power: the text of its QR code, or its 40 digit DSK.
if (network.CanExpectDevices) await network.ExpectDeviceAsync(qrText);

// New firmware, from a file of the manufacturer. A wrong file can leave the device unusable.
if (lamp.As<IFirmwareUpdate>() is { } firmware) await firmware.UpdateAsync("lamp_2.10.gbl", bytes);
```

Devices that can show which one they are have the function `identify`, and battery devices have the setting `WakeUpInterval`.

## Documentation

- [Overview and quick start](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/docs/libs/device-protocols/index.md)
- [The device contract](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/docs/libs/device-protocols/devices.md)
- [Z-Wave](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/docs/libs/device-protocols/zwave.md)
- [Zigbee](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/docs/libs/zigbee.md)
- [CL.DeviceProtocols.Catalog](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/docs/libs/device-catalog.md)

## Coming from CodeLogic.ZWave

The namespaces, the configuration file (`config.deviceprotocols.json`) and the data folder are new, and nothing is moved for you.
**Copy the network keys before the first start.** Without them the library makes new keys, and devices that were added with S2 or S0 stop answering.

1. Stop your application.
2. In `config.deviceprotocols.json`, give each Z-Wave network the name your controller had.
3. Copy the files in `Libraries/CL.ZWave/data/<name>/` (not `devices.json`) to `Libraries/CL.DeviceProtocols/data/<name>/`.
4. Copy `objects.json` from `Libraries/CL.ZWave/data/` to `Libraries/CL.DeviceProtocols/data/`, if you have one.

## Credits

The Z-Wave part is ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT, Copyright © 2018-2024 AlCalzone), the Zigbee part from
[zigbee-herdsman](https://github.com/Koenkk/zigbee-herdsman) (MIT, Copyright © 2019 Jack Wu, Simen Li, Hedy Wang and Koen Kanters). The
licenses are in `THIRD-PARTY-NOTICES.md`.

## Showing a product's settings

Use `Settings.Groups` to render only the populated sections for this device and firmware. General settings come first and Additional settings last. Equal orders follow the first appearance on the product. Settings inside a section retain product order. Filter hidden controls before displaying counts and skip sections with no visible settings.

Both the device description and live setting JSON include `group` with `key`, `label` and `order`. Group by key and sort by ascending order with a stable sort. Use the label as a heading or translate by key. For example, `motion` means Motion sensor and `light` means Light sensor. Settings discovered without recognizable metadata appear under Additional settings. Use the setting name for writes.
