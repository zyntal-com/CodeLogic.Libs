# Adding devices and guides

## In code

```csharp
var network = home.Network("House").ValueOrThrow();

var added = await network.AddDeviceAsync(new AddDeviceRequest
{
    Name = "Front door",
    Timeout = TimeSpan.FromMinutes(2),
    AskCodeAsync = (hint, cancel) => Task.FromResult<string?>(AskTheUser(hint)),
    Progress = stage => Console.WriteLine(stage),
});                                                   // now press the button of the device
if (added.IsFailure) Console.WriteLine(added.Error!.Message);
else Console.WriteLine($"{added.Value!.Device.Name}: {added.Value.Security}");

static string? AskTheUser(string hint) { Console.WriteLine(hint); return Console.ReadLine(); }
```

| In `AddedDevice` | |
|---|---|
| `Security` | `None`, `Basic` (old method), `Encrypted`, or `Authenticated` (checked by its code) |
| `SecurityFailed` | it should be protected better but that failed: remove it and add it again |
| `IsReady` | false when it went to sleep before it was read; reading goes on by itself |

> [!IMPORTANT]
> Give `AskCodeAsync` when you add locks, keypads or garage doors. Without someone to ask for the code, a Z-Wave device only gets the
> security that needs none.

```csharp
await network.RemoveDeviceAsync();                          // then press the button of the device
await network.RemoveDeadDeviceAsync(broken);                // one that no longer answers
await network.ReplaceDeviceAsync(broken);                   // a new one gets its name and room
```

## Guides

A guide leads a person through something, step by step. The library has the logic and the words; your application only draws the steps.
Every application then works the same way, and a new device class can bring its own guide without changes to your user interface.

| Start it with | Guides |
|---|---|
| `home.Guides` | `addNetwork` (find the stick, take over or make a network) |
| `network.Guides` | `add`, `replace`, `remove`, and `expect` (Z-Wave SmartStart) |
| `device.Guides` | `setup`, one for every function, `read`, `check` (find out what is wrong), and `learn` for tags and codes |

```csharp
var run = network.Guides.Start("add").ValueOrThrow();
var seen = -1;
while (true)
{
    var step = await run.WaitForChangeAsync(seen);
    seen = step.Revision;
    Console.WriteLine(step.Text);
    if (step.Outcome is not null) break;                    // Kind is End
    if (step.Kind is GuideStepKind.Wait or GuideStepKind.Work) continue;   // goes on by itself

    var values = new DeviceArguments();
    foreach (var field in step.Fields)
    {
        Console.Write($"{field.Label}: ");
        if (Console.ReadLine() is { Length: > 0 } text) values[field.Name] = text;
    }
    run.Reply(step.Actions[0], values, step.Number);
}
```

[The home automation sample](https://github.com/zyntal-com/CodeLogic.Libs/tree/main/samples/DeviceProtocols.HomeAutomation) has a complete
console renderer.

### A step

| Member | |
|---|---|
| `Kind` | show something, ask for values, wait for a person, work, or end |
| `Text`, `Details`, `Problem` | what to tell; `GuideText` has a key and parameters, so it can be translated |
| `Fields` | what to fill in, described like function arguments |
| `Actions` | the buttons: `Next`, `Answer`, `Skip`, `Retry`, `Cancel` |
| `Progress`, `Until` | how far it is, and when it stops waiting |
| `Number`, `Revision` | answer with the number; wait with the revision |
| `Outcome`, `Error`, `Data` | how it ended, why, and what it made |

For a web page, `step.ToJson(translate)` gives the step as JSON, and `home.GuideRuns.Get(id)` finds the run again. A step waits 15 minutes
for a person by default. `run.Cancel()` stops a guide, and it cleans up what it started.
