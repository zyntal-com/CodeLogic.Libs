// A small home automation application: it lists devices, follows what happens, has two rules, a scene and a few commands, and shows guides
// step by step in the console. None of it knows which protocol a device speaks.
//
//   dotnet run --project samples/DeviceProtocols.HomeAutomation
//
// The first start writes CodeLogic/Libraries/CL.DeviceProtocols/config.deviceprotocols.json: set "port" there (COM3, /dev/ttyUSB0). For a network that
// exists already, put its keys in data/<network>/keys.json before the next start.

using System.Collections.Concurrent;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Catalog;
using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Home;
using CodeLogic;
using static CodeLogic.CodeLogic;

var init = await InitializeAsync(o => o.AppVersion = "1.0.0");
if (!init.Success) return 1;
await Libraries.LoadAsync<DeviceProtocolsLibrary>();
await ConfigureAsync();

var home = Libraries.Get<DeviceProtocolsLibrary>()!;
home.UseCatalog();
// ── What happens in the house ────────────────────────────────────────────
var events = GetEventBus();
events.Subscribe<StateChangedEvent>(e => Console.WriteLine($"{e.Device.Path}: {e.State.Label} is {e.State.Text ?? e.State.Value} {e.State.Unit}"));
events.Subscribe<ButtonEvent>(e => Console.WriteLine($"{e.Device.Path}: {e.Button.Label} {e.Action} {(e.Presses > 1 ? $"{e.Presses} times" : "")}"));
events.Subscribe<FunctionFinishedEvent>(e => Console.WriteLine($"{e.Device.Path} woke up: {e.Message}"));

// ── Rules ────────────────────────────────────────────────────────────────
// 1. Motion turns on what is in the same object, usually a room; five minutes after the last motion it goes off.
var timers = new ConcurrentDictionary<int, CancellationTokenSource>();
events.SubscribeAsync<StateChangedEvent>(async e =>
{
    if (e.State.Name != StateNames.Motion || e.Device.Object is not { } room) return;
    if (timers.TryRemove(room.Id, out var running)) await running.CancelAsync();
    if (e.State.Flag == true) await Everything(room, "turnOn");
    else _ = OffLater(room, timers[room.Id] = new CancellationTokenSource());
});

// 2. Pressing any button twice is "good night".
events.SubscribeAsync<ButtonEvent>(async e => { if (e is { Action: ButtonAction.Pressed, Presses: 2 }) await GoodNight(); });

await StartAsync();

// ── Commands ─────────────────────────────────────────────────────────────
Console.WriteLine("""
    list                           every device, with what it is and can do
    run <device> <function> [value]   run Lamp turnOn · run Kitchen/Radiator setTemperature 21
    home                           the objects of the home, and what their devices say together
    object <path>                  object House/First floor/Kitchen (adds what is missing)
    all <function> <object>        all turnOff First floor (with every room in it)
    name <device> <name>           name 5 Ceiling lamp
    move <device> <object>         move 5 Kitchen
    guide <device> [guide]         guide Keypad learn (without a guide: which ones there are)
    add · remove · night · quit
    """);
while (await Console.In.ReadLineAsync() is { } line)
{
    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (p is ["quit"]) break;
    if (home.Networks.Values.FirstOrDefault() is not { } network) { Console.WriteLine("Set the port in config.deviceprotocols.json."); continue; }
    switch (p)
    {
        case ["list"]:
            foreach (var d in home.Devices)
            {
                Console.WriteLine($"{d.Key}: {d.Path}{(d.IsOnline ? "" : " (does not answer)")}");
                foreach (var s in d.States) Console.WriteLine($"     {s.Name} = {s.Text ?? s.Value ?? "?"} {s.Unit}{(s.Endpoint > 0 ? $" ({d.NameOfEndpoint(s.Endpoint)})" : "")}");
                foreach (var f in d.Functions) Console.WriteLine($"     {f.Name}({string.Join(", ", f.Arguments.Select(a => a.Name))})");
            }
            break;
        case ["run", var device, var function, .. var values]:
            var arguments = new DeviceArguments();
            if (values.Length > 0 && home.Find(device) is var found && found.IsSuccess && found.Value!.Functions.Find(function)?.Arguments is [var first, ..]) arguments[first.Name] = values[0];
            var ran = await home.RunAsync(device, function, arguments);
            Console.WriteLine(ran.IsFailure ? ran.Error!.Message : ran.Value!.Message);
            break;
        case ["home"]:
            Console.WriteLine($"Everything: {string.Join(", ", home.Summary())}");
            foreach (var o in home.Objects) Console.WriteLine($"  {home.Objects.PathOf(o)}: {string.Join(", ", home.Summary(o))}");
            break;
        case ["object", .. { Length: > 0 } words]:
            HomeObject? parent = null;
            foreach (var part in string.Join(' ', words).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (home.Objects.ChildrenOf(parent).FirstOrDefault(o => o.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } next)
                {
                    var made = await home.Objects.AddAsync(part, parent);
                    if (made.IsFailure) { Console.WriteLine(made.Error!.Message); break; }
                    next = made.Value!;
                }
                parent = next;
            }
            break;
        case ["all", var function, .. { Length: > 0 } words]:
            var place = home.Objects.Find(string.Join(' ', words));
            if (place.IsFailure) Console.WriteLine(place.Error!.Message);
            else await Everything(place.Value, function);
            break;
        case ["name", var device, .. { Length: > 0 } words]:
            var toName = home.Find(device);
            var named = toName.IsFailure ? toName.Error! : await toName.Value!.RenameAsync(string.Join(' ', words));
            Console.WriteLine(named.IsFailure ? named.Error!.Message : "Saved.");
            break;
        case ["move", var device, .. { Length: > 0 } words]:
            var target = home.Objects.Find(string.Join(' ', words));
            var toMove = home.Find(device);
            var moved = target.IsFailure ? target.Error! : toMove.IsFailure ? toMove.Error! : await toMove.Value!.MoveAsync(target.Value);
            Console.WriteLine(moved.IsFailure ? moved.Error!.Message : "Saved.");
            break;
        case ["guide", var device]:
            var guided = home.Find(device);
            Console.WriteLine(guided.IsFailure ? guided.Error!.Message : string.Join("\n", guided.Value!.Guides.Select(g => $"{g.Name}: {g.Label}")));
            break;
        case ["guide", var device, var guide]:
            var about = home.Find(device);
            await ShowAsync(about.IsFailure ? about.Error! : about.Value!.Guides.Start(guide));
            break;
        case ["add"]:
            await ShowAsync(network.Guides.Start("add"));
            break;
        case ["remove"]:
            await ShowAsync(network.Guides.Start("remove"));
            break;
        case ["night"]:
            await GoodNight();
            break;
        default:
            Console.WriteLine("?");
            break;
    }
}

