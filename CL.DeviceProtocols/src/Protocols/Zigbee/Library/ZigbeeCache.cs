using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Library;

/// <summary>What is known about the devices, in a file. Unlike Z-Wave, a stick does not know its devices: without the file they are found again only when they say something.</summary>
internal static class ZigbeeCache
{
    /// <summary>The name of the file in the folder of the network.</summary>
    public const string FileName = "zigbee-devices.json";

    private const int Version = 1;

    /// <summary>Everything as JSON.</summary>
    public static string Write(IeeeAddress coordinator, StoredKey network, IEnumerable<ZigbeeNode> nodes) => new JsonObject
    {
        ["version"] = Version, ["network"] = network.ToString(), ["coordinator"] = coordinator.ToString(), ["devices"] = new JsonArray([.. nodes.OrderBy(n => n.Address).Select(n => (JsonNode)Of(n))]),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    private static JsonObject Of(ZigbeeNode n)
    {
        var p = n.Product;
        return new JsonObject
        {
            ["address"] = n.Address.ToString(), ["node"] = n.NetworkAddress, ["kind"] = n.Kind.ToString(), ["manufacturerCode"] = n.ManufacturerCode, ["listens"] = n.ListensAlways, ["ready"] = n.IsReady, ["configured"] = n.ConfiguredFor,
            ["product"] = new JsonObject
            {
                ["manufacturer"] = p.Manufacturer, ["model"] = p.Model, ["power"] = p.PowerSource, ["application"] = p.ApplicationVersion, ["stack"] = p.StackVersion, ["hardware"] = p.HardwareVersion, ["zcl"] = p.ZclVersion,
                ["date"] = p.DateCode, ["software"] = p.SoftwareBuild,
            },
            ["endpoints"] = new JsonArray([.. n.Endpoints.Select(e => (JsonNode)new JsonObject { ["id"] = e.Id, ["profile"] = e.ProfileId, ["device"] = e.DeviceId, ["inputs"] = Numbers(e.Inputs), ["outputs"] = Numbers(e.Outputs) })]),
            ["values"] = new JsonArray([.. n.Values.Where(v => v.Value.Value is bool or long or double or string).OrderBy(v => v.Key.Endpoint).ThenBy(v => v.Key.Cluster).ThenBy(v => v.Key.Id).Select(v => (JsonNode)new JsonObject
            {
                ["e"] = v.Key.Endpoint, ["c"] = v.Key.Cluster, ["a"] = v.Key.Id, ["m"] = v.Key.Manufacturer, ["v"] = v.Value.Value switch { bool b => b, long l => l, double d => d, var s => (string?)s }, ["t"] = v.Value.At.ToString("O", CultureInfo.InvariantCulture),
            })]),
        };
    }

    private static JsonArray Numbers(IEnumerable<ushort> all) => new([.. all.Select(n => (JsonNode)n)]);

    /// <summary>Reads what <see cref="Write"/> wrote.</summary>
    /// <param name="text">The JSON.</param>
    /// <param name="network">The network that it must belong to.</param>
    /// <returns>The address that the coordinator had, and the devices.</returns>
    public static Result<(IeeeAddress Coordinator, IReadOnlyList<ZigbeeNode> Nodes)> Read(string text, StoredKey network)
    {
        try
        {
            var root = JsonNode.Parse(text)!.AsObject();
            if ((int?)root["version"] != Version) throw new FormatException("it is of another version");
            if ((string?)root["network"] != network.ToString()) throw new FormatException("it is of another network");
            return (IeeeAddress.Parse((string?)root["coordinator"] ?? ""), [.. root["devices"]!.AsArray().Select(d => Node(d!.AsObject()))]);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or NullReferenceException or OverflowException or ArgumentException)
        {
            return Error.Validation(DeviceProtocolsErrors.FileInvalid, $"What was known about the devices cannot be read: {ex.Message}");
        }
    }

    private static ZigbeeNode Node(JsonObject d)
    {
        var p = d["product"]!.AsObject();
        var node = new ZigbeeNode(IeeeAddress.Parse((string)d["address"]!), (ushort)d["node"]!)
        {
            Kind = Enum.Parse<NodeKind>((string)d["kind"]!), ManufacturerCode = (ushort)d["manufacturerCode"]!, ListensAlways = (bool?)d["listens"], IsReady = (bool)d["ready"]!, ConfiguredFor = (string?)d["configured"],
            Product = new ZigbeeProduct
            {
                Manufacturer = (string?)p["manufacturer"], Model = (string?)p["model"], PowerSource = (byte?)p["power"], ApplicationVersion = (byte?)p["application"], StackVersion = (byte?)p["stack"], HardwareVersion = (byte?)p["hardware"],
                ZclVersion = (byte?)p["zcl"], DateCode = (string?)p["date"], SoftwareBuild = (string?)p["software"],
            },
            Endpoints = [.. d["endpoints"]!.AsArray().Select(e => new ZigbeeEndpoint((byte)e!["id"]!) { ProfileId = (ushort)e["profile"]!, DeviceId = (ushort)e["device"]!, Inputs = Numbers(e["inputs"]!), Outputs = Numbers(e["outputs"]!) })],
        };
        foreach (var v in d["values"]!.AsArray())
        {
            var value = v!["v"]!.AsValue();
            object? parsed = value.GetValueKind() switch
            {
                JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.String => value.GetValue<string>(),
                _ => value.TryGetValue<long>(out var l) ? (object)l : value.GetValue<double>(),
            };
            node.Store(new ValueKey((byte)v["e"]!, (ushort)v["c"]!, (ushort)v["a"]!, (ushort)v["m"]!), new ZigbeeValue(parsed, DateTimeOffset.Parse((string)v["t"]!, CultureInfo.InvariantCulture)));
        }
        return node;

        static IReadOnlyList<ushort> Numbers(JsonNode n) => [.. n.AsArray().Select(x => (ushort)x!)];
    }
}

/// <summary>What tells one Zigbee network from all others.</summary>
/// <param name="ExtendedPanId">Its long number. The short one can change.</param>
internal readonly record struct StoredKey(IeeeAddress ExtendedPanId)
{
    /// <inheritdoc/>
    public override string ToString() => ExtendedPanId.ToString()[2..];
}
