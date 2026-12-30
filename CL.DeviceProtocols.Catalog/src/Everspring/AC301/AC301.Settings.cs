using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Everspring;

// Parameters from the zwave-js device database (0x0060/ac301.json), MIT license.

/// <summary>The settings of the Everspring AC301 radiator valve.</summary>
public class AC301Settings : DeviceSettings
{
    private static readonly SettingGroup TemperatureLimits = new("everspring_ac301/limits", "Temperature limits") { Order = 10 };
    private static readonly SettingGroup OpenWindow = new("everspring_ac301/open_window", "Open window detection") { Order = 20 };

    /// <summary>Creates the settings.</summary>
    public AC301Settings()
    {
        ReportInterval = Add(new DeviceSetting(nameof(ReportInterval), new ZWaveParameter(1, 2))
        {
            Group = SettingGroups.General,
            Label = "Temperature Auto Report Period Setting",
            Description = "Minutes between temperature reports.",
            Min = 1,
            Max = 255,
            Default = 120,
            Unit = "minutes",
            Recommended = new(30, "The room temperature is at most 30 minutes old (factory setting: 2 hours). Shorter periods cost battery."),
        });
        TemperatureOffset = Add(new DeviceSetting(nameof(TemperatureOffset), new ZWaveParameter(2))
        {
            Group = SettingGroups.General,
            Label = "Temperature Offset for Internal Sensor",
            Description = "Temperature offset for internal sensor (-80~+80 Offsets the measured temperature by -8.0 °C~+8.0 °C)",
            Min = -80,
            Max = 80,
            Default = 0,
            Unit = "1/10 °C",
        });
        MaxSetpoint = Add(new DeviceSetting(nameof(MaxSetpoint), new ZWaveParameter(3))
        {
            Group = TemperatureLimits,
            Label = "Maximum Set Point Value",
            Description = "Highest setpoint that can be set.",
            Min = 5,
            Max = 35,
            Default = 35,
            Unit = "°C",
        });
        MinSetpoint = Add(new DeviceSetting(nameof(MinSetpoint), new ZWaveParameter(4))
        {
            Group = TemperatureLimits,
            Label = "Minimum Set Point Value",
            Description = "Lowest setpoint that can be set.",
            Min = 5,
            Max = 35,
            Default = 5,
            Unit = "°C",
        });
        FrostProtectionTemperature = Add(new DeviceSetting(nameof(FrostProtectionTemperature), new ZWaveParameter(5))
        {
            Group = TemperatureLimits,
            Label = "Frost Protection Temperature",
            Description = "Setpoint used in frost protection.",
            Min = 5,
            Max = 15,
            Default = 5,
            Unit = "°C",
        });
        OpenWindowDetection = Add(new DeviceSetting(nameof(OpenWindowDetection), new ZWaveParameter(6) { IsUnsigned = true })
        {
            Group = OpenWindow,
            Label = "Open Window Detect Function",
            Description = "Turn the heating off when a fast temperature drop shows an open window.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        OpenWindowPeriod = Add(new DeviceSetting(nameof(OpenWindowPeriod), new ZWaveParameter(7))
        {
            Group = OpenWindow,
            Label = "Open Window Detect Time Period",
            Description = "Time in which the temperature drop of parameter 8 must happen to count as an open window.",
            Min = 2,
            Max = 30,
            Default = 15,
            Unit = "minutes",
        });
        OpenWindowTemperatureDrop = Add(new DeviceSetting(nameof(OpenWindowTemperatureDrop), new ZWaveParameter(8))
        {
            Group = OpenWindow,
            Label = "Open Window Detect Temperature Drop Setting",
            Description = "Temperature drop within the time of parameter 7 that counts as an open window.",
            Default = 4,
            Options = new Dictionary<long, string> { [4] = "2 °C", [5] = "2.5 °C", [6] = "3 °C", [7] = "3.5 °C", [8] = "4 °C" },
            OnlyOptions = true,
        });
        OpenWindowDelay = Add(new DeviceSetting(nameof(OpenWindowDelay), new ZWaveParameter(9))
        {
            Group = OpenWindow,
            Label = "Open Window Detect Delay Time Select",
            Description = "How long the heating stays off after an open window was detected.",
            Min = 10,
            Max = 60,
            Default = 30,
            Unit = "minutes",
        });
        ManualOverrideDuration = Add(new DeviceSetting(nameof(ManualOverrideDuration), new ZWaveParameter(10))
        {
            Group = SettingGroups.General,
            Label = "Manual Override Duration",
            Description = "How long a setpoint changed on the valve itself lasts, in steps of 30 minutes.",
            Min = 1,
            Max = 48,
            Default = 8,
            Unit = "30 minutes",
        });
    }

    /// <summary>Minutes between temperature reports.</summary>
    public DeviceSetting ReportInterval { get; }

    /// <summary>Temperature offset for internal sensor (-80~+80 Offsets the measured temperature by -8.0 °C~+8.0 °C)</summary>
    public DeviceSetting TemperatureOffset { get; }

    /// <summary>Highest setpoint that can be set.</summary>
    public DeviceSetting MaxSetpoint { get; }

    /// <summary>Lowest setpoint that can be set.</summary>
    public DeviceSetting MinSetpoint { get; }

    /// <summary>Setpoint used in frost protection.</summary>
    public DeviceSetting FrostProtectionTemperature { get; }

    /// <summary>Turn the heating off when a fast temperature drop shows an open window.</summary>
    public DeviceSetting OpenWindowDetection { get; }

    /// <summary>Time in which the temperature drop of parameter 8 must happen to count as an open window.</summary>
    public DeviceSetting OpenWindowPeriod { get; }

    /// <summary>Temperature drop within the time of parameter 7 that counts as an open window.</summary>
    public DeviceSetting OpenWindowTemperatureDrop { get; }

    /// <summary>How long the heating stays off after an open window was detected.</summary>
    public DeviceSetting OpenWindowDelay { get; }

    /// <summary>How long a setpoint changed on the valve itself lasts, in steps of 30 minutes.</summary>
    public DeviceSetting ManualOverrideDuration { get; }
}