await StopAsync();
return 0;

// A scene is a list of functions.
async Task GoodNight()
{
    await Everything(null, "turnOff");
    await Everything(null, "close");
    await Everything(null, "lock");
}

async Task Everything(HomeObject? place, string function)
{
    foreach (var r in await home.RunForAllAsync(place is null ? null : home.DevicesIn(place), function))
        if (r.Result.IsFailure) Console.WriteLine($"{r.Device.Path}: {r.Result.Error!.Message}");
}

async Task OffLater(HomeObject room, CancellationTokenSource stop)
{
    try { await Task.Delay(TimeSpan.FromMinutes(5), stop.Token); }
    catch (OperationCanceledException) { return; }
    await Everything(room, "turnOff");
}

// Shows any guide: this is all that a user interface needs. A web page does the same with step.ToJson().
async Task ShowAsync(CodeLogic.Core.Results.Result<GuideRun> started)
{
    if (started.IsFailure) { Console.WriteLine(started.Error!.Message); return; }
    var run = started.Value!;
    var seen = -1;
    while (true)
    {
        var step = await run.WaitForChangeAsync(seen);
        seen = step.Revision;
        Console.WriteLine($"\n── {step.Text}");
        foreach (var d in step.Details) Console.WriteLine($"   {d}");
        if (step.Problem is { } problem) Console.WriteLine($"   ! {problem}");
        if (step.Outcome is not null) return;
        if (step.Kind is GuideStepKind.Wait or GuideStepKind.Work)
        {
            // It goes on by itself; a line with "c" stops it, and "s" skips it.
            Console.WriteLine($"   ({string.Join(", ", step.Actions.Select(a => a == GuideAction.Skip ? "s = skip" : "c = stop"))})");
            using var typed = new CancellationTokenSource();
            var next = run.WaitForChangeAsync(seen, typed.Token);
            while (!next.IsCompleted && !Console.IsInputRedirected)
            {
                if (Console.KeyAvailable && Console.ReadKey(true).KeyChar is var key) run.Reply(key == 's' ? GuideAction.Skip : GuideAction.Cancel, step: step.Number);
                await Task.WhenAny(next, Task.Delay(100));
            }
            await next;
            continue;
        }
        var values = new DeviceArguments();
        foreach (var f in step.Fields)
        {
            foreach (var o in f.Options) Console.WriteLine($"   {o.Key} = {o.Value}");
            Console.Write($"   {f.Label}{(f.Default is { } d ? $" [{d}]" : "")}: ");
            if (await Console.In.ReadLineAsync() is { Length: > 0 } text) values[f.Name] = text;
            else if (f.Default is not null) values[f.Name] = f.Default;
        }
        var buttons = step.Actions.Select((a, i) => $"{i + 1} = {a}");
        Console.Write($"   {string.Join(", ", buttons)} [1]: ");
        var choice = int.TryParse(await Console.In.ReadLineAsync(), out var n) && n >= 1 && n <= step.Actions.Count ? n - 1 : 0;
        var sent = run.Reply(step.Actions[choice], values, step.Number);
        if (sent.IsFailure) { Console.WriteLine($"   ! {sent.Error!.Message}"); seen = step.Revision - 1; }
    }
}
