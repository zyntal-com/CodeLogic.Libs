using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Everspring;

// Parameters from the zwave-js device database (0x0060/an179.json), MIT license.

/// <summary>The settings of the Everspring AN179 / HAN02 in-wall switch.</summary>
public class AN179Settings : DeviceSettings
{
    private static readonly SettingGroup SwitchBehaviour = new("everspring_an179/switch", "Switch behaviour") { Order = 10 };

    /// <summary>Creates the settings.</summary>
    public AN179Settings()
    {
        BasicSetValue = Add(new DeviceSetting(nameof(BasicSetValue), new ZWaveParameter(1, 2) { IsUnsigned = true })
        {
            Group = SwitchBehaviour,
            Label = "Basic Set Command Value",
            Description = "Value sent to associated devices when the switch turns on: a level of 0 to 99, or 255 (on / previous state).",
            Min = 0,
            Max = 255,
            Default = 255,
            Options = new Dictionary<long, string> { [0] = "Off", [255] = "On / Previous state" },
        });
        ReportDelay = Add(new DeviceSetting(nameof(ReportDelay), new ZWaveParameter(2))
        {
            Group = SettingGroups.General,
            Label = "Group 1: Report Delay",
            Description = "Delaying time to report to group 1",
            Min = 3,
            Max = 25,
            Default = 3,
            Unit = "seconds",
            Recommended = new(3, "The switch reports a change after 3 seconds, the shortest delay: the state in DeviceProtocols follows the wall switch quickly."),
        });
        RestoreStateAfterPowerLoss = Add(new DeviceSetting(nameof(RestoreStateAfterPowerLoss), new ZWaveParameter(3) { IsUnsigned = true })
        {
            Group = SwitchBehaviour,
            Label = "Restore State After Power Loss",
            Description = "Return to the state from before a power cut.",
            Default = 1,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "After a power cut the light is as it was, so the state DeviceProtocols last saw stays true."),
        });
        SwitchingType = Add(new DeviceSetting(nameof(SwitchingType), new ZWaveParameter(4))
        {
            Group = SwitchBehaviour,
            Label = "Switching Type",
            Description = "Edge or toggle switch mode.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Edge mode", [1] = "Toggle mode" },
            OnlyOptions = true,
        });
    }

    /// <summary>Value sent to associated devices when the switch turns on: a level of 0 to 99, or 255 (on / previous state).</summary>
    public DeviceSetting BasicSetValue { get; }

    /// <summary>Delaying time to report to group 1.</summary>
    public DeviceSetting ReportDelay { get; }

    /// <summary>Return to the state from before a power cut.</summary>
    public DeviceSetting RestoreStateAfterPowerLoss { get; }

    /// <summary>Edge or toggle switch mode.</summary>
    public DeviceSetting SwitchingType { get; }
}
