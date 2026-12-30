namespace CL.DeviceProtocols.Protocols.Zigbee.Zdo;

/// <summary>What a device object can be asked, and what it tells by itself. An answer has the number of its request with <see cref="Response"/> added.</summary>
/// <remarks>Ported from zigbee-herdsman <c>zspec/zdo/definition/clusters.ts</c>.</remarks>
public static class ZdoClusters
{
#pragma warning disable CS1591 // the names say it
    public const ushort Response = 0x8000;
    public const ushort NetworkAddress = 0x0000, IeeeAddress = 0x0001, NodeDescriptor = 0x0002, PowerDescriptor = 0x0003, SimpleDescriptor = 0x0004, ActiveEndpoints = 0x0005;
    public const ushort DeviceAnnounce = 0x0013;
    public const ushort Bind = 0x0021, Unbind = 0x0022;
    public const ushort NeighborTable = 0x0031, RoutingTable = 0x0032, BindingTable = 0x0033, Leave = 0x0034, PermitJoin = 0x0036, NetworkUpdate = 0x0038;
#pragma warning restore CS1591
}
