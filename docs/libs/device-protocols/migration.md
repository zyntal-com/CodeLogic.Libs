# Coming from CodeLogic.ZWave

`CodeLogic.DeviceProtocols` replaces `CodeLogic.ZWave`, and `CodeLogic.DeviceProtocols.Catalog` replaces `CodeLogic.ZWave.Devices`.

| Was | Is |
|---|---|
| namespace `CL.ZWave` | `CL.DeviceProtocols`, and `CL.DeviceProtocols.Protocols.ZWave.*` for Z-Wave |
| a controller | a network with `"protocol": "zwave"` |
| `config.zwave.json` | `config.deviceprotocols.json` |
| `Libraries/CL.ZWave/data/` | `Libraries/CL.DeviceProtocols/data/` |

Nothing is moved for you.

> [!CAUTION]
> **Copy the network keys before the first start.** Without them the library makes new keys, and devices that were added with S2 or S0 stop
> answering.

1. Stop your application.
2. In `config.deviceprotocols.json`, give each Z-Wave network the name your controller had.
3. Copy the files in `Libraries/CL.ZWave/data/<name>/` (not `devices.json`) to `Libraries/CL.DeviceProtocols/data/<name>/`.
4. Copy `objects.json` from `Libraries/CL.ZWave/data/` to `Libraries/CL.DeviceProtocols/data/`, if you have one.
5. Start, and check that your secured devices answer.
