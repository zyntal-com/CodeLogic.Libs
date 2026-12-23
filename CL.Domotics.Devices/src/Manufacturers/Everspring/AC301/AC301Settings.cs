namespace CL.Domotics.Devices.Everspring;

// Parameters from the zwave-js device database (0x0060/ac301.json), MIT license.

/// <summary>The settings of the Everspring AC301 radiator valve.</summary>
public class AC301Settings : DeviceSettings
{
    /// <summary>Creates the settings.</summary>
    public AC301Settings()
    {
        ReportInterval = Add(new DeviceSetting(1, nameof(ReportInterval))
        {
            Label = "Temperature Auto Report Period Setting",
            Description = "Minutes between temperature reports.",
            Size = 2,
            Min = 1,
            Max = 255,
            Default = 120,
            Unit = "minutes",
            Recommended = new(30, "The room temperature is at most 30 minutes old (factory setting: 2 hours). Shorter periods cost battery."),
        });
        TemperatureOffset = Add(new DeviceSetting(2, nameof(TemperatureOffset))
        {
            Label = "Temperature Offset for Internal Sensor",
            Description = "Temperature offset for internal sensor (-80~+80 Offsets the measured temperature by -8.0 °C~+8.0 °C)",
            Min = -80,
            Max = 80,
            Default = 0,
            Unit = "1/10 °C",
        });
        MaxSetpoint = Add(new DeviceSetting(3, nameof(MaxSetpoint))
        {
            Label = "Maximum Set Point Value",
            Description = "Highest setpoint that can be set.",
            Min = 5,
            Max = 35,
            Default = 35,
            Unit = "°C",
        });
        MinSetpoint = Add(new DeviceSetting(4, nameof(MinSetpoint))
        {
            Label = "Minimum Set Point Value",
            Description = "Lowest setpoint that can be set.",
            Min = 5,
            Max = 35,
            Default = 5,
            Unit = "°C",
        });
        FrostProtectionTemperature = Add(new DeviceSetting(5, nameof(FrostProtectionTemperature))
        {
            Label = "Frost Protection Temperature",
            Description = "Setpoint used in frost protection.",
            Min = 5,
            Max = 15,
            Default = 5,
            Unit = "°C",
        });
        OpenWindowDetection = Add(new DeviceSetting(6, nameof(OpenWindowDetection))
        {
            Label = "Open Window Detect Function",
            Description = "Turn the heating off when a fast temperature drop shows an open window.",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        OpenWindowPeriod = Add(new DeviceSetting(7, nameof(OpenWindowPeriod))
        {
            Label = "Open Window Detect Time Period",
            Description = "Time in which the temperature drop of parameter 8 must happen to count as an open window.",
            Min = 2,
            Max = 30,
            Default = 15,
            Unit = "minutes",
        });
        OpenWindowTemperatureDrop = Add(new DeviceSetting(8, nameof(OpenWindowTemperatureDrop))
        {
            Label = "Open Window Detect Temperature Drop Setting",
            Description = "Temperature drop within the time of parameter 7 that counts as an open window.",
            Default = 4,
            Options = new Dictionary<long, string> { [4] = "2 °C", [5] = "2.5 °C", [6] = "3 °C", [7] = "3.5 °C", [8] = "4 °C" },
            OnlyOptions = true,
        });
        OpenWindowDelay = Add(new DeviceSetting(9, nameof(OpenWindowDelay))
        {
            Label = "Open Window Detect Delay Time Select",
            Description = "How long the heating stays off after an open window was detected.",
            Min = 10,
            Max = 60,
            Default = 30,
            Unit = "minutes",
        });
        ManualOverrideDuration = Add(new DeviceSetting(10, nameof(ManualOverrideDuration))
        {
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
