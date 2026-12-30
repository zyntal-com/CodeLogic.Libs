# Zigbee in CL.DeviceProtocols

> Zigbee networks with a USB stick or a TCP bridge: devices join, are read, and are used like those of every other protocol.

The driver is ported from [zigbee-herdsman](https://github.com/Koenkk/zigbee-herdsman) 11.4.2, the devices from
[zigbee-herdsman-converters](https://github.com/Koenkk/zigbee-herdsman-converters) 26.146.0. Both are what Zigbee2MQTT uses.

> [!WARNING]
> This was tested against simulated sticks and devices only, not with real ones yet. Make a backup of a network that you care about before you
> use its stick here.

## Sticks

| Chip | Firmware | Examples |
|---|---|---|
| Silicon Labs EFR32 | EmberZNet 7.4 or later | Home Assistant Connect ZBT-1 and ZBT-2, SONOFF Dongle-E, SMLIGHT SLZB-07 |
| Texas Instruments CC2652, CC1352 | Z-Stack 3.x.0 | SONOFF Dongle-P, ZigStar, TubesZB |
| Texas Instruments CC2530, CC2531 | Z-Stack 3.0.x and 1.2 | older sticks. A network cannot be moved to one with 1.2 |

ConBee, ZiGate and sticks with ZBOSS do not work: they speak languages of their own.

```json
{ "networks": [ { "name": "Garden", "protocol": "zigbee", "port": "COM5", "zigbee": { "stick": "ZStack" } } ] }
```

| In `zigbee` | Default | |
|---|---|---|
| `stick` | `Automatic` | `Ember` or `ZStack` makes the start faster |
| `baudRate`, `hardwareFlowControl` | 0, false | 0 finds both out |
| `channel` | 0 | 11 to 26; 0 leaves it. A change moves the whole network |
| `transmitPower` | 0 | dBm; 0 leaves it |
| `useCache` | true | keeps what was read from the devices |
| `refreshOnConnect` | true | asks devices that are always on how they are |
| `healthMinutes` | 60 | asks silent devices whether they are there; 0 turns it off |
| `responseTimeoutMs` | 10000 | how long to wait for an answer |

## Networks

`home.Guides.Start("addNetwork")` finds the stick and reads it without changing it. If there is a network on it, a person chooses: keep it,
start with an empty one, or go on with a backup. Nothing is deleted without that choice.

Backups are in the open coordinator backup format, in `coordinator_backup.json` in the folder of the network. One is made at every start and
once a day, and `BackupAsync()` makes one now. **It has the network key**: whoever has the file can listen.

When a network moves to another stick, stop using the old one. Two with the same network disturb each other.

## Devices

```csharp
var garden = (ZigbeeNetwork)home.Network("Garden").ValueOrThrow();
var added = await garden.AddDeviceAsync(new AddDeviceRequest { Name = "Lamp" });   // then make the device join
await garden.AddInstallCodeAsync(textOfTheQrCode);                                  // before that, for those that have one
await garden.ChangeChannelAsync(20);
```

Devices with a battery sleep. What you send them waits until they wake up, as with Z-Wave.

A device that follows the standard works without a class. `UseCatalog()` of [CodeLogic.DeviceProtocols.Catalog](device-catalog.md) adds 5,941 products
with their settings, states and buttons. When something of a product is missing, `Info.Notes` says what.
Use `device.Settings.Groups` to list the populated settings sections in display order. Each setting in JSON includes the group key, label and sort order.

## A product of your own

A product is a `Device` with a `ZigbeePart` for what is not standard. Put it in `home.OwnDevices` before the start.

```csharp
public sealed class PondSensor : Device
{
    public static DeviceEntry Entry { get; } = new("my/pond", "Pond sensor", () => new PondSensor(), new ZigbeeConnection([ZigbeeMatch.Named("POND-1")]));

    public override DeviceInfo Info { get; } = new() { Id = "my/pond", Vendor = new Vendor("Me"), Name = "Pond sensor", Category = DeviceCategory.Sensors };

    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new PondZigbee()];
}

public sealed class PondZigbee : ZigbeePart
{
    public PondZigbee() => Add(new ZigbeeReading("level", "Water level", new ZigbeeAttribute(0xFC10, 0x0001, ZclType.UInt16)) { Unit = "cm", Divisor = 10 });
}
```

## A manufacturer with ways of its own

CL.DeviceProtocols knows no manufacturer. When all devices of one do something that the standard does not have, derive from `ZigbeeManufacturer` and add it
to `ZigbeeSupport.Manufacturers`. The driver asks it at these points:

| Hook | When |
|---|---|
| `Includes` | which devices it is about |
| `Clusters` | clusters of its own |
| `BeforeReadingAsync`, `Accept` | a device joins: wake it up in its way, or take it although it did not answer everything |
| `ConfigureAsync`, `RefreshAsync`, `RefreshesWhenAnnounced` | after it was read, and when its values are asked for |
| `ReadAttribute`, `Unpack` | values in a form of its own, or several in one |
| `AnswerRead`, `OnCommand` | the device asks or tells something |
| `ButtonsOf`, `ButtonOf` | how its buttons are counted and pressed |
| `SenderOf`, `CoordinatorCodeFor` | who sent a message, and as whose stick it wants to see ours |

`TuyaManufacturer`, `XiaomiManufacturer`, `IkeaManufacturer`, `HueManufacturer` and `LegrandManufacturer` in CL.DeviceProtocols.Catalog are examples.

## What is not included

- Green Power (switches without a battery) and touchlink
- Firmware updates of devices
- Keypads that arm and disarm an alarm, PIN codes of locks, weekly schedules of thermostats
- The gradient of Philips Hue lamps
