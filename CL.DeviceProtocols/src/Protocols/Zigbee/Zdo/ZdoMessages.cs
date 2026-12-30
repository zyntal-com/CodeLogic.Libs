using CL.DeviceProtocols.Protocols.Zigbee.Core;

namespace CL.DeviceProtocols.Protocols.Zigbee.Zdo;

/// <summary>What a device is in the network.</summary>
public enum NodeKind
{
    /// <summary>Not known yet.</summary>
    Unknown = -1,
    /// <summary>The stick.</summary>
    Coordinator = 0,
    /// <summary>It has the mains, is always on, and passes on messages of others.</summary>
    Router = 1,
    /// <summary>It passes on nothing, and often sleeps.</summary>
    EndDevice = 2,
}

/// <summary>What a device says about itself.</summary>
/// <param name="Kind">What it is in the network.</param>
/// <param name="Manufacturer">The number of its manufacturer.</param>
/// <param name="HasMains">Whether it runs on the mains.</param>
/// <param name="ListensAlways">Whether its radio is always on.</param>
public sealed record NodeDescriptor(NodeKind Kind, ushort Manufacturer, bool HasMains, bool ListensAlways);

/// <summary>What an endpoint can do.</summary>
/// <param name="Endpoint">Its number.</param>
/// <param name="ProfileId">Its profile.</param>
/// <param name="DeviceId">What kind of device it is, by the profile.</param>
/// <param name="InputClusters">The clusters that it has: it can be asked and told about them.</param>
/// <param name="OutputClusters">The clusters that it uses on others, e.g. a button that turns on lights.</param>
public sealed record SimpleDescriptor(byte Endpoint, ushort ProfileId, ushort DeviceId, IReadOnlyList<ushort> InputClusters, IReadOnlyList<ushort> OutputClusters);

/// <summary>A device that another one can hear.</summary>
/// <param name="Address">Its address.</param>
/// <param name="Node">Its short address.</param>
/// <param name="Kind">What it is in the network.</param>
/// <param name="Relationship">What it is to the other: 0 its parent, 1 its child, 2 a sibling, 3 nothing, 4 a former child.</param>
/// <param name="Depth">How many steps it is away from the coordinator.</param>
/// <param name="LinkQuality">How well it is heard, 0 to 255.</param>
public sealed record NeighborEntry(IeeeAddress Address, ushort Node, NodeKind Kind, byte Relationship, byte Depth, byte LinkQuality);

/// <summary>A route in the table of a device.</summary>
/// <param name="Destination">The short address where it goes.</param>
/// <param name="NextHop">The device that the messages are given to.</param>
/// <param name="IsActive">Whether it is in use.</param>
public sealed record RouteEntry(ushort Destination, ushort NextHop, bool IsActive);

/// <summary>Makes the requests, and reads the answers. All of them start after the sequence number.</summary>
/// <remarks>Ported from zigbee-herdsman <c>zspec/zdo/buffaloZdo.ts</c>.</remarks>
public static class ZdoMessages
{
    /// <summary>Asks for the short address of a device.</summary>
    public static byte[] NetworkAddress(IeeeAddress device) => new ZigbeeWriter().Ieee(device).Byte(0).Byte(0).ToArray();

    /// <summary>Asks for the address of the device with a short address.</summary>
    public static byte[] IeeeAddressOf(ushort node) => new ZigbeeWriter().UInt16(node).Byte(0).Byte(0).ToArray();

    /// <summary>Asks for something about a device that needs only its short address: descriptor, endpoints.</summary>
    public static byte[] About(ushort node) => new ZigbeeWriter().UInt16(node).ToArray();

    /// <summary>Asks what an endpoint can do.</summary>
    public static byte[] SimpleDescriptor(ushort node, byte endpoint) => new ZigbeeWriter().UInt16(node).Byte(endpoint).ToArray();

    /// <summary>Tells a device to send the reports of a cluster to an endpoint of another one, or not any more.</summary>
    public static byte[] Bind(IeeeAddress source, byte endpoint, ushort cluster, IeeeAddress target, byte targetEndpoint) =>
        new ZigbeeWriter().Ieee(source).Byte(endpoint).UInt16(cluster).Byte(3).Ieee(target).Byte(targetEndpoint).ToArray();

    /// <summary>Asks for a table, from an entry on.</summary>
    public static byte[] Table(byte start) => [start];

    /// <summary>Tells a device to leave the network.</summary>
    /// <param name="device">The device, or <see cref="IeeeAddress"/> 0 for the one that is asked.</param>
    /// <param name="rejoin">Whether it comes back at once.</param>
    public static byte[] Leave(IeeeAddress device, bool rejoin) => new ZigbeeWriter().Ieee(device).Byte(rejoin ? (byte)0x80 : (byte)0).ToArray();

    /// <summary>Tells routers to let devices join.</summary>
    public static byte[] PermitJoin(byte seconds) => [seconds, 1];

