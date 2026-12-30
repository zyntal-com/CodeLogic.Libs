using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Telldus;

// Parameters from the zwave-js device database (0x0176/tzwp-102.json), MIT license.

/// <summary>The settings of the Telldus TZWP-102 plug-in switch.</summary>
public class TZWP102Settings : DeviceSettings
{
    private static readonly SettingGroup PowerReports = new("telldus_tzwp102/power_reports", "Power and energy reports") { Order = 10 };

    /// <summary>Creates the settings.</summary>
    public TZWP102Settings()
    {
        OvercurrentProtection = Add(new DeviceSetting(nameof(OvercurrentProtection), new ZWaveParameter(1) { IsUnsigned = true })
        {
            Group = SettingGroups.General,
            Label = "Overcurrent Protection",
            Description = "If current exceeds 16A load will be switched off",
            Default = 1,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        StateAfterPowerFailure = Add(new DeviceSetting(nameof(StateAfterPowerFailure), new ZWaveParameter(2))
        {
            Group = SettingGroups.General,
            Label = "State After Power Failure",
            Description = "State of the switch when the power comes back.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Previous state", [1] = "Always on", [2] = "Always off" },
            OnlyOptions = true,
        });
        StatusReports = Add(new DeviceSetting(nameof(StatusReports), new ZWaveParameter(3))
        {
            Group = SettingGroups.General,
            Label = "Send Status When Load Changes",
            Description = "Send the switch state to the controller when it changes, also when switched by hand.",
            Default = 1,
            Options = new Dictionary<long, string> { [0] = "Disabled", [1] = "Send Basic Report", [2] = "Basic Report when load status not changed by Z-Wave" },
            OnlyOptions = true,
            Recommended = new(1, "Without status reports the switch state in DeviceProtocols only changes when it is read."),
        });
        LedMode = Add(new DeviceSetting(nameof(LedMode), new ZWaveParameter(4))
        {
            Group = SettingGroups.General,
            Label = "Configure LED Mode",
            Description = "What the LED shows.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "The LED follows the load status", [1] = "When operating plug, the LED is lit for 5 seconds" },
            OnlyOptions = true,
        });
        PowerChangeThreshold = Add(new DeviceSetting(nameof(PowerChangeThreshold), new ZWaveParameter(16, 2))
        {
            Group = PowerReports,
            Label = "Power Consumption Reports: Change Threshold",
            Description = "Send a power report when the power changes by this many watts (0: off).",
            Min = 0,
            Max = 2500,
            Default = 50,
            Unit = "W",
            Options = new Dictionary<long, string> { [0] = "Disabled" },
            Recommended = new(10, "The power follows the load within 10 W."),
        });
        PowerChangePercentage = Add(new DeviceSetting(nameof(PowerChangePercentage), new ZWaveParameter(17))
        {
            Group = PowerReports,
            Label = "Power Consumption Reports: Relative Change Threshold",
            Description = "Send a power report when the power changes by this percentage (0: off).",
            Min = 0,
            Max = 100,
            Default = 10,
            Unit = "%",
            Options = new Dictionary<long, string> { [0] = "Disabled" },
        });
        PowerReportInterval = Add(new DeviceSetting(nameof(PowerReportInterval), new ZWaveParameter(101, 4))
        {
            Group = PowerReports,
            Label = "Power (W) Report Interval",
            Description = "Seconds between power (W) reports: 5 to 2678400 (31 days), or 0 (off).",
            Min = 0,
            Max = 2678400,
            Default = 600,
            Unit = "seconds",
            Options = new Dictionary<long, string> { [0] = "Disabled" },
            Recommended = new(300, "The power is at most 5 minutes old, besides the change reports."),
        });
        EnergyReportInterval = Add(new DeviceSetting(nameof(EnergyReportInterval), new ZWaveParameter(102, 4))
        {
            Group = PowerReports,
            Label = "Energy (kWh) Report Interval",
            Description = "Seconds between energy (kWh) reports: 5 to 2678400 (31 days), or 0 (off).",
            Min = 0,
            Max = 2678400,
            Default = 3600,
            Unit = "seconds",
            Options = new Dictionary<long, string> { [0] = "Disabled" },
            Recommended = new(600, "The energy meter is at most 10 minutes old."),
        });
        VoltageReportInterval = Add(new DeviceSetting(nameof(VoltageReportInterval), new ZWaveParameter(103, 4))
        {
            Group = PowerReports,
            Label = "Voltage (V) Report Interval",
            Description = "Seconds between voltage (V) reports: 5 to 2678400 (31 days), or 0 (off).",
            Min = 0,
            Max = 2678400,
            Default = 0,
            Unit = "seconds",
            Options = new Dictionary<long, string> { [0] = "Disabled" },
        });
        CurrentReportInterval = Add(new DeviceSetting(nameof(CurrentReportInterval), new ZWaveParameter(104, 4))
        {
            Group = PowerReports,
            Label = "Current (A) Report Interval",
            Description = "Seconds between current (A) reports: 5 to 2678400 (31 days), or 0 (off).",
            Min = 0,
            Max = 2678400,
            Default = 0,
            Unit = "seconds",
            Options = new Dictionary<long, string> { [0] = "Disabled" },
        });
    }

    /// <summary>If current exceeds 16A load will be switched off.</summary>
    public DeviceSetting OvercurrentProtection { get; }

    /// <summary>State of the switch when the power comes back.</summary>
    public DeviceSetting StateAfterPowerFailure { get; }

    /// <summary>Send the switch state to the controller when it changes, also when switched by hand.</summary>
    public DeviceSetting StatusReports { get; }

    /// <summary>What the LED shows.</summary>
    public DeviceSetting LedMode { get; }

    /// <summary>Send a power report when the power changes by this many watts (0: off).</summary>
    public DeviceSetting PowerChangeThreshold { get; }

    /// <summary>Send a power report when the power changes by this percentage (0: off).</summary>
    public DeviceSetting PowerChangePercentage { get; }

    /// <summary>Seconds between power (W) reports: 5 to 2678400 (31 days), or 0 (off).</summary>
    public DeviceSetting PowerReportInterval { get; }

    /// <summary>Seconds between energy (kWh) reports: 5 to 2678400 (31 days), or 0 (off).</summary>
    public DeviceSetting EnergyReportInterval { get; }

    /// <summary>Seconds between voltage (V) reports: 5 to 2678400 (31 days), or 0 (off).</summary>
    public DeviceSetting VoltageReportInterval { get; }

    /// <summary>Seconds between current (A) reports: 5 to 2678400 (31 days), or 0 (off).</summary>
    public DeviceSetting CurrentReportInterval { get; }
}
