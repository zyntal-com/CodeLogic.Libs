using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Home;
using DeviceProtocols.Demo.Simulation;

namespace DeviceProtocols.Demo.Api;

internal sealed record LinkBody(byte Endpoint, int Group, string Target);
internal sealed record UnlinkBody(byte Endpoint, int Group, string Address, byte? TargetEndpoint = null);
internal sealed record RunBody(string Function, JsonElement? Arguments);
internal sealed record SettingBody(string Name, JsonElement Value);
internal sealed record NameBody(string? Name, byte Endpoint = 0);
internal sealed record PlaceBody(int? Object);
internal sealed record ReadBody(string[] Devices);
internal sealed record ObjectBody(string? Name, int? Parent, string? Icon);

/// <summary>Devices and rooms.</summary>
internal static class HomeApi
{
    public static void MapHome(this WebApplication app, DeviceProtocolsLibrary home, Feed feed, bool simulated)
    {
        app.MapGet("/api/home", () => new JsonObject
        {
            ["simulated"] = simulated,
            ["networks"] = new JsonArray([.. home.Networks.Values.Select(n => (JsonNode)new JsonObject
            {
                ["name"] = n.Name, ["protocol"] = n.Protocol, ["connected"] = n.IsConnected, ["health"] = n.Health().Message, ["hasMap"] = n.HasMap, ["devices"] = n.Devices.Count, ["port"] = home.ConnectionOf(n.Name),
                ["controller"] = n.Controller is { } c ? new JsonObject { ["name"] = c.Name, ["facts"] = new JsonArray([.. c.Facts.Select(f => (JsonNode)f)]) } : null,
                ["guides"] = new JsonArray([.. n.Guides.Select(g => (JsonNode)new JsonObject { ["name"] = g.Name, ["label"] = g.Label.Text })]),
            })]),
            // What a person can choose from, also when there is no network with it yet.
            ["protocols"] = new JsonArray(Protocol(ProtocolNames.ZWave, "Z-Wave", true), Protocol(ProtocolNames.Zigbee, "Zigbee", true)),
            ["objects"] = new JsonArray([.. home.Objects.Select(o => (JsonNode)new JsonObject { ["id"] = o.Id, ["name"] = o.Name, ["parent"] = o.ParentId, ["icon"] = o.Icon, ["path"] = home.Objects.PathOf(o) })]),
            ["summary"] = new JsonArray([.. home.Summary().Select(s => (JsonNode)new JsonObject { ["state"] = s.State, ["label"] = s.Label, ["count"] = s.Count, ["active"] = s.Active, ["value"] = s.Value, ["unit"] = s.Unit })]),
            ["devices"] = new JsonArray([.. home.Devices.Select(d => (JsonNode)Tile(d))]),
        });

        app.MapGet("/api/devices/{network}/{address}", (string network, string address) => With(home, network, address, d =>
        {
            var o = DeviceJson.Describe(d);
            foreach (var (k, v) in Tile(d)) o[k] = v?.DeepClone();
            o["settings"] = new JsonArray([.. d.Settings.Where(s => !s.IsHidden).Select(s => (JsonNode)DeviceJson.Setting(s))]);
            o["sourceUrl"] = d.Info.Source?.Url;
            if (d.As<ICodeSlots>() is { } slots) o["slots"] = new JsonArray([.. slots.Slots.Select(s => (JsonNode)new JsonObject { ["number"] = s.Number, ["used"] = s.IsUsed })]);
            return Results.Json(o);
        }));
        // What rules can use: every state with its type, every button, every function with its arguments.
        app.MapGet("/api/vocabulary", () => new JsonArray([.. home.Devices.Select(d =>
        {
            var all = DeviceJson.Describe(d);
            var o = new JsonObject { ["key"] = d.Key, ["name"] = d.Name, ["product"] = d.Info.FullName, ["object"] = d.Object?.Id };
            foreach (var part in new[] { "states", "buttons", "functions" }) if (all[part] is { } p) o[part] = p.DeepClone();
            foreach (var s in o["states"]!.AsArray()) if (s!["endpoint"] is { } e) s["output"] = d.NameOfEndpoint(e.GetValue<byte>());
            if (d.As<ICodeSlots>() is { } codes) o["slots"] = new JsonArray([.. codes.Slots.Where(x => x.IsUsed == true).Select(x => (JsonNode)x.Number)]);
            return (JsonNode)o;
        })]));
        app.MapGet("/api/tiles/{network}/{address}", (string network, string address) => With(home, network, address, d => Results.Json(Tile(d))));

        app.MapPost("/api/devices/{network}/{address}/run", (string network, string address, RunBody body, CancellationToken ct) => WithAsync(home, network, address, async d =>
        {
            var r = await d.RunAsync(body.Function, DeviceArguments.FromJson(body.Arguments), cancellationToken: ct);
            return r.IsFailure ? Answers.Of(r.Error!) : Results.Json(new { ok = true, message = r.Value!.Message, queued = r.Value.IsQueued });
        }));
        app.MapPost("/api/devices/{network}/{address}/setting", (string network, string address, SettingBody body) => WithAsync(home, network, address, async d =>
        {
            if (d.Settings.Find(body.Name) is not { } setting) return Answers.Of(Error.NotFound(DeviceProtocolsErrors.NotSupported, $"There is no setting {body.Name}."));
            object value = body.Value.ValueKind switch { JsonValueKind.Number => body.Value.GetDouble(), JsonValueKind.True => true, JsonValueKind.False => false, _ => body.Value.ToString() };
            if (setting.Check(value) is { IsFailure: true } bad) return Answers.Of(bad.Error!);
            var sending = setting.SetAsync(value);
            // A sleeping device gets it when it wakes up: the page does not wait for that.
            if (!d.Link.IsAwake && await Task.WhenAny(sending, Task.Delay(300)) != sending)
            {
                _ = Report(sending, d, setting, feed);
                return Results.Json(new { ok = true, queued = true, message = $"{d.Name} gets it when it wakes up." });
            }
            return Answers.Of(await sending);
        }));
        app.MapPost("/api/devices/{network}/{address}/recommended", (string network, string address) => WithAsync(home, network, address, async d =>
        {
            if (!d.Link.IsAwake) { _ = d.ApplyRecommendedAsync(); return Results.Json(new { ok = true, queued = true, message = $"{d.Name} gets them when it wakes up." }); }
            var all = await d.ApplyRecommendedAsync();
            return all.FirstOrDefault(r => r.Result.IsFailure) is { } bad ? Answers.Of(bad.Result.Error!) : Results.Json(new { ok = true, message = $"{all.Count} settings were changed." });
        }));
        app.MapPost("/api/devices/{network}/{address}/name", (string network, string address, NameBody body) =>
            WithAsync(home, network, address, d => Answers.OfAsync(body.Endpoint == 0 ? d.RenameAsync(body.Name) : d.RenameEndpointAsync(body.Endpoint, body.Name))));
        app.MapPost("/api/devices/{network}/{address}/place", (string network, string address, PlaceBody body) => WithAsync(home, network, address, d =>
            body.Object is { } id && home.Objects.Get(id) is null ? Task.FromResult(Answers.Of(Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, "The room is not there."))) : Answers.OfAsync(d.MoveAsync(body.Object is { } o ? home.Objects.Get(o) : null))));
        app.MapPost("/api/devices/{network}/{address}/refresh", (string network, string address) => WithAsync(home, network, address, d =>
        {
            if (d.Link.IsAwake) return Answers.OfAsync(d.Network.RefreshDeviceAsync(d));
            _ = d.Network.RefreshDeviceAsync(d);
            return Task.FromResult(Results.Json(new { ok = true, queued = true, message = $"{d.Name} is asked when it wakes up." }));
        }));
        // Who it controls directly. The reasons why one cannot be chosen come from the library.
        app.MapGet("/api/devices/{network}/{address}/links/{endpoint}/{group:int}", (string network, string address, byte endpoint, int group) => With(home, network, address, d =>
            d.As<ILinks>(endpoint) is not { } links ? Answers.Of(NoLinks()) : Results.Json(d.Network.Devices.Where(t => t.Key != d.Key).Select(t =>
                new { key = t.Key, name = t.Name, refused = links.CanLink(group, t) is { IsFailure: true } no ? no.Error!.Message : null }))));
        app.MapPost("/api/devices/{network}/{address}/link", (string network, string address, LinkBody body, CancellationToken ct) => WithAsync(home, network, address, d =>
            d.As<ILinks>(body.Endpoint) is not { } links ? Task.FromResult(Answers.Of(NoLinks()))
            : home.Devices.FirstOrDefault(t => t.Key == body.Target) is not { } target ? Task.FromResult(Answers.Of(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not there.")))
            : LaterAsync(d, links.LinkAsync(body.Group, target, cancellationToken: ct), feed, $"{d.Name} now controls {target.Name}")));
        app.MapPost("/api/devices/{network}/{address}/unlink", (string network, string address, UnlinkBody body, CancellationToken ct) => WithAsync(home, network, address, d =>
            d.As<ILinks>(body.Endpoint) is not { } links ? Task.FromResult(Answers.Of(NoLinks()))
            : links.Groups.FirstOrDefault(g => g.Id == body.Group)?.Targets.FirstOrDefault(t => t.Address == body.Address && t.Endpoint == body.TargetEndpoint) is not { } target
                ? Task.FromResult(Answers.Of(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "It does not control that one.")))
            : LaterAsync(d, links.UnlinkAsync(body.Group, target, ct), feed, $"{d.Name} no longer controls {target.Name}")));
        // The file is the body of the request. The update takes long, so it is only started here.
        app.MapPost("/api/devices/{network}/{address}/firmware", async (string network, string address, string file, HttpRequest request) =>
        {
            using var content = new MemoryStream();
            await request.Body.CopyToAsync(content);
            return await WithAsync(home, network, address, d =>
            {
                if (d.As<IFirmwareUpdate>() is not { } firmware) return Task.FromResult(Answers.Of(Error.Validation(DeviceProtocolsErrors.NotSupported, "Its firmware cannot be replaced.")));
                var told = 0;
                var progress = new Progress<double>(p =>
                {
                    var quarter = (int)(p * 4);
                    if (quarter > told) feed.Tell("update", $"{d.Name}: {(told = quarter) * 25}% of the new firmware is sent");
                });
                _ = UpdateAsync(firmware.UpdateAsync(Path.GetFileName(file), content.ToArray(), progress: progress), d, feed);
                return Task.FromResult(Results.Json(new { ok = true, queued = true, message = $"{d.Name} is being updated. This takes many minutes: keep it powered, and see Activity." }));
            });
        });

        app.MapPost("/api/devices/{network}/{address}/forget", (string network, string address) => WithAsync(home, network, address, d => Answers.OfAsync(d.Network.RemoveDeadDeviceAsync(d))));

        // Reads devices from the beginning: which product each is, what it can do, how it is set.
        app.MapPost("/api/read", (ReadBody body) =>
        {
            var wanted = home.Devices.Where(d => body.Devices.Contains(d.Key)).GroupBy(d => d.Network).ToList();
            foreach (var g in wanted) if (g.Key.ReadDevices([.. g]) is { IsFailure: true } bad) return Answers.Of(bad.Error!);
            return Results.Json(new { ok = true, count = wanted.Sum(g => g.Count()) });
        });

        // ── Rooms ───────────────────────────────────────────────────────────
        app.MapPost("/api/objects", async (ObjectBody body) =>
        {
            var parent = body.Parent is { } p ? home.Objects.Get(p) : null;
            var r = await home.Objects.AddAsync(body.Name ?? "", parent);
            if (r.IsSuccess && body.Icon is { Length: > 0 }) r = await home.Objects.SaveAsync(r.Value! with { Icon = body.Icon });
            return r.IsFailure ? Answers.Of(r.Error!) : Results.Json(new { id = r.Value!.Id });
        });
        app.MapPut("/api/objects/{id:int}", async (int id, ObjectBody body) =>
        {
            if (home.Objects.Get(id) is not { } o) return Answers.Of(Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, "The room is not there."));
            var r = await home.Objects.SaveAsync(o with { Name = body.Name ?? o.Name, ParentId = body.Parent, Icon = body.Icon });
            return r.IsFailure ? Answers.Of(r.Error!) : Results.Json(new { ok = true });
        });
        app.MapDelete("/api/objects/{id:int}", async (int id) => home.Objects.Get(id) is { } o ? Answers.Of(await home.Objects.RemoveAsync(o)) : Answers.Of(Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, "The room is not there.")));

        // ── The catalogue ───────────────────────────────────────────────────
        var known = home.Catalog.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        // People search for "dimmer", and only the description says that. Made once, in the background.
        var words = Task.Run(() => known.ToDictionary(e => e, e => $"{e.Name} {e.Id} {e.Create().Info.Description}"));
        app.MapGet("/api/catalog", async (string? q, string? protocol) =>
        {
            var (all, asked) = (await words, (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
            var found = known.Where(e => (protocol is null || e.Speaks(protocol)) && asked.All(w => all[e].Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            return new { total = found.Count, all = known.Count, items = found.Take(30).Select(e => new { id = e.Id, name = e.Name, description = all[e][(e.Name.Length + e.Id.Length + 2)..], protocols = e.Connections.Select(c => c.Protocol).Distinct() }) };
        });
        app.MapGet("/api/catalog/{vendor}/{device}", (string vendor, string device) =>
        {
            if (known.Find(e => e.Id == $"{vendor}/{device}") is not { } entry) return Results.NotFound();
            var d = entry.Create();
            return Results.Json(new
            {
                id = entry.Id, name = entry.Name, description = d.Info.Description, manufacturer = d.Info.Manufacturer, homepage = d.Info.Vendor?.Homepage, manual = d.Info.Links.Manual, instructions = d.Info.Instructions,
                protocols = entry.Connections.Select(c => c.Protocol).Distinct(), settings = d.Settings.Defined.Select(s => s.Name).Distinct().Count(), status = d.Info.Status, source = d.Info.Source?.Url,
            });
        });
    }

    private static Error NoLinks() => Error.Validation(DeviceProtocolsErrors.NotSupported, "It cannot control other devices directly.");

    // One that sleeps is told when it wakes up: the answer does not wait for that.
    private static async Task<IResult> LaterAsync(Device d, Task<Result> work, Feed feed, string done)
    {
        if (!d.Link.IsAwake && !work.IsCompleted)
        {
            _ = Task.Run(async () =>
            {
                var r = await work;
                feed.Send("device", new { key = d.Key });
                feed.Tell(r.IsSuccess ? "done" : "failed", r.IsSuccess ? done : $"{d.Name}: {r.Error!.Message}");
            });
            return Results.Json(new { ok = true, queued = true, message = $"{d.Name} is told when it wakes up." });
        }
        return await work is { IsFailure: true } bad ? Answers.Of(bad.Error!) : Results.Json(new { ok = true });
    }

    private static async Task UpdateAsync(Task<Result> updating, Device d, Feed feed)
    {
        var r = await updating;
        feed.Send("device", new { key = d.Key });
        feed.Tell(r.IsSuccess ? "done" : "failed", r.IsSuccess ? $"{d.Name} has its new firmware" : $"{d.Name} was not updated. {r.Error!.Message}");
    }

    private static async Task Report(Task<Result> sending, Device d, DeviceSetting setting, Feed feed)
    {
        var r = await sending;
        feed.Send("device", new { key = d.Key });
        feed.Tell(r.IsSuccess ? "done" : "failed", $"{d.Name}: {setting.Label} {(r.IsSuccess ? "was set" : $"was not set. {r.Error!.Message}")}");
    }

    private static JsonNode Protocol(string name, string label, bool available) => new JsonObject { ["name"] = name, ["label"] = label, ["available"] = available };

    /// <summary>What an overview shows of a device.</summary>
    private static JsonObject Tile(Device d)
    {
        var o = DeviceJson.Snapshot(d);
        o["protocol"] = d.Network.Protocol;
        o["ready"] = d.IsReady;
        o["sleeps"] = d.IsSleeping;
        o["product"] = d.Info.FullName;
        o["id"] = d.Info.Id;
        o["category"] = d.Info.Category;
        o["capabilities"] = new JsonArray([.. DeviceJson.Describe(d)["capabilities"]!.AsArray().Select(c => c!.DeepClone())]);
        o["endpoints"] = new JsonObject(d.Capabilities.Select(c => c.Endpoint).Where(e => e > 0).Distinct().Select(e => KeyValuePair.Create($"{e}", (JsonNode?)d.NameOfEndpoint(e))));
        if (d.As<IThermostat>() is { } t) (o["min"], o["max"]) = (t.Min, t.Max);
        if (d.As<ICodeSlots>() is { } codes)
        {
            if (codes.Slots.FirstOrDefault(s => s.IsUsed == false) is { } free) o["freeSlot"] = free.Number;
            if (codes.LastUse is { } use) o["lastUse"] = new JsonObject { ["at"] = use.At, ["slot"] = use.Slot, ["text"] = use.Text, ["typed"] = use.Typed, ["button"] = use.Button };
        }
        if (d.Network is SimulatedNetwork) o["simulated"] = true;
        return o;
    }

    public static IResult With(DeviceProtocolsLibrary home, string network, string address, Func<Device, IResult> then) =>
        home.Devices.FirstOrDefault(d => d.Network.Name.Equals(network, StringComparison.OrdinalIgnoreCase) && d.Address == address) is { } device ? then(device)
            : Answers.Of(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not there."));

    public static async Task<IResult> WithAsync(DeviceProtocolsLibrary home, string network, string address, Func<Device, Task<IResult>> then) =>
        home.Devices.FirstOrDefault(d => d.Network.Name.Equals(network, StringComparison.OrdinalIgnoreCase) && d.Address == address) is { } device ? await then(device)
            : Answers.Of(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not there."));
}