    /// <summary>Tells everyone to go to another channel.</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="updateId">One more than the last time.</param>
    public static byte[] ChangeChannel(int channel, byte updateId) => new ZigbeeWriter().UInt32(1u << channel).Byte(0xFE).Byte(updateId).ToArray();

    // ── Answers ─────────────────────────────────────────────────────────────

    /// <summary>The status that every answer starts with.</summary>
    public static byte StatusOf(ReadOnlyMemory<byte> answer) => answer.Length == 0 ? (byte)0xFF : answer.Span[0];

    /// <summary>A status in words.</summary>
    public static string Describe(byte status) => status switch
    {
        0x80 => "invalid request", 0x81 => "device not found", 0x82 => "invalid endpoint", 0x83 => "endpoint not active", 0x84 => "not supported", 0x85 => "timeout",
        0x86 => "no match", 0x88 => "no entry", 0x89 => "no descriptor", 0x8A => "no space", 0x8B => "not permitted", 0x8C => "table full", 0x8D => "not authorized",
        _ => $"status 0x{status:X2}",
    };

    /// <summary>The two addresses of a device.</summary>
    public static (IeeeAddress Device, ushort Node) ReadAddresses(ReadOnlyMemory<byte> answer)
    {
        var reader = After(answer);
        return (reader.ReadIeee(), reader.ReadUInt16());
    }

    /// <summary>What a device says about itself.</summary>
    public static NodeDescriptor ReadNodeDescriptor(ReadOnlyMemory<byte> answer)
    {
        var reader = After(answer);
        reader.Skip(2);
        var kind = (reader.ReadByte() & 7) switch { 0 => NodeKind.Coordinator, 1 => NodeKind.Router, 2 => NodeKind.EndDevice, _ => NodeKind.Unknown };
        reader.Skip(1);
        var can = reader.ReadByte();
        return new(kind, reader.ReadUInt16(), (can & 4) != 0, (can & 8) != 0);
    }

    /// <summary>The endpoints of a device.</summary>
    public static IReadOnlyList<byte> ReadActiveEndpoints(ReadOnlyMemory<byte> answer)
    {
        var reader = After(answer);
        reader.Skip(2);
        return reader.ReadBytes(reader.ReadByte());
    }

    /// <summary>What an endpoint can do.</summary>
    public static SimpleDescriptor ReadSimpleDescriptor(ReadOnlyMemory<byte> answer)
    {
        var reader = After(answer);
        reader.Skip(3);
        var (endpoint, profile, device) = (reader.ReadByte(), reader.ReadUInt16(), reader.ReadUInt16());
        reader.Skip(1);
        var inputs = reader.ReadUInt16List(reader.ReadByte());
        return new(endpoint, profile, device, inputs, reader.ReadUInt16List(reader.ReadByte()));
    }

    /// <summary>A device that told that it is there. Unlike an answer it has no status.</summary>
    public static (ushort Node, IeeeAddress Device, bool ListensAlways) ReadAnnounce(ReadOnlyMemory<byte> data)
    {
        var reader = new ZigbeeReader(data);
        return (reader.ReadUInt16(), reader.ReadIeee(), (reader.ReadByte() & 8) != 0);
    }

    /// <summary>A part of the table with the devices that one can hear, and how many there are in all.</summary>
    public static (int Total, IReadOnlyList<NeighborEntry> Entries) ReadNeighbors(ReadOnlyMemory<byte> answer) => ReadTable(answer, r =>
    {
        r.Skip(8);
        var (device, node, what) = (r.ReadIeee(), r.ReadUInt16(), r.ReadByte());
        r.Skip(1);
        return new NeighborEntry(device, node, (what & 3) switch { 0 => NodeKind.Coordinator, 1 => NodeKind.Router, 2 => NodeKind.EndDevice, _ => NodeKind.Unknown }, (byte)(what >> 4 & 7), r.ReadByte(), r.ReadByte());
    });

    /// <summary>A part of the table with the routes, and how many there are in all.</summary>
    public static (int Total, IReadOnlyList<RouteEntry> Entries) ReadRoutes(ReadOnlyMemory<byte> answer) => ReadTable(answer, r =>
    {
        var (to, status, next) = (r.ReadUInt16(), r.ReadByte(), r.ReadUInt16());
        return new RouteEntry(to, next, (status & 7) == 0);
    });

    private static (int, IReadOnlyList<T>) ReadTable<T>(ReadOnlyMemory<byte> answer, Func<ZigbeeReader, T> read)
    {
        var reader = After(answer);
        var total = reader.ReadByte();
        reader.Skip(1);
        List<T> all = [];
        for (var left = reader.ReadByte(); left > 0; left--) all.Add(read(reader));
        return (total, all);
    }

    private static ZigbeeReader After(ReadOnlyMemory<byte> answer)
    {
        var reader = new ZigbeeReader(answer);
        reader.Skip(1); // the status
        return reader;
    }
}
