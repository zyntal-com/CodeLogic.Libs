using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Aeotec;

/// <summary>Aeotec MultiSensor 6 (ZW100): motion, temperature, humidity, light, UV and vibration.</summary>
public class MultiSensor6 : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new("aeotec/zw100", "Aeotec MultiSensor 6 (ZW100)", () => new MultiSensor6(),
        new ZWaveConnection([new(0x0086, 0x0002, 0x0064), new(0x0086, 0x0102, 0x0064), new(0x0086, 0x0202, 0x0064), new(0x0086, 0x0302, 0x0064), new(0x0086, 0x1A02, 0x0064)]));

    /// <inheritdoc/>
    public override MultiSensor6Info Info { get; } = new();

    /// <inheritdoc/>
    public override MultiSensor6Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new MultiSensor6ZWave()];
}
