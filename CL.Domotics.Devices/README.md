# CL.Domotics.Devices

> Classes for 2,375 real Z-Wave devices of 402 brands: their settings, instructions and fixes.

[`CL.Domotics`](../CL.Domotics/) speaks Z-Wave and has everything that is generic. `CL.Domotics.Devices` only has what is special about a
device or a manufacturer. All manufacturers are in this one package.

```csharp
await Libraries.LoadAsync<ZWaveLibrary>();
await CodeLogic.ConfigureAsync();
var zwave = Libraries.Get<ZWaveLibrary>()!;
zwave.UseDevices();                          // before Start; or only some: UseDevices(ZoozDevices.All)
await CodeLogic.StartAsync();

var controller = zwave.Controller().ValueOrThrow();
var device = controller.GetDevice(9).ValueOrThrow();

if (device.As<IThermostat>() is { } t)       // any device that can do it
    await t.SetTemperatureAsync(21);
if (device is ZEN72 dimmer)                  // one product
    await dimmer.Settings.AutoTurnOffTimer.SetAsync(30);
```

[What devices can do](../docs/libs/zwave.md#what-devices-can-do) is the same for all of them, also for those that are not in this package.

## What a class has

- **Settings:** a property per setting, with range, options, unit and factory setting, for the firmware that the device has.
- **Info:** name, manual, and how to include, exclude, reset and wake it, as far as they are known. Names of buttons and endpoints.
- **Fixes:** what the device does differently from the specification. CL.Domotics takes care of it.

Six devices are written by hand and have views, recommended settings and methods of their own:

| Manufacturer | Class | Device | What it has of its own |
|---|---|---|---|
| Aeotec | `MultiSensor6` | MultiSensor 6 (ZW100) | motion, temperature, humidity, light, UV |
| Danfoss | `LC13` | LC-13 Living Connect | `SetTemperatureAsync`; reads battery and setpoint at every wake-up |
| Everspring | `AC301` | AC301 radiator valve (Popp, Stella Z) | `SetTemperatureAsync`, `SetEnergySavingTemperatureAsync`; the number encoding it needs |
| Everspring | `AN179` | AN179 / HAN02 in-wall switch | `TurnOnAsync`, `TurnOffAsync` |
| Telldus | `TZWP102` | TZWP-102 plug | on/off, power, energy, `ResetEnergyAsync` |
| Wintop | `MiniKeypadRfid` | Mini Keypad RFID (Zipato, Vision, Schlage) | `Slots`: learn, store and clear tags and codes |

Fibaro's Roller Shutter 2 and 3 have the function `setTilt` for venetian blinds. `UseDevices()` also makes CL.Domotics read the firmware
from Aeotec's Windows updaters (`.exe`, `.ex_`).

## Structure

```
CL.Domotics.Devices/
  src/ZWaveDevices.cs             UseDevices()
  src/Manufacturers/
    AllDevices.g.cs               the list of all brands
    Zooz/
      ZoozDevices.g.cs            the list of this brand
      ZEN72/
        ZEN72.g.cs                made from the zwave-js database
        ZEN72.cs                  what we add to it, if anything
    Danfoss/
      LC13/
        LC13.cs, LC13Settings.cs  written by hand
    Fibaro/
      Shared/                     what several Fibaro devices use
  tools/Generate.cs               writes the .g.cs files
```

## Changing a device

- **Add to a product:** write `ZEN72.cs` next to `ZEN72.g.cs`. The next update keeps it:

```csharp
public partial class ZEN72
{
    partial void Customize() => AddFunction(new DeviceFunction("blink", "Blink", BlinkAsync, "It blinks."));
}
```

- **Write one by hand:** a folder with your class and its `CatalogEntry` (see [Writing a device](../docs/libs/zwave.md#writing-a-device)). The products in it are
  left out of the generated ones.
- **Update from zwave-js:** `dotnet run CL.Domotics.Devices/tools/Generate.cs -- <folder of zwave-js>`. It writes the lists too. It stops when
  the database has something new that it does not know.

If something is useful for devices of other manufacturers too, it belongs in `CL.Domotics`.

## Credits

The generated classes are made from the device database of [zwave-js](https://github.com/zwave-js/zwave-js) 15.34.1 (MIT, Copyright ©
2018-2024 AlCalzone). Each file names its source. The license is in `THIRD-PARTY-NOTICES.md`.
