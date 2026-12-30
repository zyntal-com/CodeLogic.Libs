using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Telldus;

/// <summary>What Z-Wave needs to know about the Telldus TZWP-102 plug-in switch.</summary>
public class TZWP102ZWave : ZWavePart
{
    /// <summary>Creates the part.</summary>
    // It takes the reset, also when it does not say that it can.
    public TZWP102ZWave() => AddFunction(new DeviceFunction("resetEnergy", "Reset the energy counter",
        ct => WriteAsync(new ValueId(CommandClasses.Meter, 0, "reset"), true, ct), "The energy counter is reset."));
}
