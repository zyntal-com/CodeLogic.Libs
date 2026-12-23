// A small home automation application: it lists devices, follows what happens, has two rules, a scene and a few commands.
//
//   dotnet run --project samples/Domotics.HomeAutomation
//
// The first start writes CodeLogic/Libraries/CL.Domotics/config.zwave.json: set "port" there (COM3, /dev/ttyUSB0). For a network that
// exists already, put its keys in data/<controller>/keys.json before the next start.

using System.Collections.Concurrent;
using CL.Domotics.Protocols.ZWave.Controller;
using CL.Domotics.Devices;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Home;
using CL.Domotics.Protocols.ZWave.Library;
using CodeLogic;
using static CodeLogic.CodeLogic;

var init = await InitializeAsync(o => o.AppVersion = "1.0.0");
if (!init.Success) return 1;
await Libraries.LoadAsync<ZWaveLibrary>();
await ConfigureAsync();

var zwave = Libraries.Get<ZWaveLibrary>()!;
zwave.UseDevices();
zwave.InclusionUserCallbacks = new InclusionUserCallbacks
{
    // Give a new device the security it asks for. The PIN is on its label.
    GrantSecurityClassesAsync = (asked, _) => Task.FromResult<InclusionGrant?>(asked),
    ValidateDskAndEnterPinAsync = async (dsk, ct) =>
    {
        Console.WriteLine($"Type the first 5 digits on the label (it goes on with {dsk}):");
        return await Console.In.ReadLineAsync(ct);
    },
};

// ── What happens in the house ────────────────────────────────────────────
var events = GetEventBus();
events.Subscribe<ZWaveStateChangedEvent>(e => Console.WriteLine($"{e.Device.Path}: {e.State.Label} is {e.State.Text ?? e.State.Value} {e.State.Unit}"));
events.Subscribe<ZWaveButtonEvent>(e => Console.WriteLine($"{e.Device.Path}: {e.Button.Label} {e.Action} {(e.Presses > 1 ? $"{e.Presses} times" : "")}"));
events.Subscribe<ZWaveAddDeviceEvent>(e => Console.WriteLine($"[{e.Stage}] {e.Message}"));
events.Subscribe<ZWaveQueuedFunctionEvent>(e => Console.WriteLine($"{e.Device.Path} woke up: {e.Message}"));

// ── Rules ────────────────────────────────────────────────────────────────
// 1. Motion turns on what is in the same object, usually a room; five minutes after the last motion it goes off.
var timers = new ConcurrentDictionary<int, CancellationTokenSource>();
events.SubscribeAsync<ZWaveStateChangedEvent>(async e =>
{
    if (e.State.Name != StateNames.Motion || e.Device.Object is not { } room) return;
    if (timers.TryRemove(room.Id, out var running)) await running.CancelAsync();
    if (e.State.Flag == true) await Everything(room, "turnOn");
    else _ = OffLater(room, timers[room.Id] = new CancellationTokenSource());
});

// 2. Pressing any button twice is "good night".
events.SubscribeAsync<ZWaveButtonEvent>(async e => { if (e is { Action: ButtonAction.Pressed, Presses: 2 }) await GoodNight(); });

await StartAsync();

// ── Commands ─────────────────────────────────────────────────────────────
Console.WriteLine("""
    list                           every device, with what it is and can do
    run <device> <function> [value]   run Lamp turnOn · run Kitchen/Radiator setTemperature 21
    home                           the objects of the home, and what their devices say together
    object <path>                  object House/First floor/Kitchen (adds what is missing)
    all <function> <object>        all turnOff First floor (with every room in it)
    name <number> <name>           name 5 Ceiling lamp
    move <number> <object>         move 5 Kitchen
    add · remove · night · quit
    """);
