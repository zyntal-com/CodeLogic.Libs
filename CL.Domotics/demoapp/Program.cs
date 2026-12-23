using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using CL.Domotics.Devices;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Mesh;
using Domotics.Demo;
using CL.Domotics.Protocols.ZWave.Library;
using CL.Domotics.Protocols.ZWave.Serial.Host;
using CodeLogic;
using CodeLogic.Core.Events;
using static CodeLogic.CodeLogic;

// CL.Domotics demo: shows every node's views (from its device class, or the generic view) in a browser, live.
//
//   dotnet run --project CL.Domotics/demoapp -- [--port COM3] [--allow-writes] [--urls http://localhost:5080]
//
// Read-only unless --allow-writes is given: writes and device functions are refused. The controller does not interview
// on start (interviewOnStart false in the config this demo writes); it shows what the network cache knows and what
// nodes report.

var allowWrites = args.Contains("--allow-writes");
var port = ArgValue("--port");

// Write a starting config on first run: no interview on start.
var libraryDir = Path.Combine(AppContext.BaseDirectory, "CodeLogic", "Libraries", "CL.Domotics");
var configPath = Path.Combine(libraryDir, "config.zwave.json");
if (!File.Exists(configPath))
{
    Directory.CreateDirectory(libraryDir);
    File.WriteAllText(configPath, JsonSerializer.Serialize(new
    {
        enabled = true,
        controllers = new[] { new { name = "Default", port = port ?? "", interviewOnStart = false, useCache = true, serialLog = true } },
    }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Wrote {configPath}");
}
Console.WriteLine($"Network keys: {Path.Combine(libraryDir, "data", "<controller>", "keys.json")} (put the network's keys there before the first start)");

var init = await InitializeAsync(o => o.AppVersion = "1.0.0");
if (!init.Success) return 1;
await Libraries.LoadAsync<ZWaveLibrary>();
await ConfigureAsync();
var zwave = Libraries.Get<ZWaveLibrary>()!;
zwave.UseDevices(); // every device of CL.Domotics.Protocols.ZWave.Devices

// Live log: every controller's log lines (Debug included) go to a ring buffer and to the open /api/stream streams.
// Attached before Start, so the start-up lines are included.
var liveLog = new LiveFeed<LogLine>(1000);
zwave.LogWritten += e => liveLog.Add(new LogLine(e.Time, e.Controller, e.Level.ToString(), e.Message, e.Exception));
// Serial monitor: every frame on the wire and every decoded node command.
var serialFeed = new LiveFeed<SerialLine>(3000);
zwave.SerialTraced += (controller, e) => serialFeed.Add(new SerialLine(e.Time, controller, e.Direction, e.Kind, e.Summary, e.Hex, e.NodeId, e.Function));
await StartAsync();

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
};

// Only the ASP.NET Core options (e.g. --urls) go to the web host.
var webArgs = args.Where((a, i) => a != "--allow-writes" && a != "--port" && (i == 0 || args[i - 1] != "--port")).ToArray();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = webArgs, ContentRootPath = AppContext.BaseDirectory });
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    o.SerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
});
var app = builder.Build();
var heal = new HealScheduler(zwave, libraryDir, allowWrites);
heal.Start(app.Lifetime.ApplicationStopping);
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/info", () => new
{
    allowWrites,
    devices = zwave.CatalogDevices.Count,
    serialLogs = zwave.Controllers.Values.Where(c => c.Config.SerialLog)
        .Select(c => Path.Combine(libraryDir, "logs", $"zwave-serial-{c.Name.ToLowerInvariant()}.log")),
});

app.MapGet("/api/controllers", () => zwave.Controllers.Values.Select(c => new
{
    name = c.Name,
    connected = c.IsConnected,
    health = c.Health().Message,
}));

app.MapGet("/api/nodes", () => zwave.Controllers.Values.Where(c => c.Driver is not null).SelectMany(c => c.Driver!.Nodes.Values
    .Where(n => n.Id != c.Driver.Context.OwnNodeId)
    .OrderBy(n => n.Id)
    .Select(n => new
    {
        controller = c.Name,
        id = n.Id,
        name = n.Device?.DisplayName ?? $"Node {n.Id}",
        deviceId = (n.Device as Device)?.Info.Id,
        status = n.Status.ToString(),
        ready = n.IsReady,
        sleeping = n.IsSleeping,
        waitingForWakeUp = n.WaitingForWakeUp,
        lastSeen = n.LastSeen,
    })));

