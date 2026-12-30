using System.Text.Json;
using System.Collections.Concurrent;
using CL.DeviceProtocols;
using DeviceProtocols.Demo.Simulation;

namespace DeviceProtocols.Demo.Api;

internal sealed record RepairBody(List<string>? Addresses);

/// <summary>Networks: the map, tests and repairs, and the simulated house.</summary>
internal static class NetworkApi
{
    private sealed class Repair(CancellationTokenSource stop)
    {
        public CancellationTokenSource Stop => stop;
        public RepairProgress? Progress { get; set; }
    }

    private static readonly ConcurrentDictionary<string, Repair> Running = new();

    public static void MapNetworks(this WebApplication app, DeviceProtocolsLibrary home, Feed feed)
    {
        IResult On(string name, Func<Network, IResult> then) => home.Network(name) is var n && n.IsFailure ? Answers.Of(n.Error!) : then(n.Value!);

        app.MapGet("/api/networks/{name}/map", (string name) => On(name, n =>
        {
            var map = n.GetMap();
            return map.IsFailure ? Answers.Of(map.Error!) : Results.Json(new { map = map.Value, repair = Running.TryGetValue(n.Name, out var r) ? r.Progress ?? new(0, 0, null, "Starting…") : null });
        }));
        app.MapPost("/api/networks/{name}/map/refresh", async (string name, CancellationToken ct) => home.Network(name) is var n && n.IsFailure ? Answers.Of(n.Error!) : Answers.Of(await n.Value!.RefreshMapAsync(ct)));
        app.MapPost("/api/networks/{name}/test/{address}", (string name, string address, CancellationToken ct) => HomeApi.WithAsync(home, name, address, async d =>
        {
            var r = await d.Network.TestLinkAsync(d, ct);
            return r.IsFailure ? Answers.Of(r.Error!) : Results.Json(r.Value);
        }));
        app.MapPost("/api/networks/{name}/repair", (string name, RepairBody body) => On(name, n =>
        {
            var devices = body.Addresses is { Count: > 0 } a ? n.Devices.Where(d => a.Contains(d.Address)).ToList() : null;
            var repair = new Repair(CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping));
            if (!Running.TryAdd(n.Name, repair)) return Answers.Of(Error.Conflict(DeviceProtocolsErrors.Busy, "A repair is running already."));
            _ = Task.Run(async () =>
            {
                try
                {
                    var r = await n.RepairAsync(devices, new Now(p => { repair.Progress = p; feed.Send("repair", new { network = n.Name, progress = p }); }), repair.Stop.Token);
                    var text = r.IsFailure ? r.Error!.Message : $"{r.Value!.Repaired} repaired{(r.Value.Failed.Count > 0 ? $", {r.Value.Failed.Count} failed" : "")}{(r.Value.WasStopped ? ", stopped" : "")}.";
                    feed.Tell("network", $"Repair of {n.Name}: {text}");
                    feed.Send("repair", new { network = n.Name, ended = true, message = text });
                }
                finally { Running.TryRemove(n.Name, out _); }
            });
            return Results.Json(new { ok = true });
        }));
        app.MapDelete("/api/networks/{name}/repair", (string name) =>
        {
            if (Running.TryGetValue(name, out var r)) r.Stop.Cancel();
            return Results.Json(new { ok = r is not null });
        });

        app.MapGet("/api/recent/{kind}", (string kind) => feed.Recent(kind));

        // ── Settings ───────────────────────────────────────────────────────
        app.MapGet("/api/ports", () => home.FindPorts().Select(p => new { port = p.Port.Port, device = p.Port.Device, name = p.Stick?.Name, text = p.ToString(), usb = p.Port.IsUsb, protocols = p.Stick?.Protocols.Select(ProtocolNames.Label) }));
        app.MapGet("/api/networks/{name}/options", (string name) => home.Options(name) is var o && o.IsFailure ? Answers.Of(o.Error!)
            : Results.Json(o.Value!.Select(x => new { name = x.Field.Name, kind = x.Field.Kind, label = x.Field.Label, description = x.Field.Description, group = x.Group, value = x.Value, options = x.Field.Options.Select(c => new { value = c.Key, label = c.Value }) })));
        app.MapPost("/api/networks/{name}/options", async (string name, JsonElement values) => Answers.Of(await home.SetOptionsAsync(name, DeviceArguments.FromJson(values))));
        app.MapDelete("/api/networks/{name}", async (string name) => Answers.Of(await home.RemoveNetworkAsync(name)));

        // ── Only in the simulated house: what a person would do ─────────────
        app.MapGet("/api/simulate/home", () => SimulatedPorts.Events);
        app.MapPost("/api/simulate/home/{id}", (string id) => Results.Json(new { ok = SimulatedPorts.Plug(id) }));
        app.MapGet("/api/simulate/{name}", (string name) => On(name, n => Results.Json(n is SimulatedNetwork s ? s.Presses : [])));
        app.MapPost("/api/simulate/{name}/{id}", (string name, string id, string? product) => On(name, n =>
        {
            if (n is not SimulatedNetwork s) return Results.NotFound();
            if (product is { Length: > 0 }) s.NextProduct = product;
            return Results.Json(new { ok = s.Press(id) });
        }));
        app.MapGet("/api/simulate/{name}/{address}/events", (string name, string address) => HomeApi.With(home, name, address, d => Results.Json(d.Link is SimulatedLink l ? l.Events : [])));
        app.MapPost("/api/simulate/{name}/{address}/events/{id}", (string name, string address, string id) => HomeApi.With(home, name, address, d => Results.Json(new { ok = d.Link is SimulatedLink l && l.Do(id) })));
    }

    private sealed class Now(Action<RepairProgress> report) : IProgress<RepairProgress>
    {
        public void Report(RepairProgress value) => report(value);
    }
}
