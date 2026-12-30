using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Everspring;

/// <summary>Everspring AC301, a radiator valve; also sold as Popp and Stella Z.</summary>
public class AC301 : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new("everspring/ac301", "Everspring AC301 radiator valve", () => new AC301(),
        new ZWaveConnection([new(0x0060, 0x0015, 0x0001)]));

    /// <inheritdoc/>
    public override AC301Info Info { get; } = new();

    /// <inheritdoc/>
    public override AC301Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new AC301ZWave()];
}