// Refreshing only reads values, so it is allowed without --allow-writes.
app.MapPost("/api/refresh", async (CancellationToken ct) =>
{
    foreach (var c in zwave.Controllers.Values) await c.RefreshAsync(null, ct);
    return Results.Json(new { ok = true });
});

app.MapPost("/api/nodes/{controller}/{id:int}/refresh", async (string controller, int id, CancellationToken ct) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure) return Results.NotFound();
    var r = await c.Value!.RefreshAsync((ushort)id, ct);
    return r.IsFailure ? Results.Json(new { error = r.Error!.Message, code = r.Error.Code }, statusCode: 400) : Results.Json(new { ok = true });
});

// Diagnostics (read only): the neighbours the controller has stored for a node.
app.MapGet("/api/nodes/{controller}/{id:int}/neighbors", async (string controller, int id, CancellationToken ct) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure || c.Value!.Driver is null) return Results.NotFound();
    var r = await c.Value.Driver.GetNodeNeighborsAsync((ushort)id, false, ct);
    return r.IsFailure ? Results.Json(new { error = r.Error!.Message }, statusCode: 400) : Results.Json(new { node = id, neighbors = r.Value });
});

// ── Mesh ──────────────────────────────────────────────────────────────────
// Reads and link tests are always allowed (a link test is ordinary traffic and changes nothing on a device). Healing writes:
// it needs --allow-writes and a body with confirm: true.
app.MapGet("/api/mesh/{controller}", (string controller) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure) return Results.NotFound();
    var snap = c.Value!.GetMeshSnapshot();
    if (snap.IsFailure) return Results.Json(new { error = snap.Error!.Message }, statusCode: 400);
    var analysis = MeshAnalyzer.Analyze(snap.Value!);
    return Results.Text(JsonSerializer.Serialize(new { snapshot = snap.Value, analysis }, json), "application/json");
});

app.MapPost("/api/mesh/{controller}/neighbors/refresh", async (string controller, CancellationToken ct) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure) return Results.NotFound();
    var r = await c.Value!.RefreshNeighborsAsync(false, ct);
    return r.IsFailure ? Results.Json(new { error = r.Error!.Message }, statusCode: 400) : Results.Json(new { nodes = r.Value });
});

app.MapPost("/api/mesh/{controller}/nodes/{id:int}/link-test", async (string controller, int id, int? count, CancellationToken ct) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure) return Results.NotFound();
    var r = await c.Value!.TestLinkAsync((ushort)id, count ?? 5, ct);
    return r.IsFailure ? Results.Json(new { error = r.Error!.Message }, statusCode: 400) : Results.Text(JsonSerializer.Serialize(r.Value, json), "application/json");
});

app.MapPost("/api/mesh/{controller}/nodes/{id:int}/dismiss-move", (string controller, int id) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure || c.Value!.Driver is null) return Results.NotFound();
    c.Value.Driver.ClearMoveSuspicion((ushort)id);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/heal", () => HealState());

app.MapPost("/api/mesh/{controller}/heal", (string controller, HealRequest body) =>
{
    if (!allowWrites) return Results.Json(new { error = "Healing writes to the network. Start the demo with --allow-writes." }, statusCode: 403);
    if (body.Confirm != true) return Results.Json(new { error = "Healing needs confirm: true." }, statusCode: 400);
    var error = heal.Start(controller, new HealOptions
    {
        Nodes = body.Nodes?.Select(n => (ushort)n).ToArray(),
        OnlyFlagged = body.OnlyFlagged,
        IncludeSleeping = body.IncludeSleeping ?? true,
    }, "manual");
    return error is null ? Results.Json(HealState()) : Results.Json(new { error }, statusCode: 409);
});

app.MapDelete("/api/heal", () => { heal.Cancel(); return Results.Json(new { ok = true }); });

app.MapPut("/api/heal/schedule", (HealSchedule schedule) =>
{
    var error = heal.SetSchedule(schedule);
    return error is null ? Results.Json(HealState()) : Results.Json(new { error }, statusCode: 400);
});

