# Home, events and rules

## Rooms and other objects

The home is a tree of objects: buildings, floors, rooms. One tree serves the devices of all networks.

```csharp
var house = (await home.Objects.AddAsync("House")).ValueOrThrow();
var kitchen = (await home.Objects.AddAsync("Kitchen", house)).ValueOrThrow();

var lamp = home.Find("Lamp").ValueOrThrow();
await lamp.MoveAsync(kitchen);
Console.WriteLine(lamp.Path);                                       // House/Kitchen/Lamp

var here = home.DevicesIn(house);                                   // with everything in its rooms
foreach (var line in home.Summary(kitchen)) Console.WriteLine(line); // "On: 2 of 3", "Temperature: 21.5 °C"
```

An object has an `Order`, `Icon`, `Color` and `Image` for your user interface, and switches such as `OnDashboard` and `InSummary`. Change
them with `home.Objects.SaveAsync(item with { ... })`. When an object is removed, what was in it moves to its parent.

## Events

Everything is published on the CodeLogic event bus.

| Event | When |
|---|---|
| `StateChangedEvent` | a lamp went on, a door opened, it got warmer |
| `ButtonEvent` | a button was pressed, held or let go |
| `DeviceAddedEvent`, `DeviceReadyEvent`, `DeviceRemovedEvent` | a device joined, was read, left |
| `DeviceReadingEvent` | reading a device got further |
| `DeviceOnlineEvent` | it answers again, or not any more |
| `DeviceRenamedEvent`, `ObjectsChangedEvent` | names or rooms changed |
| `LinksChangedEvent` | who a device controls directly changed |
| `FunctionFinishedEvent` | a queued function of a sleeping device was done |
| `DeviceNoticeEvent` | something else, e.g. a tag was used |
| `NetworkConnectedEvent`, `NetworkLostEvent`, `NetworkAddedEvent`, `NetworkRemovedEvent` | the networks |
| `GuideStepEvent` | a guide has a new step |

```csharp
var events = GetEventBus();
events.Subscribe<StateChangedEvent>(e => Console.WriteLine($"{e.Device.Path}: {e.State.Label} {e.Previous} → {e.State.Value}"));
events.Subscribe<DeviceOnlineEvent>(e => Console.WriteLine($"{e.Device.Path} {(e.IsOnline ? "is back" : "does not answer")}"));
```

A single device also has the events `StateChanged` and `ButtonUsed`.

## Buttons

```csharp
events.SubscribeAsync<ButtonEvent>(async e =>
{
    if (e is { Action: ButtonAction.Pressed, Presses: 2 }) await home.RunForAllAsync(null, "turnOff");
});
```

`Action` is `Pressed`, `Held`, `Released`, `TurnedOn` or `TurnedOff`. On a keypad, `Slot` says which tag or code was used.

## Rules and scenes

There is no rule engine in the library: a rule is an event handler, and a scene is a list of functions.

```csharp
// Motion turns on what is in the same room.
events.SubscribeAsync<StateChangedEvent>(async e =>
{
    if (e.State is not { Name: StateNames.Motion, Flag: true } || e.Device.Object is not { } room) return;
    await home.RunForAllAsync(home.DevicesIn(room), "turnOn");
});

// Good night.
await home.RunForAllAsync(null, "turnOff");
await home.RunForAllAsync(null, "close");
await home.RunForAllAsync(null, "lock");
```

`RunForAllAsync` runs on every device that has the function, and gives one result for each. It never waits for sleeping devices.

[The demo app](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/CL.DeviceProtocols/demoapp) has a complete rule engine with
conditions and steps, built only on these types.

For rules that must work while your application is stopped, let one device control another: see
[direct control](zwave-devices.md#direct-control-association-groups).
