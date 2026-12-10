using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using CL.Zwave.Devices.Views;
using CL.Zwave.Library;
using CL.Zwave.Serial.Host;
using CodeLogic;
using CodeLogic.Core.Events;
using static CodeLogic.CodeLogic;

// CL.Zwave demo: shows every node's views (from its .app.json, or the generic view) in a browser, live.
//
//   dotnet run --project CL.Zwave/demoapp -- [--port COM3] [--allow-writes] [--urls http://localhost:5080]
//
// Read-only unless --allow-writes is given: writes and feature actions are refused. The controller does not interview
// on start (interviewOnStart false in the config this demo writes); it shows what the network cache knows and what
// nodes report.

var allowWrites = args.Contains("--allow-writes");
var port = ArgValue("--port");

// Write a starting config on first run: the device collection next to the demo, no interview on start.
var libraryDir = Path.Combine(AppContext.BaseDirectory, "CodeLogic", "Libraries", "CL.Zwave");
var configPath = Path.Combine(libraryDir, "config.zwave.json");
if (!File.Exists(configPath))
{
    Directory.CreateDirectory(libraryDir);
    File.WriteAllText(configPath, JsonSerializer.Serialize(new
    {
        enabled = true,
        deviceFolders = new[] { "devices" },
        controllers = new[] { new { name = "Default", port = port ?? "", interviewOnStart = false, useCache = true, serialLog = true } },
    }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Wrote {configPath}");
}
Console.WriteLine($"Network keys: {Path.Combine(libraryDir, "data", "<controller>", "keys.json")} (put the network's keys there before the first start)");

var init = await InitializeAsync(o => o.AppVersion = "1.0.0");
if (!init.Success) return 1;
await Libraries.LoadAsync<ZwaveLibrary>();
await ConfigureAsync();
var zwave = Libraries.Get<ZwaveLibrary>()!;

// Live log: every controller's log lines (Debug included) go to a ring buffer and to the open /api/logs streams.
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
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/info", () => new
{
    allowWrites,
    deviceFiles = zwave.DeviceRepository.Devices.Count,
    deviceFileErrors = zwave.DeviceRepository.Errors.Select(e => e.ToString()),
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
        name = n.DeviceFile is { } f ? $"{f.Manufacturer} {f.Name}" : $"Node {n.Id}",
        deviceId = n.DeviceFile?.Id,
        status = n.Status.ToString(),
        ready = n.IsReady,
        sleeping = n.IsSleeping,
    })));

app.MapGet("/api/nodes/{controller}/{id:int}/views", (string controller, int id) =>
    zwave.Controller(controller) is { IsSuccess: true } c && c.Value!.GetViews((ushort)id) is { IsSuccess: true } v
        ? Results.Text(JsonSerializer.Serialize(v.Value, json), "application/json")
        : Results.NotFound());

app.MapPost("/api/nodes/{controller}/{id:int}/invoke", async (string controller, int id, WidgetAction action, CancellationToken ct) =>
{
    if (!allowWrites)
        return Results.Json(new { error = "The demo is read-only. Start it with --allow-writes to send commands." }, statusCode: 403);
    if (zwave.Controller(controller) is not { IsSuccess: true } c) return Results.NotFound();
    var r = await c.Value!.InvokeAsync((ushort)id, action, ct);
    return r.IsSuccess
        ? Results.Text(JsonSerializer.Serialize(new { ok = true, result = r.Value }, json), "application/json")
        : Results.Json(new { error = r.Error!.Message, code = r.Error.Code }, statusCode: 400);
});

