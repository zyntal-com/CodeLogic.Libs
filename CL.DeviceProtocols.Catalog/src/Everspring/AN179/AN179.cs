using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Everspring;

/// <summary>Everspring AN179 / HAN02, an on/off switch in the wall.</summary>
public class AN179 : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new("everspring/an179", "Everspring AN179 / HAN02 in-wall switch", () => new AN179(),
        new ZWaveConnection([new(0x0060, 0x0004, 0x0008), new(0x0060, 0x0011, 0x0001), new(0x0060, 0x0011, 0x0002)]));

    /// <inheritdoc/>
    public override AN179Info Info { get; } = new();

    /// <inheritdoc/>
    public override AN179Settings Settings { get; } = new();
}
