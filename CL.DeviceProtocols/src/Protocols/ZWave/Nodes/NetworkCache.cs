using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nodes;

/// <summary>
/// Saves and restores what the interview learned about the nodes, so a restart does not re-interview the network:
/// protocol info, device class, CCs per endpoint (versions, secure flags), granted security classes, interview stage and
/// values of simple types.
/// </summary>
/// <remarks>
/// zwave-js <c>driver/NetworkCache.ts</c> (the <c>&lt;homeId&gt;.jsonl</c> file), as one JSON document per network written
/// with <see cref="JsonNode"/> so it stays trimming-safe. Values of types that cannot be restored exactly (records,
/// enums other than <see cref="CommandClasses"/>) are not cached; the next refresh fills them in again.
/// </remarks>
public static class NetworkCache
{
    private const int FormatVersion = 1;

    /// <summary>The file name for a network.</summary>
    public static string FileName(uint homeId) => $"zwave-{homeId:x8}.json";

    /// <summary>Writes the nodes to a JSON string.</summary>
    /// <param name="homeId">The network.</param>
    /// <param name="nodes">The nodes.</param>
    /// <param name="controllerAssociations">The controller's own lifeline group.</param>
    public static string Serialize(uint homeId, IEnumerable<ZWaveNode> nodes, IEnumerable<ControllerAssociation>? controllerAssociations = null)
    {
        var root = new JsonObject
        {
            ["format"] = FormatVersion,
            ["homeId"] = homeId.ToString("x8", CultureInfo.InvariantCulture),
            ["nodes"] = new JsonArray([.. nodes.OrderBy(n => n.Id).Select(SerializeNode)]),
        };
        if (controllerAssociations?.ToList() is { Count: > 0 } associations)
            root["controllerAssociations"] = new JsonArray([.. associations.Select(a => (JsonNode)(a.Endpoint is { } e ? new JsonArray(a.NodeId, e) : new JsonArray(a.NodeId)))]);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Reads nodes from a JSON string written by <see cref="Serialize"/>.</summary>
    public static Result<IReadOnlyList<ZWaveNode>> Deserialize(string json, uint expectedHomeId)
    {
        var all = DeserializeAll(json, expectedHomeId);
        return all.IsFailure ? all.Error! : Result<IReadOnlyList<ZWaveNode>>.Success(all.Value!.Nodes);
    }

    /// <summary>What a cache file holds.</summary>
    /// <param name="Nodes">The nodes.</param>
    /// <param name="ControllerAssociations">The controller's own lifeline group.</param>
    internal sealed record Content(IReadOnlyList<ZWaveNode> Nodes, IReadOnlyList<ControllerAssociation> ControllerAssociations);

    private static Result<Content> DeserializeAll(string json, uint expectedHomeId)
    {
        try
        {
            var root = JsonNode.Parse(json)?.AsObject();
            if (root is null) return Error.Validation(DeviceProtocolsErrors.FileInvalid, "The network cache is empty.");
            if ((int?)root["format"] != FormatVersion) return Error.Validation(DeviceProtocolsErrors.FileInvalid, "Unknown network cache format.");
            if (!string.Equals((string?)root["homeId"], expectedHomeId.ToString("x8", CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return Error.Validation(DeviceProtocolsErrors.FileInvalid, "The network cache belongs to another network.");
            var nodes = new List<ZWaveNode>();
            foreach (var n in root["nodes"]?.AsArray() ?? []) if (n is JsonObject o) nodes.Add(DeserializeNode(o));
            var associations = (root["controllerAssociations"]?.AsArray() ?? []).OfType<JsonArray>()
                .Select(a => new ControllerAssociation((byte)a[0]!, a.Count > 1 ? (byte)a[1]! : null)).ToList();
            return new Content(nodes, associations);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException or NullReferenceException or KeyNotFoundException or InvalidCastException)
        {
            return Error.Validation(DeviceProtocolsErrors.FileInvalid, $"The network cache could not be read: {ex.Message}");
        }
    }

    /// <summary>Saves the cache file atomically (write to a temp file, then replace).</summary>
    public static Task<Result> SaveAsync(string path, uint homeId, IEnumerable<ZWaveNode> nodes, CancellationToken cancellationToken = default) =>
        SaveAsync(path, homeId, nodes, null, cancellationToken);

    /// <summary>The same, with the controller's own lifeline group.</summary>
    internal static async Task<Result> SaveAsync(string path, uint homeId, IEnumerable<ZWaveNode> nodes, IEnumerable<ControllerAssociation>? controllerAssociations,
        CancellationToken cancellationToken)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, Serialize(homeId, nodes, controllerAssociations), cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.FileInvalid, $"The network cache could not be written: {ex.Message}");
        }
    }

    /// <summary>Loads the cache file; a missing file gives an empty list.</summary>
    public static async Task<Result<IReadOnlyList<ZWaveNode>>> LoadAsync(string path, uint homeId, CancellationToken cancellationToken = default)
    {
        var all = await LoadAllAsync(path, homeId, cancellationToken).ConfigureAwait(false);
        return all.IsFailure ? all.Error! : Result<IReadOnlyList<ZWaveNode>>.Success(all.Value!.Nodes);
    }

    /// <summary>The same, with the controller's own lifeline group.</summary>
    internal static async Task<Result<Content>> LoadAllAsync(string path, uint homeId, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return new Content([], []);
        try
        {
            return DeserializeAll(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), homeId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.FileInvalid, $"The network cache could not be read: {ex.Message}");
        }
    }

