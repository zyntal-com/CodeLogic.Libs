# The device contract

Every node of every network is a `Device`. It has the same shape whatever it speaks, so your code does not need to know the protocol or
the product.

| Part | Answers | |
|---|---|---|
| `Info` | What is it? | manufacturer, name, category, manual, instructions |
| `States` | What is it right now? | on, temperature, motion, battery ... |
| `Capabilities` | What can it do, in code? | `ISwitch`, `IDimmer`, `IThermostat` ... |
| `Functions` | What can it do, by name? | `turnOn`, `setLevel`, `identify` ... |
| `Settings` | How is it configured? | every setting with its range and unit |
| `Guides`, `Setup` | How is a person led through it? | see [Guides](guides.md) |

## Finding devices

```csharp
var all = home.Devices;                                     // every device of every network
var lamp = home.Find("Kitchen/Lamp").ValueOrThrow();        // a name, the end of its path, or its key "House/5"
var switches = home.All<ISwitch>();                         // every switch and outlet, with its device
```

| Property | |
|---|---|
| `Name` | the name you gave it, else manufacturer and product |
| `Path` | its name with its rooms, e.g. `House/Kitchen/Lamp` |
| `Key` | network and address, e.g. `House/5` |
| `IsReady` | it was read completely and can be used |
| `IsOnline` | it answers |
| `IsSleeping` | it runs on a battery and gets commands when it wakes up |
| `Power`, `Firmware`, `LastSeen` | null when not known |

## Capabilities: what it can do, in code

A capability is a contract that is the same for every device that has it. Ask for one with `As<T>()`; you get null when the device cannot.

```csharp
if (lamp.As<IDimmer>() is { } dimmer) await dimmer.SetLevelAsync(40, TimeSpan.FromSeconds(2));
else if (lamp.As<ISwitch>() is { } onOff) await onOff.TurnOnAsync();

var radiator = home.Find("Kitchen/Radiator").ValueOrThrow();
if (radiator.As<IThermostat>() is { } thermostat) await thermostat.SetTemperatureAsync(21);
```

