# CL.DeviceProtocols.Catalog

> Classes for 8,316 real devices of 963 brands: 5,941 for Zigbee and 2,375 for Z-Wave, with their settings, instructions and fixes.

[`CL.DeviceProtocols`](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/CL.DeviceProtocols) speaks the protocols and has everything that is generic. `CL.DeviceProtocols.Catalog` only has what is special about a device or
a manufacturer. All manufacturers and protocols are in this one package.

## Startup

```sh
dotnet add package CodeLogic.DeviceProtocols.Catalog --prerelease
```

It replaces `CodeLogic.ZWave.Devices`.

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

```csharp
if (device.As<IThermostat>() is { } t) await t.SetTemperatureAsync(21);      // any device that can do it
if (device is ZEN72 dimmer) await dimmer.Settings.AutoTurnOffTimer.SetAsync(30);   // one product
var found = Catalog.Search("aqara button", ProtocolNames.Zigbee);            // what is there
```

## What a class has

- **Info:** name, manual, instructions, and in `Source` where the information is from, with its license. `Notes` says what is missing.
- **Settings:** a property per setting, with range, options and unit.
- **What it does differently:** places of values, buttons, and fixes. CL.DeviceProtocols takes care of it.

What manufacturers do in all their devices is in `Shared` folders: the data points of Tuya, the packed reports of Xiaomi and Aqara, the buttons
of IKEA, Philips Hue and Legrand.

Six Z-Wave devices are written by hand and have views and methods of their own: Aeotec MultiSensor 6, Danfoss LC-13, Everspring AC301 and
AN179, Telldus TZWP-102 and Wintop Mini Keypad RFID.

## Where they are from

| Source | Products | License |
|---|---|---|
| [zigbee-herdsman-converters](https://github.com/Koenkk/zigbee-herdsman-converters) 26.146.0 | 5,659 (860 are other names of the same) | MIT |
| [zwave-js](https://github.com/zwave-js/zwave-js) 15.34.1 | 2,375, with those written by hand | MIT |
| [SmartThings Edge Drivers](https://github.com/SmartThingsCommunity/SmartThingsEdgeDrivers) | 226 | Apache-2.0 |
| [ZHA Device Handlers](https://github.com/zigpy/zha-device-handlers) 2.5.1 | 30 | Apache-2.0 |
| [deCONZ](https://github.com/dresden-elektronik/deconz-rest-plugin) | 26 | BSD-3-Clause |

Of the first, 3,419 of the 4,799 products are complete, and 91.4 % of all their features are here. The products of the last three are only
recognised and named; they do what the Zigbee standard has. The licenses are in `THIRD-PARTY-NOTICES.md`.

## Structure

```
CL.DeviceProtocols.Catalog/
  src/
    Catalog.cs, Catalog.g.cs      UseCatalog(), and the list of all brands
    Zooz/
      ZoozDevices.g.cs            the list of this brand
      ZEN72/
        ZEN72.g.cs                Z-Wave, made from zwave-js
        ZEN72.cs                  what we add to it, if anything
    Aqara/
      WSEUK03/
        WSEUK03.zigbee.g.cs       Zigbee, made from zigbee-herdsman-converters
    Tuya/
      Shared/                     what all devices of Tuya do
  tools/Generate.cs               writes the Z-Wave classes
  tools/zigbee/                   writes the Zigbee classes (.zigbee.g.cs and .more.g.cs)
```

## Changing a device

- **Add to a product:** write `ZEN72.cs` next to `ZEN72.g.cs`, as a `partial class` with `Customize()`. The next update keeps it.
- **Write one by hand:** a folder with your class and its `DeviceEntry`, see [Zigbee](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/docs/libs/zigbee.md#a-product-of-your-own), and
  for Z-Wave [Danfoss LC-13](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/CL.DeviceProtocols.Catalog/src/Danfoss/LC13) as an example.
- **Update Z-Wave:** `dotnet run CL.DeviceProtocols.Catalog/tools/Generate.cs -- <folder of zwave-js>`.
- **Update Zigbee:** `npm install zigbee-herdsman-converters` in an empty folder, then in `tools/zigbee`: `probe.cjs` (runs every converter and
  notes what it does), `devices.cjs`, `quirks.py` and `more.cjs`. Each says at its top how to call it.

If something is useful for devices of other manufacturers too, it belongs in `CL.DeviceProtocols`.

## Product settings sections

The Aeotec MultiSensor 6 groups its motion timeout and sensitivity under Motion sensor. Light sensor includes luminance thresholds, report switches and calibration. The Aqara DJT11LM places sensitivity under Vibration sensor. Only sections with settings on the current device appear.

When adding a product, assign `Group` on each hand-written setting. Both generators use `tools/setting-groups.json` for shared property names and `tools/setting-group-overrides.json` for product-specific choices. The override key is the brand and class folder joined by a slash, then the setting property name. Check ambiguous controls against the product description. A missing mapping stops generation. For a unique hand-written group, use a product-qualified key such as `vendor/model/feature` and a descriptive heading.