    private static JsonObject SerializeNode(ZWaveNode node)
    {
        var o = new JsonObject
        {
            ["id"] = node.Id,
            ["interviewStage"] = node.InterviewStage.ToString(),
        };
        if (node.Protocol is { } p)
        {
            o["protocol"] = new JsonObject
            {
                ["listening"] = p.IsListening,
                ["frequentListening"] = p.FrequentListening.ToString(),
                ["routing"] = p.IsRouting,
                ["dataRates"] = (int)p.SupportedDataRates,
                ["protocolVersion"] = p.ProtocolVersion,
                ["optionalFunctionality"] = p.OptionalFunctionality,
                ["nodeType"] = p.NodeType.ToString(),
                ["security"] = p.SupportsSecurity,
                ["beaming"] = p.SupportsBeaming,
                ["specificDeviceClass"] = p.HasSpecificDeviceClass,
            };
        }
        if (node.DeviceClass is { } dc) o["deviceClass"] = new JsonArray(dc.Basic, dc.Generic, dc.Specific);
        if (node.ProductIds is { } ids) o["product"] = new JsonArray(ids.Manufacturer, ids.ProductType, ids.ProductId);

        var security = new JsonObject();
        foreach (var c in SecurityClasses.Order)
            if (node.HasSecurityClass(c) is { } granted) security[c.ToString()] = granted;
        o["securityClasses"] = security;

        o["commandClasses"] = new JsonArray([.. node.CommandClasses.OrderBy(kv => kv.Key.Endpoint).ThenBy(kv => (ushort)kv.Key.Cc).Select(kv => (JsonNode)new JsonObject
        {
            ["ep"] = kv.Key.Endpoint,
            ["cc"] = (ushort)kv.Key.Cc,
            ["supported"] = kv.Value.IsSupported,
            ["controlled"] = kv.Value.IsControlled,
            ["secure"] = kv.Value.Secure,
            ["version"] = kv.Value.Version,
        })]);

        var values = new JsonArray();
        foreach (var (id, value) in node.Values)
        {
            if (EncodeValue(value) is not { } encoded) continue;
            var v = new JsonObject { ["cc"] = (ushort)id.CommandClass, ["ep"] = id.Endpoint, ["property"] = id.Property };
            if (id.PropertyKey is not null) v["key"] = id.PropertyKey;
            v["type"] = encoded.Type;
            v["value"] = encoded.Value;
            if (node.GetState(id) is { } state && state.UpdatedAt != DateTimeOffset.MinValue)
                v["updatedAt"] = state.UpdatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            values.Add(v);
        }
        o["values"] = values;
        if (node.SettingsReadFor is { } settings) o["settingsReadFor"] = settings;
        o["metadata"] = new JsonArray([.. node.Metadata.Select(m => (JsonNode)SerializeMetadata(m.Key, m.Value))]);
        WriteMesh(node, o);
        return o;
    }

