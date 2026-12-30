using CL.DeviceProtocols;
using DeviceProtocols.Demo.Rules;

namespace DeviceProtocols.Demo.Api;

internal static class RuleApi
{
    public static void MapRules(this WebApplication app, DeviceProtocolsLibrary home, RuleEngine engine, RuleStore store)
    {
        app.MapGet("/api/rules", () => Results.Json(engine.Rules.Select(r => new { rule = r, problems = engine.Validate(r), last = Copy(engine.History.FirstOrDefault(h => h.RuleId == r.Id)) }), RuleStore.Json));
        app.MapGet("/api/rules/history", () => Results.Json(engine.History.Select(Copy), RuleStore.Json));
        app.MapPost("/api/rules/validate", (Rule rule) => Results.Json(engine.Validate(rule), RuleStore.Json));
        app.MapPost("/api/rules/check", (RuleCondition condition) => Results.Json(engine.Check(condition), RuleStore.Json));
        app.MapPost("/api/rules", async (Rule rule) =>
        {
            var problems = engine.Validate(rule);
            if (problems.Any(p => p.IsError)) return Results.Json(new { message = "Some parts are not complete yet.", problems }, RuleStore.Json, statusCode: 422);
            var saved = rule.Id.Length > 0 ? rule : rule with { Id = Guid.NewGuid().ToString("N")[..12] };
            await store.ChangeAsync(all =>
            {
                var i = all.FindIndex(r => r.Id == saved.Id);
                if (i < 0) all.Add(saved);
                else all[i] = saved;
                return all;
            });
            return Results.Json(new { id = saved.Id, problems }, RuleStore.Json);
        });
        app.MapPost("/api/rules/{id}/enabled/{on:bool}", async (string id, bool on) =>
        {
            await store.ChangeAsync(all => [.. all.Select(r => r.Id == id ? r with { Enabled = on } : r)]);
            return Results.Json(new { ok = true });
        });
        app.MapDelete("/api/rules/{id}", async (string id) =>
        {
            await store.ChangeAsync(all => [.. all.Where(r => r.Id != id)]);
            return Results.Json(new { ok = true });
        });
        // By hand: with the question, or one side of it. Also for a rule that is not saved yet.
        app.MapPost("/api/rules/run", (Rule rule, string? branch) =>
            engine.Validate(rule).Any(p => p.IsError) ? Results.Json(new { message = "Some parts are not complete yet." }, statusCode: 422)
                : Results.Json(Copy(engine.RunNow(rule, branch is "then" or "else" ? branch : null)), RuleStore.Json));
        app.MapPost("/api/rules/{id}/stop", (string id) => Results.Json(new { ok = engine.Stop(id) }));
    }

    // It may still run: a picture of it as it is now.
    private static object? Copy(RuleRun? r)
    {
        if (r is null) return null;
        lock (r.Steps) return new { r.RuleId, r.Name, r.At, r.Reason, r.Branch, r.Status, steps = r.Steps.ToArray() };
    }
}
