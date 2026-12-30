using System.Collections;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols.Guides;

namespace CL.DeviceProtocols;

/// <summary>
/// Devices as JSON, for web pages and applications that do not use this library: what each one is, what can be set, what it can do and what it can
/// guide people through. It has no codes, tags or keys.
/// </summary>
public static class DeviceJson
{
    /// <summary>The version of the format. It goes up when something changes that readers must know about.</summary>
    public const int Version = 1;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A node as text that people can read.</summary>
    public static string ToText(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ToJsonString(Readable);
    }

    /// <summary>A device: everything about it except its live values.</summary>
    public static JsonObject Describe(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var info = device.Info;
        var o = Head(device);
        o["protocol"] = device.Network.Protocol;
        Put(o, "id", info.Id);
        Put(o, "manufacturer", info.Manufacturer);
        Put(o, "homepage", info.Vendor?.Homepage);
        o["product"] = info.Name;
        Put(o, "description", info.Description);
        Put(o, "icon", info.Icon);
        Put(o, "category", info.Category);
        Put(o, "productPage", info.Links.ProductPage);
        Put(o, "manual", info.Links.Manual);
        Put(o, "power", info.Power is { } p ? Camel(p) : null);
        Put(o, "source", info.Source?.ToString());
        Put(o, "creator", info.Creator);
        o["status"] = Camel(info.Status);
        Put(o, "firmware", device.Firmware?.ToString());
        o["ready"] = device.IsReady;
        o["sleeps"] = device.IsSleeping;
        if (info.AlsoSoldAs.Count > 0) o["alsoSoldAs"] = new JsonArray([.. info.AlsoSoldAs.Select(x => (JsonNode)x)]);
        if (info.Notes.Count > 0) o["notes"] = new JsonArray([.. info.Notes.Select(x => (JsonNode)x)]);
        var instructions = new JsonObject();
        Put(instructions, "add", info.Instructions.Add);
        Put(instructions, "remove", info.Instructions.Remove);
        Put(instructions, "reset", info.Instructions.Reset);
        Put(instructions, "wakeUp", info.Instructions.WakeUp);
        if (instructions.Count > 0) o["instructions"] = instructions;
        o["capabilities"] = new JsonArray([.. device.Capabilities.SelectMany(Device.NamesOf).Distinct().Select(n => (JsonNode)n)]);
        o["states"] = new JsonArray([.. device.States.Select(s => State(s, false))]);
        var buttons = device.All<IButtons>().SelectMany(b => b.Buttons).DistinctBy(b => b.Number).ToList();
        if (buttons.Count > 0) o["buttons"] = new JsonArray([.. buttons.Select(b => (JsonNode)new JsonObject { ["number"] = b.Number, ["label"] = b.Label })]);
        o["settings"] = new JsonArray([.. device.Settings.Where(s => !s.IsHidden).Select(s => Setting(s, false))]);
        o["functions"] = new JsonArray([.. device.Functions.Select(Function)]);
        var links = device.All<ILinks>();
        if (links.Count > 0) o["links"] = new JsonArray([.. links.Select(Links)]);
        o["guides"] = new JsonArray([.. device.Guides.Select(g => (JsonNode)new JsonObject { ["name"] = g.Name, ["label"] = g.Label.Text })]);
        return o;
    }

    /// <summary>Who an endpoint of a device controls directly, group by group.</summary>
    public static JsonObject Links(ILinks links)
    {
        ArgumentNullException.ThrowIfNull(links);
        return new JsonObject
        {
            ["endpoint"] = links.Endpoint,
            ["groups"] = new JsonArray([.. links.Groups.Select(g => (JsonNode)new JsonObject
            {
                ["id"] = g.Id,
                ["label"] = g.Label,
                ["max"] = g.MaxTargets,
                ["lifeline"] = g.IsLifeline,
                ["targets"] = new JsonArray([.. g.Targets.Select(t =>
                {
                    var target = new JsonObject { ["address"] = t.Address, ["name"] = t.Name };
                    if (t.Device is { } d) target["key"] = d.Key;
                    if (t.Endpoint is { } e) target["endpoint"] = e;
                    return (JsonNode)target;
                })]),
            })]),
        };
    }

    /// <summary>How a device is right now: its states with their values.</summary>
    public static JsonObject Snapshot(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var o = Head(device);
        o["online"] = device.IsOnline;
        if (device.Power is { } power) o["power"] = Camel(power);
        var reading = device.Reading;
        var r = new JsonObject { ["state"] = Camel(reading.State), ["progress"] = Math.Round(reading.Progress, 2) };
        Put(r, "step", reading.Step);
        Put(r, "problem", reading.Problem);
        o["reading"] = r;
        if (device.LastSeen is { } seen) o["lastSeen"] = seen.ToString("O", CultureInfo.InvariantCulture);
        o["states"] = new JsonArray([.. device.States.Select(s => State(s, true))]);
        return o;
    }