// Server-Sent Events: one line per Z-Wave event, so the page refreshes the node it shows.
app.MapGet("/api/events", async (HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.ContentType = "text/event-stream";
    http.Response.Headers.CacheControl = "no-cache";
    var channel = Channel.CreateBounded<object>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });
    var bus = GetEventBus();
    IEventSubscription[] subscriptions =
    [
        bus.Subscribe<ZwaveValueChangedEvent>(e => channel.Writer.TryWrite(new { type = "value", controller = e.Controller, nodeId = e.NodeId, valueId = e.ValueId.ToString(), commandClass = e.ValueId.CommandClass.ToString(), property = e.ValueId.Property, key = e.ValueId.PropertyKey, value = e.Value, time = DateTimeOffset.Now })),
        bus.Subscribe<ZwaveNodeStatusEvent>(e => channel.Writer.TryWrite(new { type = "status", controller = e.Controller, nodeId = e.NodeId, status = e.Status.ToString() })),
        bus.Subscribe<ZwaveNodeReadyEvent>(e => channel.Writer.TryWrite(new { type = "ready", controller = e.Controller, nodeId = e.NodeId })),
        bus.Subscribe<ZwaveFeatureEvent>(e => channel.Writer.TryWrite(new { type = "feature", controller = e.Controller, nodeId = e.NodeId, feature = e.Feature, name = e.Name, data = e.Data, time = DateTimeOffset.Now })),
        bus.Subscribe<ZwaveValueNotificationEvent>(e => channel.Writer.TryWrite(new { type = "notification", controller = e.Controller, nodeId = e.NodeId, commandClass = e.ValueId.CommandClass.ToString(), property = e.ValueId.Property, key = e.ValueId.PropertyKey, value = e.Value, time = DateTimeOffset.Now })),
        bus.Subscribe<ZwaveControllerReadyEvent>(e => channel.Writer.TryWrite(new { type = "controller", controller = e.Controller })),
        bus.Subscribe<ZwaveControllerLostEvent>(e => channel.Writer.TryWrite(new { type = "controller", controller = e.Controller })),
    ];
    try
    {
        await http.Response.WriteAsync(": connected\n\n", ct);
        await http.Response.Body.FlushAsync(ct);
        await foreach (var e in channel.Reader.ReadAllAsync(ct))
        {
            string data;
            try
            {
                data = JsonSerializer.Serialize(e, json);
            }
            catch (Exception ex) when (ex is NotSupportedException or JsonException or InvalidOperationException)
            {
                continue; // a value the serializer cannot write; the page reloads the view anyway
            }
            await http.Response.WriteAsync($"data: {data}\n\n", ct);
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
    }
});

app.MapGet("/api/logs/recent", () => liveLog.Snapshot());
app.MapGet("/api/logs", (HttpContext http, CancellationToken ct) => Stream(http, liveLog, ct));
app.MapGet("/api/serial/recent", () => serialFeed.Snapshot());
app.MapGet("/api/serial", (HttpContext http, CancellationToken ct) => Stream(http, serialFeed, ct));

Console.WriteLine(allowWrites ? "Writes are ALLOWED (--allow-writes)." : "Read-only: writes and actions are refused (start with --allow-writes to allow them).");
await app.RunAsync();
await StopAsync();
return 0;

// Server-Sent Events from a live feed until the browser goes away.
async Task Stream<T>(HttpContext http, LiveFeed<T> feed, CancellationToken ct)
{
    http.Response.Headers.ContentType = "text/event-stream";
    http.Response.Headers.CacheControl = "no-cache";
    var reader = feed.Subscribe(out var unsubscribe);
    try
    {
        await http.Response.WriteAsync(": connected\n\n", ct);
        await http.Response.Body.FlushAsync(ct);
        await foreach (var item in reader.ReadAllAsync(ct))
        {
            await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(item, json)}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }
    catch (OperationCanceledException)
    {
        // The browser went away.
    }
    finally
    {
        unsubscribe();
    }
}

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
    private readonly List<Channel<T>> _streams = [];
    private readonly Lock _lock = new();

    public void Add(T item)
    {
        lock (_lock)
        {
            _recent.Enqueue(item);
            while (_recent.Count > capacity) _recent.Dequeue();
            foreach (var s in _streams) s.Writer.TryWrite(item);
        }
    }

    public T[] Snapshot()
    {
        lock (_lock) return [.. _recent];
    }

    public ChannelReader<T> Subscribe(out Action unsubscribe)
    {
        var channel = Channel.CreateBounded<T>(new BoundedChannelOptions(5000) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_lock) _streams.Add(channel);
        unsubscribe = () =>
        {
            lock (_lock) _streams.Remove(channel);
        };
        return channel.Reader;
    }
}
