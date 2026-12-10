# CL.Zwave

A Z-Wave controller for CodeLogic 5 applications. It talks to a Z-Wave USB stick (500, 700 and 800 series) over the
Serial API, or to a serial-over-TCP bridge, and covers:

- **Security S2 and S0:** both directions, including inclusion with the S2 PIN and SmartStart.
- **Nodes:** a generic node interview, a value store, and events.
- **Network management:** inclusion, exclusion and failed nodes.

The protocol logic is a port of [zwave-js](https://github.com/zwave-js/zwave-js). Like zwave-js, it covers devices
generically from the Z-Wave specification. Unlike zwave-js, it has no device configuration database and no
per-device workarounds. No third-party Z-Wave code is used:

- the serial port is `System.IO.Ports`;
- AES and AES-CCM come from .NET;
- AES-CMAC, CTR_DRBG and X25519 are implemented in the library.

## Quick start

```csharp
using CL.Zwave.Library;

await Libraries.LoadAsync<ZwaveLibrary>();
await CodeLogic.ConfigureAsync();        // first run writes config.zwave.json: set "port" (e.g. "COM3")
await CodeLogic.StartAsync();

var zwave = Libraries.Get<ZwaveLibrary>();
events.Subscribe<ZwaveValueChangedEvent>(e => logger.Info($"node {e.NodeId}: {e.ValueId} = {e.Value}"));

// Switch node 5 on (Supervision is used when the node supports it).
await zwave.SetValueAsync(5, BinarySwitchCc.TargetValue(), true);
```

On first start the library creates `keys.json` in its data directory with random network keys for every security
class. Back that file up: devices included with these keys cannot be controlled without them.

## Including a device

```csharp
var driver = zwave.Driver!;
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

## Credits

The protocol logic is ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT,
Copyright © 2018-2024 AlCalzone). Types ported from it name their source file in their XML docs.

Full documentation: [docs/libs/zwave.md](../docs/libs/zwave.md).