    // Statistics, neighbour table and move mark: what the mesh view and the move detector compare against after a restart.
    private static void WriteMesh(ZWaveNode node, JsonObject o)
    {
        if (node.Neighbors is { } neighbors)
        {
            o["neighbors"] = new JsonArray([.. neighbors.Select(n => (JsonNode)(int)n)]);
            if (node.NeighborsUpdatedAt is { } at) o["neighborsAt"] = at.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        }
        var s = node.Statistics;
        if (s.UpdatedAt is not null || s.CommandsTx + s.CommandsDroppedTx + s.CommandsRx > 0)
        {
            var st = new JsonObject { ["tx"] = s.CommandsTx, ["dropped"] = s.CommandsDroppedTx, ["rx"] = s.CommandsRx };
            if (s.RoundTripMs is { } rtt) st["rtt"] = rtt;
            if (s.Rssi is { } rssi) st["rssi"] = (int)rssi;
            if (s.UpdatedAt is { } up) st["at"] = up.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            if (s.Lwr is { } lwr) st["lwr"] = RouteToJson(lwr);
            if (s.Nlwr is { } nlwr) st["nlwr"] = RouteToJson(nlwr);
            o["statistics"] = st;
        }
        if (node.MoveSuspicion is { } m)
            o["moved"] = new JsonObject
            {
                ["at"] = m.At.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["reasons"] = new JsonArray([.. m.Reasons.Select(r => (JsonNode)r)]),
            };
    }

    private static JsonObject RouteToJson(RouteStatistics r)
    {
        var o = new JsonObject
        {
            ["repeaters"] = new JsonArray([.. r.Repeaters.Select(x => (JsonNode)(int)x)]),
            ["rate"] = (int)r.DataRate,
        };
        if (r.Rssi is { } rssi) o["rssi"] = (int)rssi;
        if (r.RepeaterRssi.Count > 0) o["repeaterRssi"] = new JsonArray([.. r.RepeaterRssi.Select(x => (JsonNode)(int)x)]);
        if (r.FailedBetween is { } f) o["failed"] = new JsonArray((int)f.From, (int)f.To);
        return o;
    }

    private static RouteStatistics RouteFromJson(JsonObject o) => new(
        [.. (o["repeaters"]?.AsArray() ?? []).Select(x => (byte)(int)x!)],
        (byte)(int)o["rate"]!,
        o["rssi"] is { } rssi ? (sbyte)(int)rssi : null,
        [.. (o["repeaterRssi"]?.AsArray() ?? []).Select(x => (sbyte)(int)x!)],
        o["failed"] is JsonArray f && f.Count == 2 ? ((byte)(int)f[0]!, (byte)(int)f[1]!) : null);

