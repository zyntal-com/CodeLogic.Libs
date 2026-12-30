using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Danfoss;

// Parameters from the zwave-js device database (0x0002/lc-13.json), MIT license.

/// <summary>The settings of the Danfoss LC-13 Living Connect.</summary>
public class LC13Settings : DeviceSettings
{
    /// <summary>Creates the settings.</summary>
    public LC13Settings()
    {
        WakeUpInterval = Add(new DeviceSetting(nameof(WakeUpInterval), new ZWaveValue(WakeUpCc.WakeUpInterval))
        {
            Group = SettingGroups.General,
            Label = "Wake up interval",
            Description = "Seconds between wake-ups. Changes and readings wait for the next one.",
            Unit = "seconds",
            Recommended = new(300, "Danfoss's own setting: new setpoints arrive within 5 minutes, and the thermostat keeps in touch with the controller."),
        });
    }

    /// <summary>Seconds between wake-ups.</summary>
    public DeviceSetting WakeUpInterval { get; }
}