// ── Battery overview ──────────────────────────────────────────────────────
app.MapGet("/api/battery", () => zwave.Controllers.Values.Where(c => c.Driver is not null).SelectMany(c =>
{
    var snap = c.Driver!.GetMeshSnapshot();
    var analysis = MeshAnalyzer.Analyze(snap);
    return snap.Nodes.Where(n => !n.IsController && (n.IsSleeping || n.BatteryPercent is not null)).Select(n => new
    {
        controller = c.Name,
        id = n.Id,
        name = n.Name,
        battery = n.BatteryPercent,
        status = n.Status.ToString(),
        sleeping = n.IsSleeping,
        lastSeen = n.LastSeen,
        wakeUpInterval = n.WakeUpIntervalSeconds,
        score = analysis.Nodes.FirstOrDefault(a => a.Id == n.Id)?.Score,
        findings = analysis.Findings.Where(f => f.Nodes.Count > 0 && f.Nodes[0] == n.Id && f.Severity >= FindingSeverity.Warning).Select(f => new { f.Code, f.Severity, f.Title }),
        waiting = c.Driver.Nodes.TryGetValue(n.Id, out var live) && live.WaitingForWakeUp,
    });
}).OrderBy(n => n.battery ?? 101).ThenBy(n => n.id));

// Everything about the devices in one answer, without live values: the same as devices.json.
app.MapGet("/api/devices/{controller}", (string controller) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure) return Results.NotFound();
    var d = c.Value!.DescribeDevices();
    return d.IsFailure ? Results.NotFound() : Results.Text(d.Value!.ToJson(), "application/json");
});

app.MapGet("/api/nodes/{controller}/{id:int}/views", (string controller, int id) =>
{
    var c = zwave.Controller(controller);
    if (c.IsFailure) return Results.NotFound();
    var v = c.Value!.GetViews((ushort)id);
    return v.IsFailure ? Results.NotFound() : Results.Text(JsonSerializer.Serialize(v.Value, json), "application/json");
});

app.MapPost("/api/nodes/{controller}/{id:int}/invoke", async (string controller, int id, WidgetAction action, CancellationToken ct) =>
{
    if (!allowWrites)
        return Results.Json(new { error = "The demo is read-only. Start it with --allow-writes to send commands." }, statusCode: 403);
    var c = zwave.Controller(controller);
    if (c.IsFailure) return Results.NotFound();
    var r = await c.Value!.InvokeAsync((ushort)id, action, ct);
    return r.IsSuccess
        ? Results.Text(JsonSerializer.Serialize(new { ok = true, result = r.Value }, json), "application/json")
        : Results.Json(new { error = r.Error!.Message, code = r.Error.Code }, statusCode: 400);
});

