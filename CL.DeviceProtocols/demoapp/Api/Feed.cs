using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Protocols.ZWave.Library;
using CodeLogic.Core.Events;
using DeviceProtocols.Demo.Rules;

namespace DeviceProtocols.Demo.Api;

/// <summary>Everything that happens, for the pages that are open, and the last of it for those that open later.</summary>
internal sealed class Feed
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    private readonly Lock _lock = new();
    private readonly List<ChannelWriter<string>> _pages = [];
    private readonly Queue<object> _activity = new();
    private readonly Queue<object> _log = new();
    private readonly Queue<object> _radio = new();
    private readonly DeviceProtocolsLibrary _home;

    public Feed(DeviceProtocolsLibrary home, IEventBus events)
    {
        _home = home;
        events.Subscribe<StateChangedEvent>(e =>
        {
            Send("device", new { key = e.Device.Key });
            // Numbers that change all the time would hide what matters.
            if (e.State.Kind != StateKind.Number || e.State.Options.Count > 0) Activity("state", e.Device, $"{e.State.Label}{Of(e.Device, e.State.Endpoint)}: {Words.Of(e.State)}");
        });
        events.Subscribe<ButtonEvent>(e => Activity("button", e.Device, $"{e.Button.Label}: {e.Action.ToString().ToLowerInvariant()}{(e.Presses > 1 ? $" {e.Presses} times" : "")}{(e.Slot is { } slot ? $" with the tag or code in slot {slot}" : "")}"));
        events.Subscribe<DeviceNoticeEvent>(e => { Send("device", new { key = e.Device.Key }); Activity("notice", e.Device, e.Name switch { "credentialUsed" => "A known tag or code was used", "credentialRead" => "It read a tag or code that it does not know", _ => e.Name }); });
        events.Subscribe<LinksChangedEvent>(e => Send("device", new { key = e.Device.Key }));
        events.Subscribe<DeviceOnlineEvent>(e => { Send("home", new { }); Activity(e.IsOnline ? "online" : "offline", e.Device, e.IsOnline ? "It answers again" : "It does not answer any more"); });
        events.Subscribe<FunctionFinishedEvent>(e => Activity(e.Success ? "done" : "failed", e.Device, e.Message));
        events.Subscribe<DeviceAddedEvent>(e => { Send("home", new { }); Activity("added", e.Device, "It joined the network"); });
        events.Subscribe<DeviceRemovedEvent>(e => { Send("home", new { }); Activity("removed", null, $"{e.Name} was removed"); });
        events.Subscribe<DeviceReadingEvent>(e =>
        {
            Send("device", new { key = e.Device.Key });
            if (e.Reading.State == ReadingState.Read) Activity("done", e.Device, $"It was read. It is a {e.Device.Info.FullName}");
            else if (e.Reading.State == ReadingState.Failed) Activity("failed", e.Device, $"It could not be read: {e.Reading.Problem}");
        });
        events.Subscribe<DeviceReadyEvent>(_ => Send("home", new { }));
        events.Subscribe<DeviceRenamedEvent>(_ => Send("home", new { }));
        events.Subscribe<ObjectsChangedEvent>(_ => Send("home", new { }));
        events.Subscribe<NetworkAddedEvent>(e => { Attach([e.Network]); Send("home", new { }); });
        events.Subscribe<NetworkRemovedEvent>(e => { Send("home", new { }); Tell("network", $"The network {e.Name} was removed"); });
        events.Subscribe<NetworkConnectedEvent>(e => { Send("home", new { }); Tell("network", $"The network {e.Network.Name} is connected"); });
        events.Subscribe<NetworkLostEvent>(e => { Send("home", new { }); Tell("warning", $"The network {e.Network.Name} is lost: {e.Reason}"); });
        events.Subscribe<GuideStepEvent>(e => Send("guide", GuideApi.Describe(e.Run, e.Step)));
    }

    private static string Of(Device d, byte endpoint) => endpoint == 0 ? "" : $" ({d.NameOfEndpoint(endpoint)})";

    /// <summary>What rules do.</summary>
    public void Follow(RuleEngine engine, RuleStore store)
    {
        engine.Changed += r => { lock (r.Steps) Send("run", r); };
        engine.Notified += (rule, text) => { Send("notify", new { rule = rule.Name, text }); Tell("rule", $"{rule.Name}: {text}"); };
        engine.Tripped += rule =>
        {
            Send("rules", new { });
            Tell("warning", $"The rule \"{rule.Name}\" started itself again and again. It is off now.");
            _ = store.ChangeAsync(rules => rules); // also after a restart
        };
    }

    /// <summary>The logs of the networks, and what a radio sends and hears.</summary>
    public void Attach(IEnumerable<Network> networks)
    {
        foreach (var n in networks)
        {
            n.LogWritten += e => Keep(_log, 500, "log", new { time = e.Time, network = e.Network, level = e.Level.ToString().ToLowerInvariant(), message = e.Message, exception = e.Exception });
            if (n is ZWaveNetwork z) z.SerialTraced += e => Keep(_radio, 1000, "radio", new { time = e.Time, network = z.Name, direction = e.Direction.ToString().ToLowerInvariant(), kind = e.Kind.ToString().ToLowerInvariant(), text = e.Summary, hex = e.Hex, node = e.NodeId });
        }
    }

    private void Activity(string kind, Device? device, string text) => Keep(_activity, 300, "activity", new { time = DateTimeOffset.UtcNow, kind, key = device?.Key, name = device?.Name, text });

    public void Tell(string kind, string text) => Keep(_activity, 300, "activity", new { time = DateTimeOffset.UtcNow, kind, text });

    private void Keep(Queue<object> queue, int most, string kind, object item)
    {
        lock (_lock)
        {
            queue.Enqueue(item);
            while (queue.Count > most) queue.Dequeue();
        }
        Send(kind, item);
    }

    public object[] Recent(string kind)
    {
        lock (_lock) return [.. kind switch { "log" => _log, "radio" => _radio, _ => _activity }];
    }

    public void Send(string kind, object data)
    {
        lock (_lock)
        {
            if (_pages.Count == 0) return;
            var line = $"event: {kind}\ndata: {(data is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(data, Json))}\n\n";
            foreach (var p in _pages) p.TryWrite(line);
        }
    }

    /// <summary>Server-Sent Events: one connection for each page.</summary>
    public async Task StreamAsync(HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.ContentType = "text/event-stream";
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_lock) _pages.Add(channel.Writer);
        var lifetime = http.RequestServices.GetRequiredService<IHostApplicationLifetime>();
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
        try
        {
            await http.Response.WriteAsync("event: hello\ndata: {}\n\n", end.Token);
            await http.Response.Body.FlushAsync(end.Token);
            await foreach (var line in channel.Reader.ReadAllAsync(end.Token))
            {
                await http.Response.WriteAsync(line, end.Token);
                while (channel.Reader.TryRead(out var more)) await http.Response.WriteAsync(more, end.Token);
                await http.Response.Body.FlushAsync(end.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally { lock (_lock) _pages.Remove(channel.Writer); }
    }
}

internal static class Answers
{
    /// <summary>A result as an answer: what went wrong is told in plain words, with its code.</summary>
    public static IResult Of(Error error) => Results.Json(new { error = error.Code, message = error.Message, field = error.Details }, statusCode: error switch
    {
        NotFoundError => 404,
        ValidationError => 422,
        ConflictError => 409,
        TimeoutError => 504,
        UnavailableError => 503,
        _ => 500,
    });

    public static IResult Of(Result result) => result.IsFailure ? Of(result.Error!) : Results.Json(new { ok = true });

    public static async Task<IResult> OfAsync(Task<Result> task) => Of(await task);
}