    private static void ReadMesh(ZWaveNode node, JsonObject o)
    {
        if (o["neighbors"] is JsonArray nb)
        {
            node.Neighbors = [.. nb.Select(x => (ushort)(int)x!)];
            if (DateTimeOffset.TryParse((string?)o["neighborsAt"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at))
                node.NeighborsUpdatedAt = at;
        }
        if (o["statistics"] is JsonObject st)
        {
            DateTimeOffset? updated = DateTimeOffset.TryParse((string?)st["at"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var up) ? up : null;
            var stats = new NodeStatistics((int)(st["tx"] ?? 0), (int)(st["dropped"] ?? 0), (int)(st["rx"] ?? 0),
                st["rtt"] is { } rtt ? (int)rtt : null, st["rssi"] is { } rssi ? (sbyte)(int)rssi : null,
                st["lwr"] is JsonObject lwr ? RouteFromJson(lwr) : null, st["nlwr"] is JsonObject nlwr ? RouteFromJson(nlwr) : null, updated);
            node.UpdateStatistics(_ => stats);
        }
        if (o["moved"] is JsonObject m && DateTimeOffset.TryParse((string?)m["at"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var movedAt))
            node.MoveSuspicion = new MoveSuspicion(movedAt, [.. (m["reasons"]?.AsArray() ?? []).Select(x => (string)x!)]);
    }

    private static ZWaveNode DeserializeNode(JsonObject o)
    {
        var node = new ZWaveNode((ushort)o["id"]!)
        {
            InterviewStage = Enum.Parse<InterviewStage>((string)o["interviewStage"]!),
        };
        if (o["protocol"] is JsonObject p)
        {
            node.Protocol = new NodeProtocolInfo
            {
                IsListening = (bool)p["listening"]!,
                FrequentListening = Enum.Parse<FrequentListening>((string)p["frequentListening"]!),
                IsRouting = (bool)p["routing"]!,
                SupportedDataRates = (DataRates)(int)p["dataRates"]!,
                ProtocolVersion = (byte)p["protocolVersion"]!,
                OptionalFunctionality = (bool)p["optionalFunctionality"]!,
                NodeType = Enum.Parse<NodeType>((string)p["nodeType"]!),
                SupportsSecurity = (bool)p["security"]!,
                SupportsBeaming = (bool)p["beaming"]!,
                HasSpecificDeviceClass = (bool)p["specificDeviceClass"]!,
            };
        }
        if (o["deviceClass"] is JsonArray dc) node.DeviceClass = new DeviceClass((byte)dc[0]!, (byte)dc[1]!, (byte)dc[2]!);
        if (o["product"] is JsonArray pr) node.ProductIds = ((ushort)pr[0]!, (ushort)pr[1]!, (ushort)pr[2]!);
        if (o["securityClasses"] is JsonObject sec)
            foreach (var (name, granted) in sec)
                if (Enum.TryParse<SecurityClass>(name, out var c) && granted is not null) node.SetSecurityClass(c, (bool)granted);
        foreach (var item in o["commandClasses"]?.AsArray() ?? [])
        {
            if (item is not JsonObject c) continue;
            node.SetCc((CommandClasses)(ushort)c["cc"]!, new CcSupport((bool)c["supported"]!, (bool)c["controlled"]!, (bool)c["secure"]!, (byte)c["version"]!), (byte)c["ep"]!);
        }
        foreach (var item in o["values"]?.AsArray() ?? [])
        {
            if (item is not JsonObject v) continue;
            var id = new ValueId((CommandClasses)(ushort)v["cc"]!, (byte)v["ep"]!, (string)v["property"]!, (string?)v["key"]);
            // From the cache: not seen on the network in this run, so not confirmed until the node reports it.
            var updatedAt = DateTimeOffset.TryParse((string?)v["updatedAt"], System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : DateTimeOffset.MinValue;
            node.SetValue(id, DecodeValue((string)v["type"]!, v["value"]), new ValueState(updatedAt, ValueSource.Cache, false));
        }
        foreach (var item in o["metadata"]?.AsArray() ?? [])
            if (item is JsonObject m) node.SetMetadata(ReadId(m), DeserializeMetadata(m));
        node.SettingsReadFor = (string?)o["settingsReadFor"];
        ReadMesh(node, o);
        // A restored node is not known to be alive yet; sleeping nodes are assumed asleep.
        node.Status = node.IsSleeping ? NodeStatus.Asleep : NodeStatus.Unknown;
        return node;
    }

    // What a value is called, its range and its states come from the interview, so they must survive a restart like the values.
    private static JsonObject SerializeMetadata(ValueId id, ValueMetadata m)
    {
        var o = new JsonObject { ["cc"] = (ushort)id.CommandClass, ["ep"] = id.Endpoint, ["property"] = id.Property, ["kind"] = m.Kind.ToString() };
        if (id.PropertyKey is not null) o["key"] = id.PropertyKey;
        if (!m.Readable) o["readable"] = false;
        if (m.Writeable) o["writeable"] = true;
        if (m.Stateless) o["stateless"] = true;
        if (m.Label is not null) o["label"] = m.Label;
        if (m.Description is not null) o["description"] = m.Description;
        if (m.Min is { } min) o["min"] = min;
        if (m.Max is { } max) o["max"] = max;
        if (m.MinLength is { } minLength) o["minLength"] = minLength;
        if (m.MaxLength is { } maxLength) o["maxLength"] = maxLength;
        if (m.AllowManualEntry is { } manual) o["manual"] = manual;
        if (m.Unit is not null) o["unit"] = m.Unit;
        if (m.States is { } states)
            o["states"] = new JsonObject(states.Select(s => KeyValuePair.Create(s.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)s.Value)));
        if (m.Default is not null && EncodeValue(m.Default) is { } d)
        {
            o["defaultType"] = d.Type;
            o["default"] = d.Value;
        }
        return o;
    }

    private static ValueMetadata DeserializeMetadata(JsonObject o) => new()
    {
        Kind = Enum.Parse<ValueKind>((string)o["kind"]!),
        Readable = (bool?)o["readable"] ?? true,
        Writeable = (bool?)o["writeable"] ?? false,
        Stateless = (bool?)o["stateless"] ?? false,
        Label = (string?)o["label"],
        Description = (string?)o["description"],
        Min = (double?)o["min"],
        Max = (double?)o["max"],
        MinLength = (int?)o["minLength"],
        MaxLength = (int?)o["maxLength"],
        AllowManualEntry = (bool?)o["manual"],
        Unit = (string?)o["unit"],
        States = o["states"] is JsonObject states
            ? states.ToDictionary(s => long.Parse(s.Key, CultureInfo.InvariantCulture), s => (string)s.Value!)
            : null,
        Default = (string?)o["defaultType"] is { } type ? DecodeValue(type, o["default"]) : null,
    };

    private static ValueId ReadId(JsonObject o) => new((CommandClasses)(ushort)o["cc"]!, (byte)o["ep"]!, (string)o["property"]!, (string?)o["key"]);

    private static (string Type, JsonNode? Value)? EncodeValue(object? value) => value switch
    {
        null => ("null", null),
        bool b => ("bool", b),
        byte b => ("u8", b),
        sbyte b => ("i8", b),
        short s => ("i16", s),
        ushort s => ("u16", s),
        int i => ("i32", i),
        uint i => ("u32", i),
        long l => ("i64", l),
        float f => ("f32", f),
        double d => ("f64", d),
        string s => ("str", s),
        byte[] bytes => ("bytes", Convert.ToHexString(bytes)),
        IReadOnlyList<int> ints => ("i32[]", new JsonArray([.. ints.Select(i => (JsonNode)i)])), // int[] and List<int>: the CCs keep supported types and scales as lists
        IReadOnlyList<string> texts => ("str[]", new JsonArray([.. texts.Select(t => (JsonNode)t)])), // firmware versions
        CommandClasses[] ccs => ("cc[]", new JsonArray([.. ccs.Select(c => (JsonNode)(ushort)c)])),
        DeviceClass dc => ("deviceClass", new JsonArray(dc.Basic, dc.Generic, dc.Specific)),
        Duration d => ("duration", new JsonArray((int)d.Kind, (int)d.Value.TotalSeconds)),
        IReadOnlyList<bool> bools => ("bool[]", new JsonArray([.. bools.Select(b => (JsonNode)b)])),
        IReadOnlyDictionary<int, ConfigurationParameterInfo> parameters => ("parameters", new JsonArray([.. parameters.Values.Select(p => (JsonNode)new JsonArray(
            p.Parameter, p.ValueSize, (int)p.Format, p.IsAdvanced, p.NoBulkSupport, p.RequiresReInclusion, new JsonArray([.. p.BitMasks.Select(m => (JsonNode)m)]), new JsonArray([.. p.SignedBitMasks.Select(m => (JsonNode)m)])))])),
        IReadOnlyDictionary<int, IReadOnlyList<CentralSceneKey>> keys => ("sceneKeys", new JsonObject(keys.Select(k =>
            KeyValuePair.Create(k.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)new JsonArray([.. k.Value.Select(x => (JsonNode)(int)x)]))))),
        AssociationGroupInfo g => ("agiInfo", new JsonArray(g.Mode, g.Profile, g.EventCode)),
        IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> issued => ("agiCommands", new JsonObject(issued.Select(c =>
            KeyValuePair.Create(((ushort)c.Key).ToString(CultureInfo.InvariantCulture), (JsonNode?)Convert.ToHexString([.. c.Value]))))),
        UserCredentialCapability c => ("credentialCapability", new JsonArray(c.NumberOfCredentialSlots, c.MinCredentialLength, c.MaxCredentialLength,
            c.MaxCredentialHashLength, c.SupportsCredentialLearn, c.CredentialLearnRecommendedTimeout, c.CredentialLearnNumberOfSteps)),
        _ => null,
    };

    private static object? DecodeValue(string type, JsonNode? value) => type switch
    {
        "null" => null,
        "bool" => (bool)value!,
        "u8" => (byte)value!,
        "i8" => (sbyte)value!,
        "i16" => (short)value!,
        "u16" => (ushort)value!,
        "i32" => (int)value!,
        "u32" => (uint)value!,
        "i64" => (long)value!,
        "f32" => (float)value!,
        "f64" => (double)value!,
        "str" => (string)value!,
        "bytes" => Convert.FromHexString((string)value!),
        "i32[]" => value!.AsArray().Select(v => (int)v!).ToArray(),
        "str[]" => value!.AsArray().Select(v => (string)v!).ToArray(),
        "cc[]" => value!.AsArray().Select(v => (CommandClasses)(ushort)v!).ToArray(),
        "deviceClass" => new DeviceClass((byte)value![0]!, (byte)value[1]!, (byte)value[2]!),
        "duration" => new Duration((DurationKind)(byte)(int)value![0]!, TimeSpan.FromSeconds((int)value[1]!)),
        "bool[]" => value!.AsArray().Select(v => (bool)v!).ToArray(),
        "parameters" => value!.AsArray().Select(p => p!.AsArray()).Select(p => new ConfigurationParameterInfo((int)p[0]!, (int)p[1]!,
            (ConfigValueFormat)(byte)(int)p[2]!, (bool?)p[3], (bool?)p[4], (bool?)p[5], [.. p[6]!.AsArray().Select(m => (long)m!)]) { SignedBitMasks = p.Count > 7 ? [.. p[7]!.AsArray().Select(m => (long)m!)] : [] }).ToDictionary(p => p.Parameter),
        "sceneKeys" => value!.AsObject().ToDictionary(k => int.Parse(k.Key, CultureInfo.InvariantCulture),
            k => (IReadOnlyList<CentralSceneKey>)[.. k.Value!.AsArray().Select(x => (CentralSceneKey)(byte)(int)x!)]),
        "agiInfo" => new AssociationGroupInfo((byte)(int)value![0]!, (ushort)(int)value[1]!, (ushort)(int)value[2]!),
        "agiCommands" => value!.AsObject().ToDictionary(c => (CommandClasses)ushort.Parse(c.Key, CultureInfo.InvariantCulture),
            c => (IReadOnlyList<byte>)Convert.FromHexString((string)c.Value!)),
        "credentialCapability" => new UserCredentialCapability((int)value![0]!, (int)value[1]!, (int)value[2]!, (int)value[3]!, (bool)value[4]!,
            (int?)value[5], (int?)value[6]),
        _ => throw new FormatException($"Unknown value type '{type}'."),
    };
}
