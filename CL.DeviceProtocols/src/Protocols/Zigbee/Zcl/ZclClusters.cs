namespace CL.DeviceProtocols.Protocols.Zigbee.Zcl;

/// <summary>The clusters of the Zigbee Cluster Library, with the names that zigbee-herdsman gives them.</summary>
public static partial class ZclClusters
{
    // Made at the first use: in which order the fields of two files are set is not defined.
    private static readonly Lazy<Dictionary<ushort, ZclCluster>> ById = new(Make);

    private static Dictionary<ushort, ZclCluster> Make() => Known.ToDictionary(c => c.Id);

    /// <summary>A cluster by its number; one without anything in it when nobody knows it.</summary>
    /// <param name="id">The number.</param>
    public static ZclCluster Get(ushort id) => ById.Value.GetValueOrDefault(id) ?? new ZclCluster(id, $"0x{id:X4}");

    /// <summary>All of them.</summary>
    public static IReadOnlyCollection<ZclCluster> All => ById.Value.Values;
}
