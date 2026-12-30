using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Telldus;

/// <summary>Telldus TZWP-102, an on/off plug that measures power and energy.</summary>
public class TZWP102 : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new("telldus/tzwp-102", "Telldus TZWP-102 plug-in switch", () => new TZWP102(),
        new ZWaveConnection([new(0x0176, 0x0003, 0x0003)]));

    /// <inheritdoc/>
    public override TZWP102Info Info { get; } = new();

    /// <inheritdoc/>
    public override TZWP102Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new TZWP102ZWave()];
}
