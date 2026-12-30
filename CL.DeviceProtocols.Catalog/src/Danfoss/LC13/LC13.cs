using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Danfoss;

/// <summary>Danfoss LC-13 Living Connect, a radiator thermostat on batteries.</summary>
public class LC13 : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new("danfoss/lc-13", "Danfoss LC-13 Living Connect", () => new LC13(),
        new ZWaveConnection([new(0x0002, 0x0005, 0x0004), new(0x0002, 0x8005, 0x0001), new(0x0002, 0x8005, 0x0002)]));

    /// <inheritdoc/>
    public override LC13Info Info { get; } = new();

    /// <inheritdoc/>
    public override LC13Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new LC13ZWave()];
}
