namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>How many bytes a node ID takes in Serial API frames. Long Range needs 16-bit IDs.</summary>
/// <remarks>Ported from zwave-js <c>core/src/definitions/NodeID.ts</c>.</remarks>
public enum NodeIdType : byte
{
    /// <summary>One byte (classic Z-Wave, node IDs 1–232).</summary>
    Short = 1,

    /// <summary>Two bytes, big-endian (Long Range node IDs 256–4000 and classic IDs).</summary>
    Long = 2,
}

/// <summary>Node ID limits and helpers.</summary>
public static class NodeIds
{
    /// <summary>Highest classic Z-Wave node ID.</summary>
    public const int MaxClassic = 232;

    /// <summary>Highest Long Range node ID zwave-js accepts.</summary>
    public const int MaxLongRange = 4000;

    /// <summary>Broadcast destination for classic Z-Wave.</summary>
    public const ushort Broadcast = 0xFF;

    /// <summary>Broadcast destination for Long Range.</summary>
    public const ushort BroadcastLongRange = 0xFFF;

    /// <summary>Bytes of a classic node bitmask (232 / 8).</summary>
    public const int NodeMaskBytes = MaxClassic / 8;

    /// <summary>Long Range node IDs per <c>GetLongRangeNodes</c> segment.</summary>
    public const int LongRangeNodesPerSegment = 128;

    /// <summary>Whether a node ID belongs to Z-Wave Long Range (above 255).</summary>
    public static bool IsLongRange(int nodeId) => nodeId > 255;
}
