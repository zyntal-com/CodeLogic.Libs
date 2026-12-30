namespace CL.DeviceProtocols;

/// <summary>How a product is recognised in the network of one protocol. Each protocol has its own kind.</summary>
/// <param name="Protocol">The protocol, one of <see cref="ProtocolNames"/>.</param>
public abstract record DeviceConnection(string Protocol);

/// <summary>The protocols.</summary>
public static class ProtocolNames
{
    /// <summary>Z-Wave.</summary>
    public const string ZWave = "zwave";
    /// <summary>Zigbee.</summary>
    public const string Zigbee = "zigbee";

    /// <summary>The name for people: "Z-Wave" for "zwave".</summary>
    public static string Label(string protocol) => protocol switch { ZWave => "Z-Wave", Zigbee => "Zigbee", _ => protocol };
}

/// <summary>A product in a catalogue: how it is recognised, and how its class is created.</summary>
/// <param name="Id">The ID of the product, <c>manufacturer/device</c>, e.g. <c>danfoss/lc-13</c>.</param>
/// <param name="Name">Manufacturer and product name.</param>
/// <param name="Create">Creates the device.</param>
/// <param name="Connections">How it is recognised; a product that is sold for two protocols has both.</param>
public sealed record DeviceEntry(string Id, string Name, Func<Device> Create, params IReadOnlyList<DeviceConnection> Connections)
{
    /// <summary>Whether it goes before others that match the same product.</summary>
    public bool IsPreferred { get; init; }

    /// <summary>Whether it is for a protocol.</summary>
    /// <param name="protocol">One of <see cref="ProtocolNames"/>.</param>
    public bool Speaks(string protocol) => Connections.Any(c => c.Protocol == protocol);

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({Id})";
}