| Contract | For | Members |
|---|---|---|
| `ISwitch` | anything on or off | `IsOn`, `TurnOnAsync`, `TurnOffAsync` |
| `IDimmer` | dimmers (also an `ISwitch`) | `Level`, `SetLevelAsync` |
| `IColorLight` | colour lights | `Color`, `SetColorAsync("ff8800")` |
| `IWhiteLight` | warm and cold white | `ColorTemperature`, `Warmest`, `Coldest`, `SetColorTemperatureAsync` |
| `ICover` | blinds, curtains, garage doors | `Position`, `OpenAsync`, `CloseAsync`, `StopAsync`, `SetPositionAsync` |
| `IThermostat` | heating and cooling | `Temperature`, `TargetTemperature`, `Modes`, `SetTemperatureAsync`, `SetModeAsync` |
| `ILock` | locks | `IsLocked`, `LockAsync`, `UnlockAsync` |
| `ISensor` | temperature, humidity, light ... | `Readings` |
| `IMeter` | consumption | `Readings`, `Power`, `Energy`, `ResetAsync` |
| `IDetector` | motion, door, water, smoke ... | `Detections` |
| `ISiren` | sirens and doorbells | `Tones`, `PlayAsync`, `StopAsync` |
| `IStatus` | a yes or no the device shows, e.g. armed | `IsActive`, `SetAsync` |
| `IBattery` | battery devices | `Level`, `IsLow` |
| `IButtons` | remotes, wall switches, keypads | `Buttons`; presses are [events](events.md#buttons) |
| `ICodeSlots` | keypads with tags and codes | `Slots`, `ReadNextAsync`, `StoreAsync`, `ClearAsync` |
| `ILinks` | controlling other devices directly | `Groups`, `LinkAsync`, `UnlinkAsync` (Z-Wave) |
| `IIdentify` | showing which one it is | `IdentifyAsync` (Z-Wave) |
| `IFirmwareUpdate` | new firmware by radio | `UpdateAsync` (Z-Wave) |

Zigbee devices have no `ILinks`, `IIdentify`, `IFirmwareUpdate`, `ICodeSlots` or `IStatus` yet.

### Devices with several outputs

A power strip or a double switch has endpoints. `All<T>()` gives each of them, and `As<T>(endpoint)` one of them.

```csharp
foreach (var outlet in strip.All<ISwitch>())
    Console.WriteLine($"{strip.NameOfEndpoint(outlet.Endpoint)}: {outlet.IsOn}");

await strip.RenameEndpointAsync(2, "Coffee machine");
```

## States: what it is right now

States have names that are the same for every device (`StateNames`), so one rule or one view works for all.

```csharp
foreach (var state in device.States)
    Console.WriteLine($"{state.Label}: {state.Text ?? state.Value ?? "?"} {state.Unit}");

var temperature = device.State(StateNames.Temperature)?.Number;
var open = device.State(StateNames.Door)?.Flag;             // true is open
```

| Member of `DeviceState` | |
|---|---|
| `Name`, `Label` | the name in code and for people |
| `Value`, `Flag`, `Number` | the value; null until the first one came |
| `Text`, `Options` | the value in words, when it has any |
| `Kind`, `Unit` | flag, number or text, known before the first value |
| `Endpoint`, `UpdatedAt` | which output, and since when |

## Functions: what it can do, by name

Functions are for menus, buttons, scripts and spoken commands. Those that follow from the capabilities have the same names everywhere; a
device class can add more.

```csharp
foreach (var function in device.Functions)
    Console.WriteLine($"{function.Name} ({function.Label}): {string.Join(", ", function.Arguments.Select(a => a.Name))}");

await device.RunAsync("setLevel", new() { ["level"] = 40 });
```

Each argument says its kind, label, limits and choices, so an application can draw a form. Arguments are checked before anything is sent.
On a device with several outputs, the optional argument `endpoint` picks one.

`turnOn`, `turnOff`, `setLevel`, `setColor`, `setColorTemperature`, `open`, `close`, `stop`, `setPosition`, `setTemperature`, `setMode`,
`lock`, `unlock`, `play`, `stopTone`, `setStatus`, `store`, `clear`, `identify`, `resetMeter`.

## Sleeping devices

A battery device listens only when it wakes up.

- A capability call such as `SetTemperatureAsync` completes when the device woke up and took it. Pass a cancellation token to stop waiting.
- `Device.RunAsync` and `RunForAllAsync` do not wait: the result has `IsQueued`, and `FunctionFinishedEvent` tells how it ended. Set
  `waitForSleeping: true` to wait anyway.

How often a Z-Wave device wakes up is its setting `WakeUpInterval`.

## Settings

```csharp
foreach (var section in device.Settings.Groups)
{
    Console.WriteLine(section.Group.Label);                 // "Motion sensor", "Reporting settings" ...
    foreach (var setting in section.Settings)
        Console.WriteLine($"  {setting.Label}: {setting.Text ?? "?"}");
}

if (device.Settings.Find("ReportInterval") is { } interval)
{
    var result = await interval.SetAsync(300);              // checked first; a number, a bool or the name of an option
    if (result.IsFailure) Console.WriteLine(result.Error!.Message);
}
```

| Member of `DeviceSetting` | |
|---|---|
| `Label`, `Description`, `Unit` | for people |
| `Min`, `Max`, `Allowed`, `Options`, `Default` | what it takes; `Range` and `Check` help to validate |
| `Value`, `Text` | as last reported or set |
| `SetAsync`, `ResetAsync`, `ReadAsync` | write, back to factory, read from the device |
| `IsReadOnly`, `IsWriteOnly`, `IsAdvanced`, `IsHidden` | how to show it |
| `IsDestructive` | ask the person before changing it |
| `Recommended` | a value this library recommends, and why |
| `Purpose` | what it is for, the same for every product (`SettingPurpose`), e.g. `timer.auto_off` |

`Purpose` lets you set the same thing on different products without knowing their parameter names:

```csharp
foreach (var setting in device.Settings.For(SettingPurpose.AutoOff)) Console.WriteLine(setting.Label);
```

`device.ApplyRecommendedAsync()` writes every recommended value that is not in place yet.

### Showing settings in a user interface

Draw `Settings.Groups`: it has only the sections that this device and firmware have. General settings come first, Additional settings last.
Leave out hidden settings before you count, and skip sections that end up empty. In JSON each setting has `group` with `key`, `label` and
`order`; group by the key, and use the setting name for writes.

## Changing a device

```csharp
await device.RenameAsync("Ceiling lamp");
await device.MoveAsync(home.Objects.Find("Kitchen").ValueOrThrow());
```

Reading a device again, from the start, finds what an update of your device package added:

```csharp
var fresh = await device.Network.ReadDeviceAsync(device);   // may be another object, of the class of its product
```

## Devices as JSON

For applications in other languages, `network.DescribeDevices()` gives what every device is, with its settings, functions and guides.
`SaveDevicesFileAsync()` writes it to `devices.json`, and the network option `devicesFile` keeps it up to date. It has no live values, codes
or keys.
