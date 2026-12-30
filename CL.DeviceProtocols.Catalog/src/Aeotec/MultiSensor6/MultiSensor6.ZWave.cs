using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Aeotec;

/// <summary>What Z-Wave needs to know about the Aeotec MultiSensor 6 (ZW100).</summary>
public class MultiSensor6ZWave : ZWavePart
{
    /// <summary>Creates the part.</summary>
    public MultiSensor6ZWave()
    {
        Lifeline(1, maxNodes: 5);
        Association(2, "Group 2", maxNodes: 5);
        Association(3, "Group 3", maxNodes: 5);
    }

    /// <summary>With its factory settings it sends Basic Set for motion. Some answers take up to 2 seconds when reports are off.</summary>
    public override DeviceQuirks Quirks { get; } = new() { BasicSet = BasicSetMeaning.BinarySensor, ReportTimeout = TimeSpan.FromSeconds(2) };
}
