# CL.ZWave.Devices

> Classes for real Z-Wave devices: their settings, functions and fixes.

[`CL.ZWave`](../CL.ZWave/) speaks Z-Wave and has everything that is generic. `CL.ZWave.Devices` only has what is special about a
device or a manufacturer. All manufacturers are in this one package.

```csharp
await Libraries.LoadAsync<ZWaveLibrary>();
await CodeLogic.ConfigureAsync();
var zwave = Libraries.Get<ZWaveLibrary>()!;
zwave.UseDevices();                          // before Start; or only some: UseDevices(DanfossDevices.All)
await CodeLogic.StartAsync();

var controller = zwave.Controller().ValueOrThrow();
if (controller.GetDevice(9).ValueOrThrow() is LC13 radiator)
{
    await radiator.SetTemperatureAsync(21);  // sent at its next wake-up
    await radiator.Settings.WakeUpInterval.SetAsync(300);
}
```

## Devices

| Manufacturer | Class | Device | What it has of its own |
|---|---|---|---|
| Aeotec | `MultiSensor6` | MultiSensor 6 (ZW100) | motion, temperature, humidity, light, UV |
| Danfoss | `LC13` | LC-13 Living Connect | `SetTemperatureAsync`; reads battery and setpoint at every wake-up |
| Everspring | `AC301` | AC301 radiator valve (Popp, Stella Z) | `SetTemperatureAsync`, `SetEnergySavingTemperatureAsync`; the number encoding it needs |
| Everspring | `AN179` | AN179 / HAN02 in-wall switch | `TurnOnAsync`, `TurnOffAsync` |
| Telldus | `TZWP102` | TZWP-102 plug | on/off, power, energy, `ResetEnergyAsync` |
| Wintop | `MiniKeypadRfid` | Mini Keypad RFID (Zipato, Vision, Schlage) | `Slots`: learn, store and clear tags and codes |

`UseDevices()` also makes CL.ZWave read the firmware from Aeotec's Windows updaters (`.exe`, `.ex_`).

## Structure

```
CL.ZWave.Devices/src/
  ZWaveDevices.cs                 the list of all devices, and UseDevices()
  Manufacturers/
    Danfoss/
      DanfossDevices.cs           the list of this manufacturer
      LC13/
        LC13.cs                   what it is, does and needs
        LC13Settings.cs           its settings
    Aeotec/
      MultiSensor6/
      Shared/                     what several Aeotec devices use
```

## Adding a device

1. Add a folder with the class and its settings (see [Writing a device](../docs/libs/zwave.md#writing-a-device)).
2. Add its `CatalogEntry` to the list of the manufacturer. A new manufacturer also goes into `ZWaveDevices.All`.

If something is useful for devices of other manufacturers too, it belongs in `CL.ZWave`.

## Credits

The settings come from the device database of [zwave-js](https://github.com/zwave-js/zwave-js) (MIT, Copyright © 2018-2024
AlCalzone). Each settings class names its source file.