while (await Console.In.ReadLineAsync() is { } line)
{
    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (p is ["quit"]) break;
    if (zwave.Controller() is var c && c.IsFailure) { Console.WriteLine($"{c.Error!.Message} Set the port in config.zwave.json."); continue; }
    var controller = c.Value!;
    switch (p)
    {
        case ["list"]:
            foreach (var d in zwave.GetDevices())
            {
                Console.WriteLine($"{d.Id}: {d.Path}{(d.IsOnline ? "" : " (does not answer)")}");
                foreach (var s in d.States) Console.WriteLine($"     {s.Name} = {s.Text ?? s.Value ?? "?"} {s.Unit}{(s.Endpoint > 0 ? $" ({d.NameOfEndpoint(s.Endpoint)})" : "")}");
                foreach (var f in d.Functions) Console.WriteLine($"     {f.Name}({string.Join(", ", f.Arguments.Select(a => a.Name))})");
            }
            break;
        case ["run", var device, var function, .. var values]:
            var arguments = new DeviceArguments();
            if (values.Length > 0 && zwave.FindDevice(device) is var found && found.IsSuccess && found.Value!.Functions.Find(function)?.Arguments is [var first, ..]) arguments[first.Name] = values[0];
            var ran = await zwave.RunAsync(device, function, arguments);
            Console.WriteLine(ran.IsFailure ? ran.Error!.Message : ran.Value!.Message);
            break;
        case ["home"]:
            Console.WriteLine($"Everything: {string.Join(", ", zwave.GetSummary())}");
            foreach (var o in zwave.Objects) Console.WriteLine($"  {zwave.Objects.PathOf(o)}: {string.Join(", ", zwave.GetSummary(o))}");
            break;
        case ["object", .. { Length: > 0 } words]:
            HomeObject? parent = null;
            foreach (var part in string.Join(' ', words).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (zwave.Objects.ChildrenOf(parent).FirstOrDefault(o => o.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } next)
                {
                    var made = await zwave.Objects.AddAsync(part, parent);
                    if (made.IsFailure) { Console.WriteLine(made.Error!.Message); break; }
                    next = made.Value!;
                }
                parent = next;
            }
            break;
        case ["all", var function, .. { Length: > 0 } words]:
            var place = zwave.Objects.Find(string.Join(' ', words));
            if (place.IsFailure) Console.WriteLine(place.Error!.Message);
            else await Everything(place.Value, function);
            break;
        case ["name", var number, .. { Length: > 0 } words] when ushort.TryParse(number, out var id):
            var named = await controller.RenameDeviceAsync(id, string.Join(' ', words));
            Console.WriteLine(named.IsFailure ? named.Error!.Message : "Saved.");
            break;
        case ["move", var number, .. { Length: > 0 } words] when ushort.TryParse(number, out var id):
            var target = zwave.Objects.Find(string.Join(' ', words));
            var moved = target.IsFailure ? target.Error! : await controller.MoveDeviceAsync(id, target.Value);
            Console.WriteLine(moved.IsFailure ? moved.Error!.Message : "Saved.");
            break;
        case ["add"]:
            var added = await controller.AddDeviceAsync();
            Console.WriteLine(added.IsFailure ? added.Error!.Message : $"{added.Value!.Device.Id}: {added.Value.Device.Name}");
            break;
        case ["remove"]:
            Console.WriteLine("Press the button on the device.");
            var removed = await controller.RemoveDeviceAsync();
            Console.WriteLine(removed.IsFailure ? removed.Error!.Message : $"Device {removed.Value} is gone.");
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
    foreach (var r in await zwave.RunForAllAsync(place is null ? null : zwave.GetDevicesIn(place), function))
        if (r.Result.IsFailure) Console.WriteLine($"{r.Device.Path}: {r.Result.Error!.Message}");
}

async Task OffLater(HomeObject room, CancellationTokenSource stop)
{
    try { await Task.Delay(TimeSpan.FromMinutes(5), stop.Token); }
    catch (OperationCanceledException) { return; }
    await Everything(room, "turnOff");
}
