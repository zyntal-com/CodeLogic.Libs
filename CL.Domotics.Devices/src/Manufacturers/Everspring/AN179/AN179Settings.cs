namespace CL.Domotics.Devices.Everspring;

// Parameters from the zwave-js device database (0x0060/an179.json), MIT license.

/// <summary>The settings of the Everspring AN179 / HAN02 in-wall switch.</summary>
public class AN179Settings : DeviceSettings
{
    /// <summary>Creates the settings.</summary>
    public AN179Settings()
    {
        BasicSetValue = Add(new DeviceSetting(1, nameof(BasicSetValue))
        {
            Label = "Basic Set Command Value",
            Description = "Value sent to associated devices when the switch turns on: a level of 0 to 99, or 255 (on / previous state).",
            Size = 2,
            Min = 0,
            Max = 255,
            Default = 255,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Off", [255] = "On / Previous state" },
        });
        ReportDelay = Add(new DeviceSetting(2, nameof(ReportDelay))
        {
            Label = "Group 1: Report Delay",
            Description = "Delaying time to report to group 1",
            Min = 3,
            Max = 25,
            Default = 3,
            Unit = "seconds",
            Recommended = new(3, "The switch reports a change after 3 seconds, the shortest delay: the state in CL.Domotics follows the wall switch quickly."),
        });
        RestoreStateAfterPowerLoss = Add(new DeviceSetting(3, nameof(RestoreStateAfterPowerLoss))
        {
            Label = "Restore State After Power Loss",
            Description = "Return to the state from before a power cut.",
            Default = 1,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "After a power cut the light is as it was, so the state CL.Domotics last saw stays true."),
        });
        SwitchingType = Add(new DeviceSetting(4, nameof(SwitchingType))
        {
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
