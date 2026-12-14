using System.Globalization;
using System.Text.Json;
using CL.ZWave.Cc;
using CL.ZWave.Core;

namespace CL.ZWave.Devices.Files;

/// <summary>A problem in a device file.</summary>
/// <param name="Source">The file (resource name or path).</param>
/// <param name="Path">JSON path of the field, e.g. <c>$.parameters[2].size</c>.</param>
/// <param name="Message">What is wrong.</param>
public sealed record DeviceFileError(string Source, string Path, string Message)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Source} {Path}: {Message}";
}

/// <summary>
/// Reads and validates <c>&lt;device&gt;.json</c> and <c>&lt;device&gt;.app.json</c> files. Comments and trailing
/// commas are allowed; IDs may be written as hex strings ("0x0097") or numbers. Every problem is reported with its
/// JSON path; a file with errors is not returned.
/// </summary>
public static class DeviceFileReader
{
    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Reads a device file.</summary>
    /// <param name="json">The content.</param>
    /// <param name="source">Name for messages.</param>
    /// <param name="errors">Receives the problems.</param>
    /// <returns>The file, or null when it has errors.</returns>
    public static DeviceFile? ReadDevice(string json, string source, List<DeviceFileError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var r = new Reader(source, errors);
        using var doc = r.Parse(json);
        if (doc is null) return null;
        var before = errors.Count;
        var root = doc.RootElement;
        if (!r.IsObject(root, "$")) return null;
        r.KnownFields(root, "$", "$schema", "id", "manufacturer", "name", "description", "credits", "notes", "match", "interview",
            "associations", "parameters", "values", "queryOnWakeup", "poll", "compat", "features");

        var id = r.RequiredString(root, "$", "id");
        if (id is not null && !IdPattern(id)) r.Error("$.id", "The ID must be '<manufacturer-folder>/<name>' in lower case letters, digits and '-'.");
        var file = new DeviceFile
        {
            Id = id ?? "",
            Manufacturer = r.RequiredString(root, "$", "manufacturer") ?? "",
            Name = r.RequiredString(root, "$", "name") ?? "",
            Description = r.OptionalString(root, "$", "description"),
            Credits = r.OptionalString(root, "$", "credits"),
            Notes = r.Array<string>(root, "$", "notes", required: false, (rr, x, p) => rr.StringItem(x, p)),
            Match = r.Array(root, "$", "match", required: true, ReadMatch),
            Interview = root.TryGetProperty("interview", out var iv) ? ReadInterview(r, iv, "$.interview") : new(),
            Associations = r.Array(root, "$", "associations", required: false, ReadAssociation),
            Parameters = r.Array(root, "$", "parameters", required: false, ReadParameter),
            Values = r.Array(root, "$", "values", required: false, ReadValueOverride),
            QueryOnWakeup = r.Array<ValueId>(root, "$", "queryOnWakeup", required: false, (rr, e, p) => rr.ValueRef(e, p) ?? default),
            Poll = r.Array(root, "$", "poll", required: false, ReadPoll),
            Compat = root.TryGetProperty("compat", out var cp) ? ReadCompat(r, cp, "$.compat") : Compat.DeviceCompat.None,
            Features = r.Array(root, "$", "features", required: false, ReadFeature),
            Source = source,
        };
        if (file.Match.Count == 0 && root.TryGetProperty("match", out _)) r.Error("$.match", "At least one product is needed.");
        for (var i = 0; i < file.Parameters.Count; i++)
        {
            var p = file.Parameters[i];
            if (file.Parameters.Take(i).Any(q => q.Number == p.Number && q.BitMask == p.BitMask && Overlaps(p, q)))
                r.Error($"$.parameters[{i}]", $"Parameter {p.Number}{(p.BitMask is { } m ? $"[0x{m:x}]" : "")} is already defined for these firmware versions.");
        }
        Unique(r, file.Associations.Select((a, i) => ((object)a.Group, $"$.associations[{i}]")), "association group");
        Unique(r, file.Features.Select((f, i) => ((object)f.Id, $"$.features[{i}].id")), "feature ID");
        return errors.Count == before ? file : null;
    }

