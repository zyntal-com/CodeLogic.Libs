using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Everspring;

/// <summary>What Z-Wave needs to know about the Everspring AC301 radiator valve.</summary>
public class AC301ZWave : ZWavePart
{
    /// <summary>Creates the part.</summary>
    public AC301ZWave()
    {
        Lifeline(1, maxNodes: 1);
    }

    /// <summary>It only accepts temperatures with one decimal in two bytes.</summary>
    public override DeviceQuirks Quirks { get; } = new() { Numbers = new(Precision: 1, Size: 2) };

    /// <summary>It answers Supervision wrongly.</summary>
    public override bool UseSupervision => false;
}
