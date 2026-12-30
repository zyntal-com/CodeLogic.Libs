# Configuration and data

## The configuration file

The configuration is `config.deviceprotocols.json`, with one entry for each network. The first run writes it. Keys are never in it.

```json
{
  "enabled": true,
  "checkForNewDevices": false,
  "networks": [
    { "name": "House",  "protocol": "zwave",  "port": "COM3", "zwave": { "healthMinutes": 60 } },
    { "name": "Garage", "protocol": "zigbee", "tcpHost": "192.168.1.20", "tcpPort": 6638 }
  ]
}
```

| Setting | Default | |
|---|---|---|
| `enabled` | true | turns all networks on or off |
| `checkForNewDevices` | false | asks nuget.org at every start whether there is a newer device package, and only tells it (`NewDevicesEvent`) |

Every network has:

| Setting | Default | |
|---|---|---|
| `name` | | 1-40 letters, digits, `-` or `_`; also the name of its folder |
| `protocol` | `zwave` | `zwave` or `zigbee` |
| `enabled` | true | |
| `port` | empty | `COM3`, `/dev/ttyUSB0`, `/dev/serial/by-id/...` |
| `tcpHost`, `tcpPort` | empty, 6638 | a serial-over-TCP bridge (ser2net, ESPHome), used when `port` is empty |
| `reconnectSeconds` | 10 | how often a missing or unplugged stick is looked for |
| `devicesFile` | false | keeps [`devices.json`](devices.md#devices-as-json) up to date |
| `zwave`, `zigbee` | | what only that protocol has: see [Z-Wave](zwave.md#options) and [Zigbee](../zigbee.md#sticks) |

A network without a port and host is allowed: it stays off until one is set.

## Changing it while running

```csharp
var added = await home.AddNetworkAsync(new NetworkConfig { Name = "Shed", Protocol = ProtocolNames.ZWave, Port = "COM4" });

foreach (var option in home.Options("Shed").ValueOrThrow()) Console.WriteLine($"{option.Group}: {option.Field.Label} = {option.Value}");
await home.SetOptionsAsync("Shed", new() { ["healthMinutes"] = 30 });   // saves it, and starts the network again

await home.RemoveNetworkAsync("Shed");                                  // its folder with keys and names stays
```

`Options` describes every value with its label, kind and allowed values, which is enough to draw a settings form.

To help someone choose a port:

```csharp
foreach (var free in home.FindPorts()) Console.WriteLine($"{free}");   // ports that no network uses, known sticks first
```

`ReadControllerAsync` asks a stick what it is, without changing anything.

## Data folder

Each network has a folder of its own in the data directory of the library, `Libraries/CL.DeviceProtocols/data/<network>/`.

| File | What it is |
|---|---|
| `keys.json` | Z-Wave network keys. **Back it up.** |
| `smartstart.json` | Z-Wave devices that are expected to join |
| `coordinator_backup.json` | Zigbee backup, with the network key. **Back it up.** |
| `devices.json` | what every device is, when `devicesFile` is on |

The folder also has the names of the devices and a cache of what was read from them. The rooms of the home are in `objects.json` in the
data directory itself, as they are shared by all networks.

> [!CAUTION]
> Whoever has a key file or a backup can listen to the network and control it. Treat them as passwords.

## Health

`home.HealthCheckAsync()` reports the worst state of all networks. A Z-Wave or Zigbee network is healthy when connected, degraded when
devices do not answer, and unhealthy when the stick is missing. A missing stick does not stop your application: it is looked for in the
background, and `NetworkConnectedEvent` and `NetworkLostEvent` tell how it goes.

## Errors

Calls that can fail return `Result` or `Result<T>`. They do not throw for a device that does not answer or a value that does not fit.

```csharp
var result = await home.RunAsync("Kitchen/Lamp", "turnOn");
if (result.IsFailure) Console.WriteLine($"{result.Error!.Code}: {result.Error.Message}");
```

The codes are the same for every protocol, in `DeviceProtocolsErrors`: for example `deviceprotocols.device_not_found`,
`deviceprotocols.ambiguous`, `deviceprotocols.timeout`, `deviceprotocols.unreachable`, `deviceprotocols.not_connected`,
`deviceprotocols.invalid` and `deviceprotocols.not_supported`. What went wrong on the radio is in `Error.Details` and `Error.InnerError`.

## Logs

The library logs through CodeLogic. `network.LogWritten` gives the same lines for a live view. For Z-Wave, the option `serialLog` writes
every frame to a file of its own.

> [!CAUTION]
> The serial log has user codes and tags in clear text.
