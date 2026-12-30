using System.Text.Json;
using System.Text.Json.Serialization;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Catalog;
using CL.DeviceProtocols.Protocols.ZWave.Library;
using CodeLogic;
using DeviceProtocols.Demo.Api;
using DeviceProtocols.Demo.Rules;
using DeviceProtocols.Demo.Simulation;
using static CodeLogic.CodeLogic;

// The CL.DeviceProtocols demo: a house in the browser.
//
//   dotnet run --project CL.DeviceProtocols/demoapp                    your house; the page helps you to add your stick
//   dotnet run --project CL.DeviceProtocols/demoapp -- --simulate      a simulated house with a Z-Wave and a Zigbee network
//
// Then open http://localhost:5080. More options: --urls http://localhost:5080, --data <folder>.

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
if (args.Contains("--help"))
{
    Console.WriteLine("Options: --simulate (a house without a stick), --urls http://localhost:5080, --data <folder>");
    return 0;
}
var simulated = args.Contains("--simulate");
var url = Option("--urls") ?? "http://localhost:5080";
// The simulated house and the real one never share a folder: names and rules of one mean nothing in the other.
var root = Path.GetFullPath(Option("--data") ?? Path.Combine(AppContext.BaseDirectory, simulated ? "simulated" : "data"));

var library = Path.Combine(root, "Libraries", "CL.DeviceProtocols");
Directory.CreateDirectory(library);
var configFile = Path.Combine(library, "config.deviceprotocols.json");
if (simulated || !File.Exists(configFile))
{
    object[] networks = simulated
        ? [ new { name = "House", protocol = SimulatedProtocol.ProtocolName, port = "sim-zwave" }, new { name = "Outside", protocol = SimulatedProtocol.ProtocolName, port = "sim-zigbee" }]
        : []; // the guide adds the first one
    File.WriteAllText(configFile, JsonSerializer.Serialize(new { enabled = true, networks }, new JsonSerializerOptions { WriteIndented = true }));
}

var init = await InitializeAsync(o =>
{
    o.AppVersion = "1.0.0";
    o.FrameworkRootPath = root;
});
if (!init.Success) return 1;
await Libraries.LoadAsync<DeviceProtocolsLibrary>();
var home = Libraries.Get<DeviceProtocolsLibrary>()!;
if (simulated)
{
    home.Protocols.Add(new SimulatedProtocol());
    home.Catalog.AddRange(Sample.All);
    home.Sticks.AddRange(SimulatedPorts.Sticks);
    home.Ports = SimulatedPorts.List;
}
home.UseCatalog();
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
    if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !http.Request.Headers.ContainsKey("X-DeviceProtocols")) { http.Response.StatusCode = 403; return; }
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
Console.WriteLine($"\n  {(simulated ? "A simulated house" : "Your house")}: open {url}\n  Data: {root}\n");
await app.RunAsync();
await stop.CancelAsync();
await clock;
await StopAsync();
return 0;