    /// <summary>Reads an app file.</summary>
    /// <param name="json">The content.</param>
    /// <param name="source">Name for messages.</param>
    /// <param name="errors">Receives the problems.</param>
    /// <returns>The file, or null when it has errors.</returns>
    public static DeviceAppFile? ReadApp(string json, string source, List<DeviceFileError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var r = new Reader(source, errors);
        using var doc = r.Parse(json);
        if (doc is null) return null;
        var before = errors.Count;
        var root = doc.RootElement;
        if (!r.IsObject(root, "$")) return null;
        r.KnownFields(root, "$", "$schema", "device", "icon", "category", "views");
        var file = new DeviceAppFile
        {
            Device = r.RequiredString(root, "$", "device") ?? "",
            Icon = r.OptionalString(root, "$", "icon"),
            Category = r.OptionalString(root, "$", "category"),
            Views = r.Array(root, "$", "views", required: true, ReadView),
            Source = source,
        };
        if (file.Views.Count == 0 && root.TryGetProperty("views", out _)) r.Error("$.views", "At least one view is needed.");
        Unique(r, file.Views.Select((v, i) => ((object)v.Id, $"$.views[{i}].id")), "view ID");
        return errors.Count == before ? file : null;
    }

    /// <summary>Whether an ID has the form <c>folder/name</c> (lower case letters, digits, '-').</summary>
    public static bool IdPattern(string id)
    {
        var parts = id.Split('/');
        return parts.Length == 2 && parts.All(p => p.Length > 0 && p.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'));
    }

    private static bool Overlaps(DeviceParameter a, DeviceParameter b) =>
        (a.FirmwareMin is null || b.FirmwareMax is null || a.FirmwareMin <= b.FirmwareMax)
        && (b.FirmwareMin is null || a.FirmwareMax is null || b.FirmwareMin <= a.FirmwareMax);

    private static void Unique(Reader r, IEnumerable<(object Key, string Path)> items, string what)
    {
        var seen = new HashSet<object>();
        foreach (var (key, path) in items)
        {
            if (!seen.Add(key)) r.Error(path, $"Duplicate {what}.");
        }
    }

    // ── Device file sections ───────────────────────────────────────────────

    private static DeviceFileMatch? ReadMatch(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        r.KnownFields(e, path, "manufacturerId", "productType", "productId", "firmware");
        var manufacturer = r.RequiredUShort(e, path, "manufacturerId");
        var type = r.OptionalUShort(e, path, "productType");
        var product = r.OptionalUShort(e, path, "productId");
        Version? min = null, max = null;
        if (e.TryGetProperty("firmware", out var fw) && r.IsObject(fw, path + ".firmware"))
        {
            r.KnownFields(fw, path + ".firmware", "min", "max");
            min = r.OptionalVersion(fw, path + ".firmware", "min");
            max = r.OptionalVersion(fw, path + ".firmware", "max");
            if (min is not null && max is not null && min > max) r.Error(path + ".firmware", "min is above max.");
        }
        return manufacturer is null ? null : new DeviceFileMatch(manufacturer.Value, type, product, min, max);
    }

    private static DeviceInterviewOptions ReadInterview(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return new();
        r.KnownFields(e, path, "skip", "userCodes", "readParameters");
        UserCodeAction? userCodes = null;
        if (r.OptionalString(e, path, "userCodes") is { } uc)
        {
            if (Enum.TryParse<UserCodeAction>(uc, ignoreCase: true, out var a) && !int.TryParse(uc, out _)) userCodes = a;
            else r.Error(path + ".userCodes", "Use \"leave\", \"query\" or \"clear\".");
        }
        return new DeviceInterviewOptions
        {
            Skip = r.Array<CommandClasses>(e, path, "skip", required: false, (rr, x, p) => rr.CommandClass(x, p) ?? default),
            UserCodes = userCodes,
            ReadParameters = r.OptionalBool(e, path, "readParameters") ?? true,
        };
    }

    private static Compat.DeviceCompat ReadCompat(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return Compat.DeviceCompat.None;
        r.KnownFields(e, path, "basicSet", "floatEncoding", "supervision");
        Compat.BasicSetMapping? basicSet = null;
        if (r.OptionalString(e, path, "basicSet") is { } bs)
        {
            if (Enum.TryParse<Compat.BasicSetMapping>(bs, ignoreCase: true, out var m) && !int.TryParse(bs, out _)) basicSet = m;
            else r.Error(path + ".basicSet", "Use \"report\", \"binarySensor\" or \"event\".");
        }
        Compat.FloatEncoding? encoding = null;
        if (e.TryGetProperty("floatEncoding", out var fe) && r.IsObject(fe, path + ".floatEncoding"))
        {
            var fp = path + ".floatEncoding";
            r.KnownFields(fe, fp, "precision", "size");
            var precision = r.OptionalLong(fe, fp, "precision");
            var size = r.OptionalLong(fe, fp, "size");
            if (precision is < 0 or > 7) r.Error(fp + ".precision", "The precision must be 0 to 7.");
            if (size is not (null or 1 or 2 or 4)) r.Error(fp + ".size", "The size must be 1, 2 or 4.");
            if (precision is null && size is null) r.Error(fp, "Give a precision, a size or both.");
            encoding = new Compat.FloatEncoding((int?)precision, (int?)size);
        }
        return new Compat.DeviceCompat
        {
            BasicSet = basicSet,
            FloatEncoding = encoding,
            Supervision = r.OptionalBool(e, path, "supervision") ?? true,
        };
    }

    private static DevicePoll? ReadPoll(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        r.KnownFields(e, path, "value", "seconds");
        var seconds = r.RequiredLong(e, path, "seconds");
        if (seconds is < DevicePoll.MinSeconds or > 86400) r.Error(path + ".seconds", $"The interval must be {DevicePoll.MinSeconds} to 86400 seconds.");
        if (!e.TryGetProperty("value", out var ve))
        {
            r.Error(path + ".value", "Required.");
            return null;
        }
        var id = r.ValueRef(ve, path + ".value");
        return id is null || seconds is null ? null : new DevicePoll(id.Value, (int)seconds);
    }

    private static DeviceAssociation? ReadAssociation(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        r.KnownFields(e, path, "group", "label", "maxNodes", "lifeline");
        var group = r.RequiredLong(e, path, "group");
        if (group is < 1 or > 255) r.Error(path + ".group", "The group must be 1 to 255.");
        var label = r.RequiredString(e, path, "label");
        var maxNodes = r.OptionalLong(e, path, "maxNodes");
        return group is null || label is null ? null : new DeviceAssociation((int)group, label, (int?)maxNodes, r.OptionalBool(e, path, "lifeline") ?? false);
    }

    private static DeviceParameter? ReadParameter(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        r.KnownFields(e, path, "number", "bitMask", "label", "description", "size", "min", "max", "default", "unit", "unsigned",
            "readOnly", "writeOnly", "advanced", "allowManualEntry", "options", "firmware", "recommended");
        var number = r.RequiredLong(e, path, "number");
        if (number is < 1 or > 65535) r.Error(path + ".number", "The parameter number must be 1 to 65535.");
        var size = r.OptionalLong(e, path, "size") ?? 1;
        if (size is < 1 or > 4) r.Error(path + ".size", "The size must be 1 to 4 bytes.");
        Version? fwMin = null, fwMax = null;
        if (e.TryGetProperty("firmware", out var fw) && r.IsObject(fw, path + ".firmware"))
        {
            r.KnownFields(fw, path + ".firmware", "min", "max");
            fwMin = r.OptionalVersion(fw, path + ".firmware", "min");
            fwMax = r.OptionalVersion(fw, path + ".firmware", "max");
            if (fwMin is not null && fwMax is not null && fwMin > fwMax) r.Error(path + ".firmware", "min is above max.");
        }
        var p = new DeviceParameter
        {
            Number = (int)(number ?? 0),
            BitMask = r.OptionalLong(e, path, "bitMask"),
            Label = r.RequiredString(e, path, "label") ?? "",
            Description = r.OptionalString(e, path, "description"),
            Size = (int)size,
            Min = r.OptionalLong(e, path, "min"),
            Max = r.OptionalLong(e, path, "max"),
            Default = r.OptionalLong(e, path, "default"),
            Unit = r.OptionalString(e, path, "unit"),
            Unsigned = r.OptionalBool(e, path, "unsigned") ?? false,
            ReadOnly = r.OptionalBool(e, path, "readOnly") ?? false,
            WriteOnly = r.OptionalBool(e, path, "writeOnly") ?? false,
            Advanced = r.OptionalBool(e, path, "advanced") ?? false,
            AllowManualEntry = r.OptionalBool(e, path, "allowManualEntry") ?? true,
            FirmwareMin = fwMin,
            FirmwareMax = fwMax,
            Options = r.Array(e, path, "options", required: false, (rr, o, op) =>
            {
                if (!rr.IsObject(o, op)) return null;
                rr.KnownFields(o, op, "value", "label");
                var v = rr.RequiredLong(o, op, "value");
                var l = rr.RequiredString(o, op, "label");
                return v is null || l is null ? null : new ParameterOption(v.Value, l);
            }),
            Recommended = ReadRecommendation(r, e, path),
        };
        if (p.Min is { } min && p.Max is { } max && min > max) r.Error(path, "min is above max.");
        if (p.ReadOnly && p.WriteOnly) r.Error(path, "A parameter cannot be both readOnly and writeOnly.");
        if (!p.AllowManualEntry && p.Options.Count == 0) r.Error(path + ".allowManualEntry", "Without manual entry, options are needed.");
        if (size is >= 1 and <= 4)
        {
            var (lo, hi) = Range((int)size, p.Unsigned);
            foreach (var (name, value) in new[] { ("min", p.Min), ("max", p.Max), ("default", p.Default) })
            {
                if (value is { } v && (v < lo || v > hi)) r.Error($"{path}.{name}", $"{v} does not fit {size} byte(s) {(p.Unsigned ? "unsigned" : "signed")}.");
            }
        }
        if (p.Recommended is { } rec)
        {
            var rp = path + ".recommended.value";
            if (rec.Value.ValueKind != JsonValueKind.Number || !rec.Value.TryGetInt64(out var v)) r.Error(rp, "A parameter's recommended value is a whole number.");
            else if (p.ReadOnly) r.Error(path + ".recommended", "A read-only parameter cannot have a recommended value.");
            else if (p.Min is { } lo2 && v < lo2 || p.Max is { } hi2 && v > hi2) r.Error(rp, $"{v} is outside min/max.");
            else if (p.BitMask is { } mask && mask > 0 && (v < 0 || v > mask >> System.Numerics.BitOperations.TrailingZeroCount(mask))) r.Error(rp, $"{v} does not fit the bit mask.");
            else if (!p.AllowManualEntry && p.Options.All(o => o.Value != v)) r.Error(rp, $"{v} is not one of the options.");
        }
        return p;
    }

    private static Recommendation? ReadRecommendation(Reader r, JsonElement e, string path)
    {
        if (!e.TryGetProperty("recommended", out var re)) return null;
        var rp = path + ".recommended";
        if (!r.IsObject(re, rp)) return null;
        r.KnownFields(re, rp, "value", "reason");
        var reason = r.RequiredString(re, rp, "reason");
        if (!re.TryGetProperty("value", out var value))
        {
            r.Error(rp + ".value", "Required.");
            return null;
        }
        return reason is null ? null : new Recommendation(value.Clone(), reason);
    }

    /// <summary>The value range of a parameter size.</summary>
    public static (long Min, long Max) Range(int size, bool unsigned) => unsigned
        ? (0, (1L << (8 * size)) - 1)
        : (-(1L << (8 * size - 1)), (1L << (8 * size - 1)) - 1);

    private static DeviceValueOverride? ReadValueOverride(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        r.KnownFields(e, path, "value", "metadata", "preset", "recommended");
        if (!e.TryGetProperty("value", out var ve))
        {
            r.Error(path + ".value", "Required.");
            return null;
        }
        var id = r.ValueRef(ve, path + ".value");
        ValueMetadataOverride? metadata = null;
        if (e.TryGetProperty("metadata", out var me) && r.IsObject(me, path + ".metadata"))
        {
            var mp = path + ".metadata";
            r.KnownFields(me, mp, "label", "description", "min", "max", "unit", "writeable", "states");
            Dictionary<long, string>? states = null;
            if (me.TryGetProperty("states", out var se) && r.IsObject(se, mp + ".states"))
            {
                states = [];
                foreach (var s in se.EnumerateObject())
                {
                    if (!long.TryParse(s.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var k) || s.Value.ValueKind != JsonValueKind.String)
                        r.Error($"{mp}.states.{s.Name}", "States map numbers (as keys) to labels.");
                    else states[k] = s.Value.GetString()!;
                }
            }
            metadata = new ValueMetadataOverride
            {
                Label = r.OptionalString(me, mp, "label"),
                Description = r.OptionalString(me, mp, "description"),
                Min = r.OptionalDouble(me, mp, "min"),
                Max = r.OptionalDouble(me, mp, "max"),
                Unit = r.OptionalString(me, mp, "unit"),
                Writeable = r.OptionalBool(me, mp, "writeable"),
                States = states,
            };
        }
        JsonElement? preset = e.TryGetProperty("preset", out var pe) ? pe.Clone() : null;
        var recommended = ReadRecommendation(r, e, path);
        if (metadata is null && preset is null && recommended is null) r.Error(path, "Give metadata, a preset or a recommended value.");
        return id is null ? null : new DeviceValueOverride(id.Value, metadata, preset, recommended);
    }

    private static DeviceFeatureConfig? ReadFeature(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        var type = r.RequiredString(e, path, "type");
        var id = r.RequiredString(e, path, "id");
        if (type is null || id is null) return null;
        if (!Features.FeatureRegistry.TryGet(type, out var featureType))
        {
            r.Error(path + ".type", $"Unknown feature type '{type}'. Known: {string.Join(", ", Features.FeatureRegistry.Names)}.");
            return null;
        }
        var settings = e.Clone();
        foreach (var message in featureType.Validate(settings))
            r.Error(path + (message.Field is null ? "" : "." + message.Field), message.Message);
        return new DeviceFeatureConfig(type, id, settings);
    }

    // ── App file sections ──────────────────────────────────────────────────

    private static ViewDefinition? ReadView(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        r.KnownFields(e, path, "id", "title", "widgets");
        var id = r.RequiredString(e, path, "id");
        var title = r.RequiredString(e, path, "title");
        var widgets = r.Array(e, path, "widgets", required: true, ReadWidget);
        return id is null || title is null ? null : new ViewDefinition(id, title, widgets);
    }

    private static WidgetDefinition? ReadWidget(Reader r, JsonElement e, string path)
    {
        if (!r.IsObject(e, path)) return null;
        r.KnownFields(e, path, "type", "label", "value", "target", "bindings", "parameter", "feature", "actions", "on", "press", "text", "unit", "widgets");
        var typeName = r.RequiredString(e, path, "type");
        if (typeName is null) return null;
        if (!Enum.TryParse<WidgetType>(typeName, ignoreCase: true, out var type) || int.TryParse(typeName, out _))
        {
            r.Error(path + ".type", $"Unknown widget type '{typeName}'. Known: {string.Join(", ", Enum.GetNames<WidgetType>().Select(Camel))}.");
            return null;
        }
        var bindings = new Dictionary<string, ValueId>();
        if (e.TryGetProperty("bindings", out var be) && r.IsObject(be, path + ".bindings"))
        {
            foreach (var b in be.EnumerateObject())
            {
                if (r.ValueRef(b.Value, $"{path}.bindings.{b.Name}") is { } v) bindings[b.Name] = v;
            }
        }
        var w = new WidgetDefinition
        {
            Type = type,
            Label = r.OptionalString(e, path, "label"),
            Value = e.TryGetProperty("value", out var ve) ? r.ValueRef(ve, path + ".value") : null,
            Target = e.TryGetProperty("target", out var te) ? r.ValueRef(te, path + ".target") : null,
            Bindings = bindings,
            Parameter = (int?)r.OptionalLong(e, path, "parameter"),
            Feature = r.OptionalString(e, path, "feature"),
            Actions = r.Array<string>(e, path, "actions", required: false, (rr, x, p) => rr.StringItem(x, p)),
            On = r.Array<long>(e, path, "on", required: false, (rr, x, p) => rr.LongItem(x, p) ?? 0),
            Press = e.TryGetProperty("press", out var pe) ? pe.Clone() : null,
            Text = r.OptionalString(e, path, "text"),
            Unit = r.OptionalString(e, path, "unit"),
            Widgets = r.Array(e, path, "widgets", required: false, ReadWidget),
        };
        switch (type)
        {
            case WidgetType.Parameter when w.Parameter is null:
                r.Error(path + ".parameter", "A parameter widget needs the parameter number.");
                break;
            case WidgetType.CredentialSlots when w.Feature is null:
                r.Error(path + ".feature", "A credentialSlots widget needs the feature ID.");
                break;
            case WidgetType.Sensor or WidgetType.Meter or WidgetType.Select or WidgetType.Event when w.Value is null:
                r.Error(path + ".value", $"A {Camel(type.ToString())} widget needs a value.");
                break;
            case WidgetType.Button when w.Feature is null && (w.Target ?? w.Value) is null:
                r.Error(path, "A button needs a target value (with press) or a feature action.");
                break;
            case WidgetType.Section when w.Widgets.Count == 0:
                r.Error(path + ".widgets", "A section needs widgets.");
                break;
            case WidgetType.Info when w.Text is null && w.Value is null:
                r.Error(path, "An info widget needs text or a value.");
                break;
        }
        return w;
    }

    internal static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    // ── JSON helpers with error reporting ──────────────────────────────────

    private delegate T? ItemReader<T>(Reader r, JsonElement e, string path);

    private sealed class Reader(string source, List<DeviceFileError> errors)
    {
        public void Error(string path, string message) => errors.Add(new DeviceFileError(source, path, message));

        public JsonDocument? Parse(string json)
        {
            try
            {
                return JsonDocument.Parse(json, Options);
            }
            catch (JsonException ex)
            {
                Error($"line {ex.LineNumber + 1}", $"Not valid JSON: {ex.Message}");
                return null;
            }
        }

        public bool IsObject(JsonElement e, string path)
        {
            if (e.ValueKind == JsonValueKind.Object) return true;
            Error(path, "Expected an object.");
            return false;
        }

        public void KnownFields(JsonElement e, string path, params string[] known)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (!known.Contains(p.Name, StringComparer.Ordinal)) Error($"{path}.{p.Name}", $"Unknown field. Known: {string.Join(", ", known.Where(k => k != "$schema"))}.");
            }
        }

