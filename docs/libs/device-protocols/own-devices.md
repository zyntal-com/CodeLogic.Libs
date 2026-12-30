# Your own device classes

A device that follows the standard works without a class. Write one when a product needs names for its settings, instructions, a button of
its own or a fix for something it does wrong.

## The shape of a class

```
Device                     the product
 ├── Info                  DeviceInfo      what it is
 ├── Settings              DeviceSettings  what can be set
 ├── Functions             DeviceFunctions what it can do beyond the contracts
 ├── Setup                 DeviceSetup     what is asked after adding it
 ├── Guides                DeviceGuides    what people are guided through
 └── Protocols             ProtocolPart    what only Z-Wave or only Zigbee needs
```

Override only the parts you know more about. Everything else works from what the device tells about itself.

## A Z-Wave product

```csharp
using CL.DeviceProtocols;
using CL.DeviceProtocols.Protocols.ZWave.Devices;

public sealed class MyRelay : Device
{
    public static DeviceEntry Entry { get; } = new("my/relay", "My relay", () => new MyRelay(),
        new ZWaveConnection([new(0x1234, 0x0001, 0x0002)]));        // manufacturer, product type, product ID

    public override DeviceInfo Info { get; } = new()
    {
        Id = "my/relay",
        Vendor = new Vendor("Me"),
        Name = "Relay",
        Category = DeviceCategory.Lighting,
        Instructions = new() { Add = "Press the button three times quickly." },
    };

    public override MyRelaySettings Settings { get; } = new();

    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new MyRelayZWave()];
}

public sealed class MyRelaySettings : DeviceSettings
{
    public MyRelaySettings()
    {
        AutoOff = Add(new DeviceSetting("AutoOff", new ZWaveParameter(Number: 11, Size: 2))
        {
            Label = "Turn off by itself",
            Group = SettingGroups.Timers,
            Purpose = SettingPurpose.AutoOff,
            Min = 0, Max = 32000, Default = 0, Unit = "seconds",
        });
    }

    public DeviceSetting AutoOff { get; }
}

public sealed class MyRelayZWave : ZWavePart
{
    public MyRelayZWave()
    {
        Lifeline(1, maxNodes: 1, "Lifeline");
    }
}
```

Add it before the start. Your own classes win over the catalogue.

```csharp
home.OwnDevices.Add(MyRelay.Entry);
```

And use it as what it is:

```csharp
if (device is MyRelay relay) await relay.Settings.AutoOff.SetAsync(300);
```

### Fixing what a device does wrong

`ZWavePart` has what the Z-Wave side of a product can change:

| Member | For |
|---|---|
| `Lifeline`, `Associations` | the association groups and their names |
| `Preset` | a value the device answers wrongly, so it is not asked |
| `Describe` | a wrong range or unit |
| `ReadAtWakeUp`, `Polls` | values it does not report by itself |
| `Quirks` | number encodings and `Basic Set` behaviour that differ from the specification |
| `SkipInterview`, `OnInterviewCompleteAsync` | parts of reading the device |
| `GetDefinition` | its own version of a command class |
| `OnCommandReceived`, `MapValues`, `OnSendingCommand`, `AnswerFor` | single frames |
| `Features` | parts with behaviour of their own, such as the code slots of a keypad |

The Danfoss LC-13 in the catalogue is a short, real example: it cannot say which temperatures it takes, and it shows an error when its
values are not read at every wake-up.

## A Zigbee product

```csharp
using CL.DeviceProtocols;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;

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

One `DeviceEntry` can have a Z-Wave and a Zigbee connection, for a product that is sold for both.

## A manufacturer with ways of its own (Zigbee)

The library knows no manufacturer. When all devices of one do something that the standard does not have, derive from `ZigbeeManufacturer`
and add it to `ZigbeeSupport.Manufacturers`. The driver asks it at these points:

| Hook | When |
|---|---|
| `Includes` | which devices it is about |
| `Clusters` | clusters of its own |
| `BeforeReadingAsync`, `Accept` | a device joins: wake it in its way, or take it although it did not answer everything |
| `ConfigureAsync`, `RefreshAsync`, `RefreshesWhenAnnounced` | after it was read, and when its values are asked for |
| `ReadAttribute`, `Unpack` | values in a form of its own, or several in one |
| `AnswerRead`, `OnCommand` | the device asks or tells something |
| `ButtonsOf`, `ButtonOf` | how its buttons are counted and pressed |
| `SenderOf`, `CoordinatorCodeFor` | who sent a message, and as whose stick it wants to see ours |

`TuyaManufacturer`, `XiaomiManufacturer`, `IkeaManufacturer`, `HueManufacturer` and `LegrandManufacturer` in the catalogue are examples.

## Adding to a catalogue product

The classes of the catalogue are `partial`. In a fork of the catalogue, add a file next to the generated one with `Customize()`; the next
update keeps it. See [the catalogue](../device-catalog.md#changing-a-device).

What is useful for devices of other manufacturers too belongs in the library, not in one class.
