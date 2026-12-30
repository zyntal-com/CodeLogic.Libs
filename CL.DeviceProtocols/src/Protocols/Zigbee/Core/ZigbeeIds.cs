namespace CL.DeviceProtocols.Protocols.Zigbee.Core;

/// <summary>Fixed numbers of the specification.</summary>
public static class ZigbeeIds
{
    /// <summary>The short address of the coordinator.</summary>
    public const ushort Coordinator = 0x0000;
    /// <summary>Short addresses from here on are broadcasts.</summary>
    public const ushort FirstBroadcast = 0xFFF8;
    /// <summary>To all routers and the coordinator.</summary>
    public const ushort AllRouters = 0xFFFC;
    /// <summary>To every device that does not sleep.</summary>
    public const ushort AllAwake = 0xFFFD;
    /// <summary>To every device.</summary>
    public const ushort Everyone = 0xFFFF;

    /// <summary>Profile of the device objects (ZDO).</summary>
    public const ushort ZdoProfile = 0x0000;
    /// <summary>Profile of Zigbee 3.0 and Home Automation.</summary>
    public const ushort HomeAutomationProfile = 0x0104;
    /// <summary>Profile of Zigbee Light Link.</summary>
    public const ushort LightLinkProfile = 0xC05E;
    /// <summary>Profile of Green Power.</summary>
    public const ushort GreenPowerProfile = 0xA1E0;
    /// <summary>Endpoint of Green Power.</summary>
    public const byte GreenPowerEndpoint = 0xF2;
    /// <summary>The endpoint of the coordinator that everything is sent from.</summary>
    public const byte HomeAutomationEndpoint = 0x01;

    /// <summary>The lowest channel of 2.4 GHz.</summary>
    public const int FirstChannel = 11;
    /// <summary>The highest channel of 2.4 GHz.</summary>
    public const int LastChannel = 26;

    /// <summary>One bit for each channel.</summary>
    public static uint ChannelMask(IEnumerable<int> channels) => channels.Aggregate(0u, (mask, c) => mask | 1u << c);

    /// <summary>The channels of a mask.</summary>
    public static IReadOnlyList<int> Channels(uint mask) => [.. Enumerable.Range(FirstChannel, LastChannel - FirstChannel + 1).Where(c => (mask & 1u << c) != 0)];
}
