using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.ZWave.Cc;
using CL.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.ZWave.Nodes;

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
    public static string Serialize(uint homeId, IEnumerable<ZWaveNode> nodes)
    {
        var root = new JsonObject
        {
            ["format"] = FormatVersion,
            ["homeId"] = homeId.ToString("x8", CultureInfo.InvariantCulture),
            ["nodes"] = new JsonArray([.. nodes.OrderBy(n => n.Id).Select(SerializeNode)]),
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Reads nodes from a JSON string written by <see cref="Serialize"/>.</summary>
    public static Result<IReadOnlyList<ZWaveNode>> Deserialize(string json, uint expectedHomeId)
    {
        try
        {
            var root = JsonNode.Parse(json)?.AsObject();
            if (root is null) return Error.Validation(ZWaveErrors.CacheInvalid, "The network cache is empty.");
            if ((int?)root["format"] != FormatVersion) return Error.Validation(ZWaveErrors.CacheInvalid, "Unknown network cache format.");
            if (!string.Equals((string?)root["homeId"], expectedHomeId.ToString("x8", CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return Error.Validation(ZWaveErrors.CacheInvalid, "The network cache belongs to another network.");
            var nodes = new List<ZWaveNode>();
            foreach (var n in root["nodes"]?.AsArray() ?? []) if (n is JsonObject o) nodes.Add(DeserializeNode(o));
            return nodes;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            return Error.Validation(ZWaveErrors.CacheInvalid, $"The network cache could not be read: {ex.Message}");
        }
    }

    /// <summary>Saves the cache file atomically (write to a temp file, then replace).</summary>
    public static async Task<Result> SaveAsync(string path, uint homeId, IEnumerable<ZWaveNode> nodes, CancellationToken cancellationToken = default)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, Serialize(homeId, nodes), cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(ZWaveErrors.CacheInvalid, $"The network cache could not be written: {ex.Message}");
        }
    }

    /// <summary>Loads the cache file; a missing file gives an empty list.</summary>
    public static async Task<Result<IReadOnlyList<ZWaveNode>>> LoadAsync(string path, uint homeId, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return Array.Empty<ZWaveNode>();
        try
        {
            return Deserialize(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), homeId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(ZWaveErrors.CacheInvalid, $"The network cache could not be read: {ex.Message}");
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
        return o;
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
        // A restored node is not known to be alive yet; sleeping nodes are assumed asleep.
        node.Status = node.IsSleeping ? NodeStatus.Asleep : NodeStatus.Unknown;
        return node;
    }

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
        CommandClasses[] ccs => ("cc[]", new JsonArray([.. ccs.Select(c => (JsonNode)(ushort)c)])),
        DeviceClass dc => ("deviceClass", new JsonArray(dc.Basic, dc.Generic, dc.Specific)),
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
        "cc[]" => value!.AsArray().Select(v => (CommandClasses)(ushort)v!).ToArray(),
        "deviceClass" => new DeviceClass((byte)value![0]!, (byte)value[1]!, (byte)value[2]!),
        _ => throw new FormatException($"Unknown value type '{type}'."),
    };
}
