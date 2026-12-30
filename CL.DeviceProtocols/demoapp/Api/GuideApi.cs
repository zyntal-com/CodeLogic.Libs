using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Guides;

namespace DeviceProtocols.Demo.Api;

internal sealed record StartBody(string? Network, string? Address, string Guide, JsonElement? Arguments);
internal sealed record ReplyBody(int Step, string Action, JsonElement? Values);

/// <summary>Guides. The page draws the current step and sends what the person did; everything else is in the library.</summary>
internal static class GuideApi
{
    public static JsonObject Describe(GuideRun run, GuideStep step)
    {
        var o = new JsonObject { ["id"] = run.Id, ["guide"] = run.Guide.Name, ["label"] = run.Guide.Label.Text, ["subject"] = run.Subject, ["step"] = step.ToJson() };
        if (step.Data is Device { IsLinked: true } d) o["device"] = d.Key;
        if (step.Data is Network n) (o["network"], o["protocol"]) = (n.Name, n.Protocol);
        return o;
    }

    public static void MapGuides(this WebApplication app, DeviceProtocolsLibrary home, Feed feed)
    {
        app.MapGet("/api/guides", () => new JsonArray([.. home.GuideRuns.Active.Select(r => (JsonNode)Describe(r, r.Step))]));
        app.MapGet("/api/guides/{id}", (string id) => home.GuideRuns.Get(id) is { } run ? Results.Json(Describe(run, run.Step)) : Results.NotFound());
        app.MapPost("/api/guides", (StartBody body) =>
        {
            var given = DeviceArguments.FromJson(body.Arguments);
            if (body.Network is null) return Started(home.Guides.Start(body.Guide, given));
            var network = home.Network(body.Network);
            if (network.IsFailure) return Answers.Of(network.Error!);
            if (body.Address is null) return Started(network.Value!.Guides.Start(body.Guide, given));
            return HomeApi.With(home, body.Network, body.Address, d => Started(d.Guides.Start(body.Guide, given)));
        });
        app.MapPost("/api/guides/{id}/reply", (string id, ReplyBody body) =>
        {
            if (home.GuideRuns.Get(id) is not { } run) return Results.NotFound();
            if (!Enum.TryParse<GuideAction>(body.Action, true, out var action)) return Results.BadRequest();
            return Answers.Of(run.Reply(action, DeviceArguments.FromJson(body.Values), body.Step));
        });

        static IResult Started(Result<GuideRun> r) => r.IsFailure ? Answers.Of(r.Error!) : Results.Json(Describe(r.Value!, r.Value!.Step));
    }
}
