# CL.Zwave

Z-Wave for CodeLogic 5 applications. It runs one or more Z-Wave controllers: USB sticks (500, 700 and 800 series)
over the Serial API, or serial-over-TCP bridges. Each controller is configured as an entry in the `controllers` array
of `config.zwave.json`. It covers:

- **Security S2 and S0:** both directions, including inclusion with the S2 PIN and SmartStart.
- **Nodes:** a generic node interview, a value store, and events.
- **Network management:** inclusion, exclusion and failed nodes.

The protocol logic is a port of [zwave-js](https://github.com/zwave-js/zwave-js). Like zwave-js, it covers devices
generically from the Z-Wave specification. Unlike zwave-js, it has no built-in device database: device knowledge comes
from JSON device files that the application loads (see below). No third-party Z-Wave code is used:

- the serial port is `System.IO.Ports`;
- AES and AES-CCM come from .NET;
- AES-CMAC, CTR_DRBG and X25519 are implemented in the library.

## Quick start

```csharp
using CL.Zwave.Library;

await Libraries.LoadAsync<ZwaveLibrary>();
await CodeLogic.ConfigureAsync();        // first run writes config.zwave.json: set the controller's "port" (e.g. "COM3")
await CodeLogic.StartAsync();

var zwave = Libraries.Get<ZwaveLibrary>();
events.Subscribe<ZwaveValueChangedEvent>(e => logger.Info($"{e.Controller} node {e.NodeId}: {e.ValueId} = {e.Value}"));

// Switch node 5 on, on the default controller (Supervision is used when the node supports it).
await zwave.SetValueAsync(5, BinarySwitchCc.TargetValue(), true);
// Another stick by name.
await zwave.Controller("Garage").ValueOrThrow().SetValueAsync(3, BinarySwitchCc.TargetValue(), false);
```

```json
{ "controllers": [ { "name": "House", "port": "COM3" }, { "name": "Garage", "tcpHost": "192.168.1.20" } ] }
```

On first start, each controller gets `<name>/keys.json` in the library's data directory, with random network keys
for every security class. Back these files up: devices included with these keys cannot be controlled without them.

## Including a device

```csharp
var driver = zwave.Controller().ValueOrThrow().Driver!;
var result = await driver.IncludeNodeAsync(new InclusionOptions
{
    UserCallbacks = new InclusionUserCallbacks
    {
        GrantSecurityClassesAsync = (requested, ct) => Task.FromResult<InclusionGrant?>(requested),
        ValidateDskAndEnterPinAsync = (dsk, ct) => AskUserForPinAsync(dsk, ct),   // the 5 digits on the device label
    },
});
if (result.IsSuccess) logger.Info($"added node {result.Value!.Node.Id} with {result.Value.Node.HighestSecurityClass}");
```

## Device files

Device knowledge lives in JSON files outside the library, two per device:
- `<device>.json` tells the driver how to treat the device: parameters, lifeline, interview tweaks, wake-up queries,
  and features such as keypad credential slots.
- `<device>.app.json` describes what an application shows: views of generic widgets.

Load them through `deviceFolders` in `config.zwave.json`, or with `DeviceRepository.Load(...)`. The repository's
`CL.Zwave/devices` folder is a starting collection, with the format guide and JSON Schemas. `CL.Zwave/demoapp` draws
the views in a browser.

```csharp
var slots = driver.Nodes[12].GetFeature<CredentialSlotsFeature>("slots")!; // Mini Keypad RFID
await slots.LearnAsync(slot: 3);   // press Home and swipe the tag; then Home, 1, Enter to wake the keypad
var view = ViewBuilder.Build(driver.Nodes[12]);                             // what an application shows
```

## Credits

The protocol logic is ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT,
Copyright © 2018-2024 AlCalzone). Types ported from it name their source file in their XML docs.

Full documentation: [docs/libs/zwave.md](../docs/libs/zwave.md).
