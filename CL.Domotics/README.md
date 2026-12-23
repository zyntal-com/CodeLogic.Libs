# CL.Domotics

Z-Wave for CodeLogic 5 applications. It runs one or more Z-Wave controllers: USB sticks (500, 700 and 800 series)
over the Serial API, or serial-over-TCP bridges. Each controller is configured as an entry in the `controllers` array
of `config.zwave.json`. It covers:

- **Security S2 and S0:** both directions, including inclusion with the S2 PIN and SmartStart.
- **Nodes:** a generic node interview, a value store, and events.
- **Network management:** inclusion, exclusion and failed nodes.

The protocol logic is a port of [zwave-js](https://github.com/zwave-js/zwave-js). Like zwave-js, it covers devices
generically from the Z-Wave specification. What is special about a device is in a class of its own, in the package
[CodeLogic.Domotics.Devices](../CL.Domotics.Devices/) or in your application (see below). No third-party Z-Wave code is used:

- the serial port is `System.IO.Ports`;
- AES and AES-CCM come from .NET;
- AES-CMAC, CTR_DRBG and X25519 are implemented in the library.

## Quick start

```csharp
using CL.Domotics.Protocols.ZWave.Library;

await Libraries.LoadAsync<ZWaveLibrary>();
await CodeLogic.ConfigureAsync();        // first run writes config.zwave.json: set the controller's "port" (e.g. "COM3")
Libraries.Get<ZWaveLibrary>()!.UseDevices();   // know 2,375 products: package CodeLogic.Domotics.Devices
await CodeLogic.StartAsync();

var zwave = Libraries.Get<ZWaveLibrary>();
foreach (var device in zwave.GetDevices()) logger.Info($"{device.Id}: {device.Path}");
events.Subscribe<ZWaveStateChangedEvent>(e => logger.Info($"{e.Device.Name}: {e.State.Label} is {e.State.Value} {e.State.Unit}"));
await zwave.RunAsync("Kitchen/Lamp", "turnOn");

// Or closer to Z-Wave: switch node 5 on, on the default controller (Supervision is used when the node supports it).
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

## Devices

Every node is a `Device`, with the same three things: what it is, what can be set and what it can do.

```csharp
var device = zwave.Controller().ValueOrThrow().GetDevice(12).ValueOrThrow();
logger.Info(device.Info.FullName);
await device.Settings["reportInterval"].SetAsync(30);
foreach (var f in device.Functions) logger.Info(f.Label);
```

CL.Domotics has everything that is generic, and nothing that belongs to one manufacturer. A device that no class knows is a
`GenericDevice`. Classes for real devices are in the package [CodeLogic.Domotics.Devices](../CL.Domotics.Devices/), or in your own
application: derive from `Device`.

## Credits

The protocol logic is ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT,
Copyright © 2018-2024 AlCalzone). Types ported from it name their source file in their XML docs.

Full documentation: [docs/libs/zwave.md](../docs/libs/zwave.md).