        public string? RequiredString(JsonElement e, string path, string name)
        {
            if (!e.TryGetProperty(name, out var v))
            {
                Error($"{path}.{name}", "Required.");
                return null;
            }
            return StringItem(v, $"{path}.{name}");
        }

        public string? OptionalString(JsonElement e, string path, string name) =>
            e.TryGetProperty(name, out var v) ? StringItem(v, $"{path}.{name}") : null;

        public string? StringItem(JsonElement v, string path)
        {
            if (v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s) return s;
            Error(path, "Expected a non-empty string.");
            return null;
        }

        public bool? OptionalBool(JsonElement e, string path, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind is JsonValueKind.True or JsonValueKind.False) return v.GetBoolean();
            Error($"{path}.{name}", "Expected true or false.");
            return null;
        }

        public long? RequiredLong(JsonElement e, string path, string name)
        {
            if (e.TryGetProperty(name, out var v)) return LongItem(v, $"{path}.{name}");
            Error($"{path}.{name}", "Required.");
            return null;
        }

        public long? OptionalLong(JsonElement e, string path, string name) =>
            e.TryGetProperty(name, out var v) ? LongItem(v, $"{path}.{name}") : null;

        public long? LongItem(JsonElement v, string path)
        {
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
            if (v.ValueKind == JsonValueKind.String && TryHex(v.GetString()!, out var h)) return h;
            Error(path, "Expected a whole number (or a hex string like \"0x1F\").");
            return null;
        }

        public double? OptionalDouble(JsonElement e, string path, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            Error($"{path}.{name}", "Expected a number.");
            return null;
        }

        public ushort? RequiredUShort(JsonElement e, string path, string name)
        {
            var v = RequiredLong(e, path, name);
            return CheckUShort(v, $"{path}.{name}");
        }

        public ushort? OptionalUShort(JsonElement e, string path, string name) => CheckUShort(OptionalLong(e, path, name), $"{path}.{name}");

        private ushort? CheckUShort(long? v, string path)
        {
            if (v is null) return null;
            if (v is >= 0 and <= 0xFFFF) return (ushort)v;
            Error(path, "Expected 0x0000 to 0xFFFF.");
            return null;
        }

        public Version? OptionalVersion(JsonElement e, string path, string name)
        {
            if (OptionalString(e, path, name) is not { } s) return null;
            if (Version.TryParse(s, out var v)) return v;
            Error($"{path}.{name}", "Expected a version like \"1.2\".");
            return null;
        }

        public CommandClasses? CommandClass(JsonElement v, string path)
        {
            if (v.ValueKind == JsonValueKind.String && ParseCc(v.GetString()!) is { } cc) return cc;
            Error(path, "Expected a command class name (e.g. \"ThermostatSetpoint\") or ID (\"0x43\").");
            return null;
        }

        public ValueId? ValueRef(JsonElement e, string path)
        {
            if (!IsObject(e, path)) return null;
            KnownFields(e, path, "cc", "endpoint", "property", "key");
            CommandClasses? cc = e.TryGetProperty("cc", out var ce) ? CommandClass(ce, path + ".cc") : null;
            if (!e.TryGetProperty("cc", out _)) Error(path + ".cc", "Required.");
            var endpoint = OptionalLong(e, path, "endpoint") ?? 0;
            if (endpoint is < 0 or > 127) Error(path + ".endpoint", "The endpoint must be 0 to 127.");
            var property = RequiredString(e, path, "property");
            string? key = null;
            if (e.TryGetProperty("key", out var ke))
            {
                key = ke.ValueKind switch
                {
                    JsonValueKind.String => ke.GetString(),
                    JsonValueKind.Number when ke.TryGetInt64(out var n) => n.ToString(CultureInfo.InvariantCulture),
                    _ => null,
                };
                if (key is null) Error(path + ".key", "Expected a string or a whole number.");
            }
            return cc is null || property is null ? null : new ValueId(cc.Value, (byte)endpoint, property, key);
        }

        public IReadOnlyList<T> Array<T>(JsonElement e, string path, string name, bool required, ItemReader<T> read)
        {
            if (!e.TryGetProperty(name, out var a))
            {
                if (required) Error($"{path}.{name}", "Required.");
                return [];
            }
            if (a.ValueKind != JsonValueKind.Array)
            {
                Error($"{path}.{name}", "Expected an array.");
                return [];
            }
            var list = new List<T>();
            var i = 0;
            foreach (var item in a.EnumerateArray())
            {
                if (read(this, item, $"{path}.{name}[{i}]") is { } v) list.Add(v);
                i++;
            }
            return list;
        }
    }

    /// <summary>Parses a command class name ("UserCode", "User Code") or ID ("0x63").</summary>
    public static CommandClasses? ParseCc(string text)
    {
        if (TryHex(text, out var id) && Enum.IsDefined(typeof(CommandClasses), (ushort)id)) return (CommandClasses)(ushort)id;
        var name = text.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        return Enum.TryParse<CommandClasses>(name, ignoreCase: true, out var cc) && !char.IsDigit(name[0]) ? cc : null;
    }

    private static bool TryHex(string s, out long value)
    {
        value = 0;
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
