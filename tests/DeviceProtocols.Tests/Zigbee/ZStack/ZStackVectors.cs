using System.Text.Json.Nodes;

namespace DeviceProtocols.Tests.Zigbee.ZStack;

/// <summary>What zigbee-herdsman does with such a stick, made by <c>Vectors/gen-zstack-vectors.mjs</c>.</summary>
internal static class ZStackVectors
{
    private static readonly JsonObject Root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "zstack-vectors.json")))!.AsObject();

    /// <summary>The backup of herdsman's own tests, as text.</summary>
    public static string Backup => Root["backup"]!.ToJsonString();

    public static JsonObject Restore(string name) => Root["restores"]![name]!.AsObject();
    public static byte[] Command(string name) => Convert.FromHexString((string)Root["commands"]![name]!);
    public static JsonObject Zdo(string name) => Root["zdo"]![name]!.AsObject();
    public static IEnumerable<string> ZdoNames => Root["zdo"]!.AsObject().Select(z => z.Key);
    public static byte[] Received(string name) => Convert.FromHexString((string)Root["received"]![name]!["frame"]!);

    public static Dictionary<ushort, byte[]> Items(JsonNode memory) => memory["items"]!.AsObject().ToDictionary(i => ushort.Parse(i.Key), i => Convert.FromHexString((string)i.Value!));
    public static Dictionary<(ushort, ushort), byte[]> Tables(JsonNode memory) => memory["tables"]!.AsObject()
        .ToDictionary(i => (ushort.Parse(i.Key.Split(':')[0]), ushort.Parse(i.Key.Split(':')[1])), i => Convert.FromHexString((string)i.Value!));
}