// Server-Sent Events, one stream per page: "event" (a Z-Wave event, so the page refreshes the node it shows),
// "log" (a live log line) and "serial" (a serial trace line). One stream, because a browser opens at most six
// connections to a host over HTTP/1.1: three streams per tab used them all up with two tabs open.
app.MapGet("/api/stream", async (HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.ContentType = "text/event-stream";
    http.Response.Headers.CacheControl = "no-cache";
    var channel = Channel.CreateBounded<(string Kind, object Data)>(new BoundedChannelOptions(5000) { FullMode = BoundedChannelFullMode.DropOldest });
    var bus = GetEventBus();
    IEventSubscription[] subscriptions =
    [
        bus.Subscribe<ZWaveValueChangedEvent>(e => channel.Writer.TryWrite(("event", new { type = "value", controller = e.Controller, nodeId = e.NodeId, valueId = e.ValueId.ToString(), commandClass = e.ValueId.CommandClass.ToString(), property = e.ValueId.Property, key = e.ValueId.PropertyKey, value = e.Value, time = DateTimeOffset.Now }))),
        bus.Subscribe<ZWaveNodeStatusEvent>(e => channel.Writer.TryWrite(("event", new { type = "status", controller = e.Controller, nodeId = e.NodeId, status = e.Status.ToString() }))),
        bus.Subscribe<ZWaveNodeRefreshedEvent>(e => channel.Writer.TryWrite(("event", new { type = "refreshed", controller = e.Controller, nodeId = e.NodeId, success = e.Success, error = e.Error, time = DateTimeOffset.Now }))),
        bus.Subscribe<ZWaveNodeReadyEvent>(e => channel.Writer.TryWrite(("event", new { type = "ready", controller = e.Controller, nodeId = e.NodeId }))),
        bus.Subscribe<ZWaveDeviceEvent>(e => channel.Writer.TryWrite(("event", new { type = "feature", controller = e.Controller, nodeId = e.NodeId, feature = e.Source, name = e.Name, data = e.Data, time = DateTimeOffset.Now }))),
        bus.Subscribe<ZWaveValueNotificationEvent>(e => channel.Writer.TryWrite(("event", new { type = "notification", controller = e.Controller, nodeId = e.NodeId, commandClass = e.ValueId.CommandClass.ToString(), property = e.ValueId.Property, key = e.ValueId.PropertyKey, value = e.Value, time = DateTimeOffset.Now }))),
        bus.Subscribe<ZWaveNodeRoutesChangedEvent>(e => channel.Writer.TryWrite(("mesh", new { type = "routes", controller = e.Controller, nodeId = e.NodeId }))),
        bus.Subscribe<ZWaveNeighborsRefreshedEvent>(e => channel.Writer.TryWrite(("mesh", new { type = "neighbors", controller = e.Controller }))),
        bus.Subscribe<ZWaveNodeMovedEvent>(e => channel.Writer.TryWrite(("mesh", new { type = "moved", controller = e.Controller, nodeId = e.NodeId }))),
        bus.Subscribe<ZWaveControllerReadyEvent>(e => channel.Writer.TryWrite(("event", new { type = "controller", controller = e.Controller }))),
        bus.Subscribe<ZWaveControllerLostEvent>(e => channel.Writer.TryWrite(("event", new { type = "controller", controller = e.Controller }))),
    ];
    var unsubscribeLog = liveLog.Subscribe(line => channel.Writer.TryWrite(("log", line!)));
    var unsubscribeSerial = serialFeed.Subscribe(line => channel.Writer.TryWrite(("serial", line!)));
    Action onHeal = () => channel.Writer.TryWrite(("heal", HealState()));
    heal.Changed += onHeal;
    try
    {
        await http.Response.WriteAsync(": connected\n\n", ct);
        await http.Response.Body.FlushAsync(ct);
        await foreach (var e in channel.Reader.ReadAllAsync(ct))
        {
            string data;
            try
            {
                data = JsonSerializer.Serialize(e.Data, json);
            }
            catch (Exception ex) when (ex is NotSupportedException or JsonException or InvalidOperationException)
            {
                continue; // a value the serializer cannot write; the page reloads the view anyway
            }
            await http.Response.WriteAsync($"event: {e.Kind}\ndata: {data}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }
    catch (OperationCanceledException)
    {
        // The browser went away.
    }
    finally
    {
        foreach (var s in subscriptions) s.Dispose();
        unsubscribeLog();
        unsubscribeSerial();
        heal.Changed -= onHeal;
    }
});

app.MapGet("/api/logs/recent", () => liveLog.Snapshot());
app.MapGet("/api/serial/recent", () => serialFeed.Snapshot());

Console.WriteLine(allowWrites ? "Writes are ALLOWED (--allow-writes)." : "Read-only: writes and actions are refused (start with --allow-writes to allow them).");
await app.RunAsync();
await StopAsync();
return 0;

object HealState() => new
{
    allowWrites,
    running = heal.Running,
    schedule = heal.Schedule,
    next = heal.NextRun(),
    progress = heal.Progress,
    last = heal.Last,
};

string? ArgValue(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

/// <summary>A log line for the browser.</summary>
internal sealed record LogLine(DateTimeOffset Time, string Controller, string Level, string Message, string? Exception);

/// <summary>A serial monitor line for the browser.</summary>
internal sealed record SerialLine(DateTimeOffset Time, string Controller, TraceDirection Direction, TraceKind Kind, string Summary, string Hex, ushort? NodeId, string? Function);

/// <summary>Keeps the last items and hands new ones to every open stream.</summary>
internal sealed class LiveFeed<T>(int capacity)
{
    private readonly Queue<T> _recent = new();
    private readonly List<Action<T>> _listeners = [];
    private readonly Lock _lock = new();

    public void Add(T item)
    {
        lock (_lock)
        {
            _recent.Enqueue(item);
            while (_recent.Count > capacity) _recent.Dequeue();
            foreach (var listener in _listeners) listener(item);
        }
    }

    public T[] Snapshot()
    {
        lock (_lock) return [.. _recent];
    }

    public Action Subscribe(Action<T> onItem)
    {
        lock (_lock) _listeners.Add(onItem);
        return () =>
        {
            lock (_lock) _listeners.Remove(onItem);
        };
    }
}

/// <summary>The body of a manual heal.</summary>
record HealRequest(bool? Confirm, int[]? Nodes, bool OnlyFlagged, bool? IncludeSleeping);
