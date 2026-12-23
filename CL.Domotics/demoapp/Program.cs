using System.Text.Json;
using System.Text.Json.Serialization;
using CL.Domotics;
using CL.Domotics.Devices;
using CL.Domotics.Protocols.ZWave.Library;
using CodeLogic;
using Domotics.Demo.Api;
using Domotics.Demo.Rules;
using Domotics.Demo.Simulation;
using static CodeLogic.CodeLogic;

// The CL.Domotics demo: a house in the browser. Without a port it simulates one.
//
//   dotnet run --project CL.Domotics/demoapp                    a simulated house with a Z-Wave and a Zigbee network
//   dotnet run --project CL.Domotics/demoapp -- --port COM3     your stick
//
// Then open http://localhost:5080. More options: --urls http://localhost:5080, --data <folder>.

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
if (args.Contains("--help"))
{
    Console.WriteLine("Options: --port COM3 (a Z-Wave stick; without it a house is simulated), --urls http://localhost:5080, --data <folder>");
    return 0;
}
var port = Option("--port");
var simulated = port is null;
var url = Option("--urls") ?? "http://localhost:5080";
// The simulated house and the real one never share a folder: names and rules of one mean nothing in the other.
var root = Path.GetFullPath(Option("--data") ?? Path.Combine(AppContext.BaseDirectory, simulated ? "simulated" : "data"));

var library = Path.Combine(root, "Libraries", "CL.Domotics");
Directory.CreateDirectory(library);
var configFile = Path.Combine(library, "config.domotics.json");
if (simulated || !File.Exists(configFile))
{
    object networks = simulated
        ? new object[] { new { name = "House", protocol = SimulatedProtocol.ProtocolName, port = "sim-zwave" }, new { name = "Outside", protocol = SimulatedProtocol.ProtocolName, port = "sim-zigbee" } }
        : new object[] { new { name = "House", protocol = ProtocolNames.ZWave, port } };
    File.WriteAllText(configFile, JsonSerializer.Serialize(new { enabled = true, networks }, new JsonSerializerOptions { WriteIndented = true }));
}

var init = await InitializeAsync(o =>
{
    o.AppVersion = "1.0.0";
    o.FrameworkRootPath = root;
});
if (!init.Success) return 1;
await Libraries.LoadAsync<DomoticsLibrary>();
var home = Libraries.Get<DomoticsLibrary>()!;
if (simulated)
{
    home.Protocols.Add(new SimulatedProtocol());
    home.Catalog.AddRange(Sample.All);
}
home.UseDevices();
await ConfigureAsync();

var feed = new Feed(home, GetEventBus());
await StartAsync();
if (simulated) await SimulatedHome.FurnishAsync(home);

using var engine = new RuleEngine(() => home.Devices, home.Objects, GetEventBus());
var store = new RuleStore(Path.Combine(root, "rules.json"), engine);
if (store.Load() is { } wrong) feed.Tell("warning", wrong);
if (simulated && !File.Exists(Path.Combine(root, "rules.json"))) await store.ChangeAsync(_ => Examples.Rules());
feed.Follow(engine, store);
feed.Attach(home.Networks.Values);

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = ["--urls", url], ContentRootPath = AppContext.BaseDirectory });
builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    o.SerializerOptions.RespectNullableAnnotations = true;
});
var app = builder.Build();
var port80 = new Uri(url.Split(';')[0].Replace("*", "localhost").Replace("+", "localhost"));
app.Use(async (http, next) =>
{
    // There is no login, so nobody but the page itself may change something: another website cannot send this header without being asked first, and
    // on this computer only its own names are answered.
    var isLocal = port80.IsLoopback;
    if (isLocal && http.Request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]")) { http.Response.StatusCode = 421; return; }
    if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !http.Request.Headers.ContainsKey("X-Domotics")) { http.Response.StatusCode = 403; return; }
    http.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'";
    http.Response.Headers.XContentTypeOptions = "nosniff";
    if (http.Request.Path.StartsWithSegments("/api")) http.Response.Headers.CacheControl = "no-store";
    else http.Response.Headers.CacheControl = "no-cache";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapHome(home, feed, simulated);
app.MapGuides(home, feed);
app.MapRules(home, engine, store);
app.MapNetworks(home, feed);
app.MapGet("/api/events", feed.StreamAsync);

using var stop = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
var clock = Task.Run(() => engine.RunClockAsync(stop.Token));
Console.WriteLine($"\n  {(simulated ? "A simulated house" : $"Your house on {port}")}: open {url}\n  Data: {root}\n");
await app.RunAsync();
await stop.CancelAsync();
await clock;
await StopAsync();
return 0;