    /// <summary>A setting with its value.</summary>
    public static JsonObject Setting(DeviceSetting setting) => Setting(setting, true);

    private static JsonObject Head(Device device)
    {
        var o = new JsonObject { ["key"] = device.Key, ["network"] = device.Network.Name, ["address"] = device.Address, ["name"] = device.Name, ["path"] = device.Path };
        if (device.Object is { } place) o["object"] = place.Id;
        return o;
    }

    private static JsonNode State(DeviceState s, bool live)
    {
        var o = new JsonObject { ["name"] = s.Name, ["label"] = s.Label, ["kind"] = Camel(s.Kind) };
        if (s.Options.Count > 0) o["options"] = Options(s.Options);
        if (s.Endpoint != 0) o["endpoint"] = s.Endpoint;
        Put(o, "unit", s.Unit);
        if (!live) return o;
        o["value"] = Value(s.Value);
        Put(o, "text", s.Text);
        if (s.UpdatedAt is { } at) o["updatedAt"] = at.ToString("O", CultureInfo.InvariantCulture);
        return o;
    }

    private static JsonObject Setting(DeviceSetting s, bool live)
    {
        var o = new JsonObject { ["name"] = s.Name, ["label"] = s.Label };
        Put(o, "description", s.Description);
        o["group"] = new JsonObject { ["key"] = s.Group.Key, ["label"] = s.Group.Label, ["order"] = s.Group.Order };
        Put(o, "purpose", s.Purpose);
        Put(o, "unit", s.Unit);
        if (s.Range is { } r) (o["min"], o["max"]) = (r.Min, r.Max);
        if (s.Default is { } d) o["default"] = d;
        if (s.Options.Count > 0) o["options"] = Options(s.Options);
        foreach (var (name, on) in new[] { ("onlyOptions", s.OnlyOptions), ("readOnly", s.IsReadOnly), ("writeOnly", s.IsWriteOnly), ("advanced", s.IsAdvanced), ("destructive", s.IsDestructive) })
            if (on) o[name] = true;
        if (s.Allowed.Count > 0) o["allowed"] = new JsonArray([.. s.Allowed.Select(a => (JsonNode)new JsonObject { ["from"] = a.From, ["to"] = a.To, ["step"] = a.Step })]);
        if (s.Recommended is { } better) (o["recommended"], o["recommendedReason"]) = (Value(better.Value), better.Reason);
        if (live) o["value"] = Value(s.Value);
        return o;
    }

    private static JsonNode Function(DeviceFunction f)
    {
        var o = new JsonObject { ["name"] = f.Name, ["label"] = f.Label, ["arguments"] = new JsonArray([.. f.Arguments.Select(a => (JsonNode)Argument(a))]) };
        Put(o, "description", f.Description);
        return o;
    }

    /// <summary>An argument of a function, or a field of a guide.</summary>
    internal static JsonObject Argument(FunctionArgument a)
    {
        var o = new JsonObject { ["name"] = a.Name, ["kind"] = Camel(a.Kind), ["label"] = a.Label };
        if (a.IsOptional) o["optional"] = true;
        if (a.IsSecret) o["secret"] = true;
        if (a.IsLong) o["long"] = true;
        Put(o, "description", a.Description);
        if (a.Min is { } min) o["min"] = min;
        if (a.Max is { } max) o["max"] = max;
        Put(o, "unit", a.Unit);
        if (a.Default is { } value) o["default"] = Value(value);
        if (a.Options.Count > 0) o["options"] = Options(a.Options);
        return o;
    }

    private static JsonArray Options(IReadOnlyDictionary<long, string> options) => new([.. options.Select(x => (JsonNode)new JsonObject { ["value"] = x.Key, ["label"] = x.Value })]);

    internal static string Camel(Enum value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static void Put(JsonObject o, string name, string? value) { if (value is not null) o[name] = value; }

    // What a protocol has as a value: numbers of every size, texts, lists.
    private static JsonNode? Value(object? value) => value switch
    {
        null => null,
        bool b => b,
        string s => s,
        Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture),
        float or double or decimal when Convert.ToDouble(value, CultureInfo.InvariantCulture) is var d => double.IsFinite(d) ? d : null,
        byte or sbyte or short or ushort or int or uint or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        IEnumerable list => new JsonArray([.. list.Cast<object?>().Select(Value)]),
        _ => value.ToString(),
    };
}
