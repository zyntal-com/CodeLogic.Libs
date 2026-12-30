# Z-Wave devices and direct control

## Adding with S2

Adding works as in [every network](guides.md): call `AddDeviceAsync` or start the guide `add`, then press the button of the device. When the
device asks to be checked, `AskCodeAsync` gets a hint, and the person types the first five digits of the code (DSK) printed on the device,
its box or its manual.

Without `AskCodeAsync` the device only gets S2 Unauthenticated or S0.

## SmartStart

Devices with a QR code can be named in advance. They then join by themselves, secured, as soon as they get power.

```csharp
var network = home.Network("House").ValueOrThrow();
if (network.CanExpectDevices)
{
    var expected = await network.ExpectDeviceAsync(qrText);      // the text of the QR code, or the 40 digit DSK
    foreach (var e in network.ExpectedDevices) Console.WriteLine($"{e.Id} → {e.Address ?? "not joined yet"}");
}
await network.ForgetExpectedDeviceAsync(id);                     // one that joined already stays in the network
```

The guide `expect` asks a person for the code. The list is saved in `smartstart.json`. Joining can take some minutes after power on.

## Battery devices

A sleeping node gets what you send when it wakes up. See [sleeping devices](devices.md#sleeping-devices).

```csharp
if (sensor.Settings.Find("WakeUpInterval") is { } wake) await wake.SetAsync(3600);   // seconds
```

A longer interval saves battery; changes then take longer to arrive. Many devices also wake up when you press their button.

## Direct control (association groups)

A Z-Wave device can send commands to other devices by itself: a wall switch dims a lamp by radio, **also while your application or computer
is off**. The device keeps lists for this, its *association groups*.

| Group | What it is |
|---|---|
| 1, the *lifeline* | where the device reports. The controller (your stick) is in it, and stays in it |
| 2 and up | who it controls, one group for each kind of event, e.g. "On/Off" or "Dimming" |

The number of groups and their meaning differ per product. The names come from the catalogue, else from the device.

```csharp
var wall = network.Find("Kitchen switch").ValueOrThrow();
var lamp = network.Find("Ceiling light").ValueOrThrow();

if (wall.As<ILinks>() is { } links)
{
    foreach (var group in links.Groups)
        Console.WriteLine($"{group.Id} {group.Label}: {string.Join(", ", group.Targets.Select(t => t.Name))}");

    var control = links.Groups.First(g => !g.IsLifeline);
    var allowed = links.CanLink(control.Id, lamp);                // says why when it cannot
    if (allowed.IsSuccess) await links.LinkAsync(control.Id, lamp);
}
```

To take it out again:

```csharp
if (wall.As<ILinks>() is { } l)
    foreach (var group in l.Groups.Where(g => !g.IsLifeline))
        foreach (var target in group.Targets) await l.UnlinkAsync(group.Id, target);
```

What `LinkAsync` does: it checks the pair, writes the group, reads it back, and gives the device a route to the other one. A sleeping
device is waited for. `LinksChangedEvent` tells that the groups changed.

A link is refused when:

- the two are in different networks,
- they were added with security levels that do not fit, e.g. one with S2 and one without,
- the other understands none of the commands of the group,
- the group is full,
- the group cannot send to a single output of a device,
- it is a Long Range device: those only talk to the controller,
- a device would control itself,
- it would take the controller out of group 1.

A device with endpoints has `ILinks` for each: `As<ILinks>(endpoint)`, and `LinkAsync(group, target, targetEndpoint)` sends to one output of
the target.

## Identify

```csharp
if (device.As<IIdentify>() is { } identify) await identify.IdentifyAsync();   // blinks or beeps
```

Only devices with the Indicator command class can.

## Several at once

One radio message can reach many nodes, so lamps change together:

```csharp
var zwave = (ZWaveNetwork)network;
var sent = await zwave.SetGroupValueAsync(null, BinarySwitchCc.TargetValue(), false);   // null: all nodes that have it
```

## Locks, keypads and codes

Keypads and locks have [`ICodeSlots`](devices.md#capabilities-what-it-can-do-in-code) when their class says how, and `GetAccessControl` gives
one API for users, codes and other credentials, for both the User Code and the User Credential command class.

```csharp
var access = zwave.GetAccessControl(nodeId: 7);
```

Changes are told with `ZWaveAccessControlEvent`. Codes are secrets: do not log them.
