using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Danfoss;

/// <summary>What Z-Wave needs to know about the Danfoss LC-13 Living Connect.</summary>
public class LC13ZWave : ZWavePart
{
    /// <summary>Creates the part.</summary>
    public LC13ZWave()
    {
        Lifeline(1, maxNodes: 1, "Target for Wakeup and Override Notifications");

        // Thermostat Setpoint version 2 cannot report what is supported: only heating, 4 to 28 °C.
        Preset(ThermostatSetpointCc.SupportedSetpointTypes(), (IReadOnlyList<int>)[1]);
        Describe(ThermostatSetpointCc.Setpoint(1), m => m with { Min = 4, Max = 28, Unit = "°C" });

        // Without these at every wake-up the thermostat thinks that it lost the controller, and shows E5.
        ReadAtWakeUp(BatteryCc.Level(), ThermostatSetpointCc.Setpoint(1));
    }
}
