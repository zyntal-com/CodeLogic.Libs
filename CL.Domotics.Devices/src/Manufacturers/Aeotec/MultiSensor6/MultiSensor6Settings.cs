namespace CL.Domotics.Devices.Aeotec;

// Parameters from the zwave-js device database (0x0086/zw100.json), MIT license.

/// <summary>The settings of the Aeotec MultiSensor 6 (ZW100).</summary>
public class MultiSensor6Settings : DeviceSettings
{
    /// <summary>Creates the settings.</summary>
    public MultiSensor6Settings()
    {
        StayAwakeAfterPowerOn = Add(new DeviceSetting(2, nameof(StayAwakeAfterPowerOn))
        {
            Label = "Wake Device for 10 minutes After Power On",
            Description = "Stay awake for 10 minutes after the batteries are inserted, so the sensor can be set up without waking it by hand.",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        MotionTimeout = Add(new DeviceSetting(3, nameof(MotionTimeout))
        {
            Label = "PIR Sensor Timeout",
            Description = "Seconds without motion before the sensor reports that the motion has ended.",
            Size = 2,
            Min = 10,
            Max = 3600,
            Default = 240,
        });
        MotionSensitivity = Add(new DeviceSetting(4, nameof(MotionSensitivity))
        {
            Label = "PIR Sensitivity",
            Description = "Motion sensitivity: 0 turns motion detection off, 5 is the most sensitive.",
            Min = 0,
            Max = 5,
            Default = 5,
        });
        MotionReportType = Add(new DeviceSetting(5, nameof(MotionReportType))
        {
            Label = "Motion Sensor Report Type to Send",
            Description = "How motion is sent to the controller: as Basic Set (the factory setting) or as a Binary Sensor report.",
            Default = 1,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [1] = "Basic CC Report", [2] = "Binary Sensor CC Report" },
            OnlyOptions = true,
            Recommended = new(2, "Binary Sensor reports are the standard sensor report: motion shows as a sensor state and does not depend on the Basic Set fix."),
        });
        WakeUpTimeout = Add(new DeviceSetting(8, nameof(WakeUpTimeout))
        {
            Label = "Wake Up Timeout",
            Description = "Seconds the sensor stays awake after a wake-up before it sleeps again (battery only).",
            Min = 8,
            Max = 127,
            Default = 15,
            Unit = "seconds",
            IsUnsigned = true,
            FirmwareMin = new Version(1, 8),
        });
        PowerMode = Add(new DeviceSetting(9, nameof(PowerMode), 0xFF00)
        {
            Label = "Current Power Mode",
            Description = "Whether the sensor runs on USB power or on battery (read-only).",
            Size = 2,
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "USB Power", [1] = "Battery" },
            OnlyOptions = true,
        });
        SleepState = Add(new DeviceSetting(9, nameof(SleepState), 0xFF)
        {
            Label = "Sleep State",
            Description = "Whether the sensor is asleep or awake (read-only).",
            Size = 2,
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "Asleep", [1] = "Awake", [2] = "Always awake on USB power" },
            OnlyOptions = true,
        });
        LowBatteryThreshold = Add(new DeviceSetting(39, nameof(LowBatteryThreshold))
        {
            Label = "Low Battery Threshold",
            Description = "Battery level at which the sensor reports a low battery.",
            Min = 10,
            Max = 50,
            Default = 20,
            Unit = "%",
            IsUnsigned = true,
        });
        SelectiveReporting = Add(new DeviceSetting(40, nameof(SelectiveReporting))
        {
            Label = "Selective Reporting",
            Description = "Report only when the defined threshold is exceeded",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(41, nameof(TemperatureChangeThreshold), 0xFFFF)
        {
            Label = "Temperature Change Threshold",
            Description = "Temperature change that is reported at once when selective reporting (40) is on (0.1 °C/°F steps).",
            Size = 2,
            Min = 10,
            Max = 2120,
            Default = 200,
            FirmwareMax = new Version(1, 6),
        });
        Add(new DeviceSetting(41, nameof(TemperatureChangeUnit), 0xF)
        {
            Label = "Temperature Threshold Unit",
            Description = "Unit of the temperature threshold.",
            Size = 3,
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 7),
            FirmwareMax = new Version(1, 9),
        });
        Add(new DeviceSetting(41, nameof(TemperatureChangeThreshold), 0xFFFF00)
        {
            Label = "Temperature Change Threshold",
            Description = "Temperature change that is reported at once when selective reporting (40) is on (0.1 °C/°F steps).",
            Size = 3,
            Min = 10,
            Max = 2120,
            Default = 20,
            Unit = "0.1 °C/°F",
            FirmwareMin = new Version(1, 7),
            FirmwareMax = new Version(1, 9),
        });
        Add(new DeviceSetting(41, nameof(TemperatureChangeUnit), 0xF00)
        {
            Label = "Temperature Threshold Unit",
            Description = "Unit of the temperature threshold.",
            Size = 4,
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 10),
        });
        Add(new DeviceSetting(41, nameof(TemperatureChangeThreshold), 0xFFFF0000)
        {
            Label = "Temperature Change Threshold",
            Description = "Temperature change that is reported at once when selective reporting (40) is on (0.1 °C/°F steps).",
            Size = 4,
            Min = 10,
            Max = 2120,
            Default = 20,
            Unit = "0.1 °C/°F",
            FirmwareMin = new Version(1, 10),
        });
        HumidityChangeThreshold = Add(new DeviceSetting(42, nameof(HumidityChangeThreshold))
        {
            Label = "Humidity Change Threshold",
            Description = "Humidity change that is reported at once when selective reporting (40) is on.",
            Min = 1,
            Max = 100,
            Default = 10,
            Unit = "%",
            IsUnsigned = true,
        });
        LuminanceChangeThreshold = Add(new DeviceSetting(43, nameof(LuminanceChangeThreshold))
        {
            Label = "Luminance Change Threshold",
            Description = "Light change that is reported at once when selective reporting (40) is on.",
            Size = 2,
            Min = 1,
            Max = 1000,
            Default = 100,
            Unit = "lux",
        });
        BatteryChangeThreshold = Add(new DeviceSetting(44, nameof(BatteryChangeThreshold))
        {
            Label = "Battery Level Threshold",
            Description = "Battery change that is reported at once when selective reporting (40) is on.",
            Min = 1,
            Max = 100,
            Default = 10,
            Unit = "%",
            IsUnsigned = true,
        });
        UltravioletChangeThreshold = Add(new DeviceSetting(45, nameof(UltravioletChangeThreshold))
        {
            Label = "Ultraviolet Change Threshold",
            Description = "UV change that is reported at once when selective reporting (40) is on.",
            Min = 1,
            Max = 11,
            Default = 2,
        });
        LowTemperatureAlarm = Add(new DeviceSetting(46, nameof(LowTemperatureAlarm))
        {
            Label = "Low Temperature Alarm (-15 °C)",
            Description = "Send an alarm when the temperature drops below -15 °C.",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportTemperatureBelowLimit = Add(new DeviceSetting(48, nameof(ReportTemperatureBelowLimit), 0x1)
        {
            Label = "Report Below Temperature Threshold",
            Description = "Report when the temperature goes below its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportHumidityBelowLimit = Add(new DeviceSetting(48, nameof(ReportHumidityBelowLimit), 0x2)
        {
            Label = "Report Below Humidity Threshold",
            Description = "Report when the humidity goes below its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportLuminanceBelowLimit = Add(new DeviceSetting(48, nameof(ReportLuminanceBelowLimit), 0x4)
        {
            Label = "Report Below Luminance Threshold",
            Description = "Report when the light goes below its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportUltravioletBelowLimit = Add(new DeviceSetting(48, nameof(ReportUltravioletBelowLimit), 0x8)
        {
            Label = "Report Below Ultraviolet Threshold",
            Description = "Report when the UV goes below its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportTemperatureAboveLimit = Add(new DeviceSetting(48, nameof(ReportTemperatureAboveLimit), 0x10)
        {
            Label = "Report Above Temperature Threshold",
            Description = "Report when the temperature goes above its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportHumidityAboveLimit = Add(new DeviceSetting(48, nameof(ReportHumidityAboveLimit), 0x20)
        {
            Label = "Report Above Humidity Threshold",
            Description = "Report when the humidity goes above its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportLuminanceAboveLimit = Add(new DeviceSetting(48, nameof(ReportLuminanceAboveLimit), 0x40)
        {
            Label = "Report Above Luminance Threshold",
            Description = "Report when the light goes above its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportUltravioletAboveLimit = Add(new DeviceSetting(48, nameof(ReportUltravioletAboveLimit), 0x80)
        {
            Label = "Report Above Ultraviolet Threshold",
            Description = "Report when the UV goes above its limit (parameters 49-56).",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(49, nameof(UpperTemperatureLimitUnit), 0xFF)
        {
            Label = "Upper Temperature Limit Unit",
            Description = "Unit of the upper temperature limit.",
            Size = 3,
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
            FirmwareMax = new Version(1, 9),
        });
        Add(new DeviceSetting(49, nameof(UpperTemperatureLimit), 0xFFFF00)
        {
            Label = "Upper Temperature Limit",
            Description = "Upper temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Size = 3,
            Min = -400,
            Max = 2120,
            Default = 280,
            Unit = "0.1 °C/°F",
            FirmwareMax = new Version(1, 9),
        });
        Add(new DeviceSetting(49, nameof(UpperTemperatureLimitUnit), 0xF00)
        {
            Label = "Upper Temperature Limit Unit",
            Description = "Unit of the upper temperature limit.",
            Size = 4,
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 10),
        });
        Add(new DeviceSetting(49, nameof(UpperTemperatureLimit), 0xFFFF0000)
        {
            Label = "Upper Temperature Limit",
            Description = "Upper temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Size = 4,
            Min = -400,
            Max = 2120,
            Default = 280,
            Unit = "0.1 °C/°F",
            FirmwareMin = new Version(1, 10),
        });
        Add(new DeviceSetting(50, nameof(LowerTemperatureLimitUnit), 0xFF)
        {
            Label = "Lower Temperature Limit Unit",
            Description = "Unit of the lower temperature limit.",
            Size = 3,
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
            FirmwareMax = new Version(1, 9),
        });
        Add(new DeviceSetting(50, nameof(LowerTemperatureLimit), 0xFFFF00)
        {
            Label = "Lower Temperature Limit",
            Description = "Lower temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Size = 3,
            Min = -400,
            Max = 2120,
            Default = 0,
            Unit = "0.1 °C/°F",
            FirmwareMax = new Version(1, 9),
        });
        Add(new DeviceSetting(50, nameof(LowerTemperatureLimitUnit), 0xF00)
        {
            Label = "Lower Temperature Limit Unit",
            Description = "Unit of the lower temperature limit.",
            Size = 4,
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 10),
        });
        Add(new DeviceSetting(50, nameof(LowerTemperatureLimit), 0xFFFF0000)
        {
            Label = "Lower Temperature Limit",
            Description = "Lower temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Size = 4,
            Min = -400,
            Max = 2120,
            Default = 0,
            Unit = "0.1 °C/°F",
            FirmwareMin = new Version(1, 10),
        });
        UpperHumidityLimit = Add(new DeviceSetting(51, nameof(UpperHumidityLimit))
        {
            Label = "Upper Humidity Limit",
            Description = "Upper humidity limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 100,
            Default = 60,
            Unit = "%",
            IsUnsigned = true,
        });
        LowerHumidityLimit = Add(new DeviceSetting(52, nameof(LowerHumidityLimit))
        {
            Label = "Lower Humidity Limit",
            Description = "Lower humidity limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 100,
            Default = 50,
            Unit = "%",
            IsUnsigned = true,
        });
        UpperLuminanceLimit = Add(new DeviceSetting(53, nameof(UpperLuminanceLimit))
        {
            Label = "Upper Lighting Limit",
            Description = "Upper light limit for the limit reports (parameter 48).",
            Size = 2,
            Min = 0,
            Max = 30000,
            Default = 1000,
            Unit = "lux",
        });
        LowerLuminanceLimit = Add(new DeviceSetting(54, nameof(LowerLuminanceLimit))
        {
            Label = "Lower Lighting Limit",
            Description = "Lower light limit for the limit reports (parameter 48).",
            Size = 2,
            Min = 0,
            Max = 30000,
            Default = 100,
            Unit = "lux",
        });
        UpperUltravioletLimit = Add(new DeviceSetting(55, nameof(UpperUltravioletLimit))
        {
            Label = "Upper Ultraviolet Limit",
            Description = "Upper UV limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 11,
            Default = 8,
        });
        LowerUltravioletLimit = Add(new DeviceSetting(56, nameof(LowerUltravioletLimit))
        {
            Label = "Lower Ultraviolet Limit",
            Description = "Lower UV limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 11,
            Default = 4,
        });
        TemperatureRecoverLimit = Add(new DeviceSetting(57, nameof(TemperatureRecoverLimit), 0xFF00)
        {
            Label = "Temperature Recover Limit",
            Description = "Defines the difference below or above the upper/lower limit after which the limit is reenabled",
            Size = 2,
            Min = 1,
            Max = 255,
            Default = 20,
            IsUnsigned = true,
        });
        TemperatureRecoverLimitUnit = Add(new DeviceSetting(57, nameof(TemperatureRecoverLimitUnit), 0xFF)
        {
            Label = "Recover Limit Temperature Unit",
            Description = "Unit of the temperature recover limit.",
            Size = 2,
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Celsius", [1] = "Fahrenheit" },
            OnlyOptions = true,
        });
        HumidityRecoverLimit = Add(new DeviceSetting(58, nameof(HumidityRecoverLimit))
        {
            Label = "Humidity Recover Limit",
            Description = "How far the humidity must come back inside its limit before the next limit report.",
            Min = 1,
            Max = 50,
            Default = 5,
            Unit = "%",
            IsUnsigned = true,
        });
        LuminanceRecoverLimit = Add(new DeviceSetting(59, nameof(LuminanceRecoverLimit))
        {
            Label = "Lighting Recover Limit",
            Description = "How far the light must come back inside its limit before the next limit report.",
            Min = 10,
            Max = 255,
            Default = 100,
            Unit = "lux",
            IsUnsigned = true,
        });
        UltravioletRecoverLimit = Add(new DeviceSetting(60, nameof(UltravioletRecoverLimit))
        {
            Label = "Ultraviolet Recover Limit",
            Description = "How far the UV must come back inside its limit before the next limit report.",
            Min = 1,
            Max = 5,
            Default = 2,
            IsUnsigned = true,
        });
        TemperatureBelowLowerLimit = Add(new DeviceSetting(61, nameof(TemperatureBelowLowerLimit), 0x1)
        {
            Label = "Temperature: Below Lower Limit",
            Description = "Temperature limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        TemperatureAboveLowerLimit = Add(new DeviceSetting(61, nameof(TemperatureAboveLowerLimit), 0x10)
        {
            Label = "Temperature: Above Lower Limit",
            Description = "Temperature limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        HumidityBelowLowerLimit = Add(new DeviceSetting(61, nameof(HumidityBelowLowerLimit), 0x2)
        {
            Label = "Humidity: Below Lower Limit",
            Description = "Humidity limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        HumidityAboveLowerLimit = Add(new DeviceSetting(61, nameof(HumidityAboveLowerLimit), 0x20)
        {
            Label = "Humidity: Above Lower Limit",
            Description = "Humidity limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        LuminanceBelowLowerLimit = Add(new DeviceSetting(61, nameof(LuminanceBelowLowerLimit), 0x4)
        {
            Label = "Luminance: Below Lower Limit",
            Description = "Light limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        LuminanceAboveLowerLimit = Add(new DeviceSetting(61, nameof(LuminanceAboveLowerLimit), 0x40)
        {
            Label = "Luminance: Above Lower Limit",
            Description = "Light limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        UltravioletBelowLowerLimit = Add(new DeviceSetting(61, nameof(UltravioletBelowLowerLimit), 0x8)
        {
            Label = "Ultraviolet: Below Lower Limit",
            Description = "Uv limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        UltravioletAboveLowerLimit = Add(new DeviceSetting(61, nameof(UltravioletAboveLowerLimit), 0x80)
        {
            Label = "Ultraviolet: Above Lower Limit",
            Description = "Uv limit status as the sensor keeps it.",
            Default = 0,
            IsUnsigned = true,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(81, nameof(LedBlinking))
        {
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 8),
            FirmwareMax = new Version(1, 8),
        });
        Add(new DeviceSetting(81, nameof(LedBlinking))
        {
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 9),
            FirmwareMax = new Version(1, 9),
        });
        Add(new DeviceSetting(81, nameof(LedBlinking))
        {
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 13),
        });
        Add(new DeviceSetting(81, nameof(LedBlinking))
        {
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 1,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable (Only when PIR is triggered)", [2] = "Disable completely" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 10),
            FirmwareMax = new Version(1, 12),
        });
        Group1Battery = Add(new DeviceSetting(101, nameof(Group1Battery), 0x1)
        {
            Label = "Automatic Report: Group 1 - Battery",
            Description = "Include the battery in the timed reports of group 1 (the lifeline: the controller).",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the battery only changes when CL.Domotics reads it."),
        });
        Group1Ultraviolet = Add(new DeviceSetting(101, nameof(Group1Ultraviolet), 0x10)
        {
            Label = "Automatic Report: Group 1 - Ultraviolet",
            Description = "Include the UV in the timed reports of group 1 (the lifeline: the controller).",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the UV only changes when CL.Domotics reads it."),
        });
        Group1Temperature = Add(new DeviceSetting(101, nameof(Group1Temperature), 0x20)
        {
            Label = "Automatic Report: Group 1 - Temperature",
            Description = "Include the temperature in the timed reports of group 1 (the lifeline: the controller).",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the temperature only changes when CL.Domotics reads it."),
        });
        Group1Humidity = Add(new DeviceSetting(101, nameof(Group1Humidity), 0x40)
        {
            Label = "Automatic Report: Group 1 - Humidity",
            Description = "Include the humidity in the timed reports of group 1 (the lifeline: the controller).",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the humidity only changes when CL.Domotics reads it."),
        });
        Group1Luminance = Add(new DeviceSetting(101, nameof(Group1Luminance), 0x80)
        {
            Label = "Automatic Report: Group 1 - Luminance",
            Description = "Include the light in the timed reports of group 1 (the lifeline: the controller).",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the light only changes when CL.Domotics reads it."),
        });
        Group2Battery = Add(new DeviceSetting(102, nameof(Group2Battery), 0x1)
        {
            Label = "Automatic Report: Group 2 - Battery",
            Description = "Include the battery in the timed reports of group 2.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Ultraviolet = Add(new DeviceSetting(102, nameof(Group2Ultraviolet), 0x10)
        {
            Label = "Automatic Report: Group 2 - Ultraviolet",
            Description = "Include the UV in the timed reports of group 2.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Temperature = Add(new DeviceSetting(102, nameof(Group2Temperature), 0x20)
        {
            Label = "Automatic Report: Group 2 - Temperature",
            Description = "Include the temperature in the timed reports of group 2.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Humidity = Add(new DeviceSetting(102, nameof(Group2Humidity), 0x40)
        {
            Label = "Automatic Report: Group 2 - Humidity",
            Description = "Include the humidity in the timed reports of group 2.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Luminance = Add(new DeviceSetting(102, nameof(Group2Luminance), 0x80)
        {
            Label = "Automatic Report: Group 2 - Luminance",
            Description = "Include the light in the timed reports of group 2.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Battery = Add(new DeviceSetting(103, nameof(Group3Battery), 0x1)
        {
            Label = "Automatic Report: Group 3 - Battery",
            Description = "Include the battery in the timed reports of group 3.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Ultraviolet = Add(new DeviceSetting(103, nameof(Group3Ultraviolet), 0x10)
        {
            Label = "Automatic Report: Group 3 - Ultraviolet",
            Description = "Include the UV in the timed reports of group 3.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Temperature = Add(new DeviceSetting(103, nameof(Group3Temperature), 0x20)
        {
            Label = "Automatic Report: Group 3 - Temperature",
            Description = "Include the temperature in the timed reports of group 3.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Humidity = Add(new DeviceSetting(103, nameof(Group3Humidity), 0x40)
        {
            Label = "Automatic Report: Group 3 - Humidity",
            Description = "Include the humidity in the timed reports of group 3.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Luminance = Add(new DeviceSetting(103, nameof(Group3Luminance), 0x80)
        {
            Label = "Automatic Report: Group 3 - Luminance",
            Description = "Include the light in the timed reports of group 3.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        TemperatureUnit = Add(new DeviceSetting(64, nameof(TemperatureUnit))
        {
            Label = "Automatic Temperature Reporting Unit",
            Description = "Unit of the temperature in the timed reports.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        ResetReportGroups = Add(new DeviceSetting(100, nameof(ResetReportGroups))
        {
            Label = "Reset Parameters 101-103 to Default Values",
            Description = "Write 1 to set parameters 101-103 back to their defaults.",
            Default = 0,
            IsUnsigned = true,
            IsWriteOnly = true,
            Options = new Dictionary<long, string> { [0] = "Normal Operation", [1] = "Reset" },
            OnlyOptions = true,
        });
        Group1Interval = Add(new DeviceSetting(111, nameof(Group1Interval))
        {
            Label = "Automatic Reporting Interval: Group 1",
            Description = "Seconds between the timed reports of group 1 (the lifeline: the controller).",
            Size = 4,
            Min = 1,
            Max = 2678400,
            Default = 600,
            Unit = "seconds",
            IsUnsigned = true,
            Recommended = new(600, "Fresh readings every 10 minutes. On battery a longer interval (3600) saves battery."),
        });
        Group2Interval = Add(new DeviceSetting(112, nameof(Group2Interval))
        {
            Label = "Automatic Reporting Interval: Group 2",
            Description = "Seconds between the timed reports of group 2.",
            Size = 4,
            Min = 1,
            Max = 2678400,
            Default = 600,
            Unit = "seconds",
            IsUnsigned = true,
        });
        Group3Interval = Add(new DeviceSetting(113, nameof(Group3Interval))
        {
            Label = "Automatic Reporting Interval: Group 3",
            Description = "Seconds between the timed reports of group 3.",
            Size = 4,
            Min = 1,
            Max = 2678400,
            Default = 600,
            Unit = "seconds",
            IsUnsigned = true,
        });
        ResetReportIntervals = Add(new DeviceSetting(110, nameof(ResetReportIntervals))
        {
            Label = "Reset Parameters 111-113 to Default Values",
            Description = "Write 1 to set parameters 111-113 back to their defaults.",
            Default = 0,
            IsUnsigned = true,
            IsWriteOnly = true,
            Options = new Dictionary<long, string> { [0] = "Normal Operation", [1] = "Reset" },
            OnlyOptions = true,
        });
        TemperatureCalibrationUnit = Add(new DeviceSetting(201, nameof(TemperatureCalibrationUnit), 0xFF)
        {
            Label = "Temperature Calibration Unit",
            Description = "Unit of the temperature offset.",
            Size = 2,
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
            FirmwareMin = new Version(1, 6),
        });
        TemperatureCalibration = Add(new DeviceSetting(201, nameof(TemperatureCalibration), 0xFF00)
        {
            Label = "Temperature Calibration Offset",
            Description = "Offset added to the measured temperature, in 0.1 °C/°F.",
            Size = 2,
            Min = -128,
            Max = 127,
            Default = 0,
            Unit = "0.1 °C/°F",
            FirmwareMin = new Version(1, 6),
        });
        HumidityCalibration = Add(new DeviceSetting(202, nameof(HumidityCalibration))
        {
            Label = "Humidity Sensor Calibration",
            Description = "Offset added to the measured humidity.",
            Min = -50,
            Max = 50,
            Default = 0,
            Unit = "% rH",
            FirmwareMin = new Version(1, 6),
        });
        LuminanceCalibration = Add(new DeviceSetting(203, nameof(LuminanceCalibration))
        {
            Label = "Luminance Sensor Calibration",
            Description = "Offset added to the measured light level.",
            Size = 2,
            Min = -1000,
            Max = 1000,
            Default = 0,
            Unit = "lux",
            FirmwareMin = new Version(1, 6),
        });
        UltravioletCalibration = Add(new DeviceSetting(204, nameof(UltravioletCalibration))
        {
            Label = "Ultraviolet Sensor Calibration",
            Description = "Offset added to the measured UV index.",
            Min = -10,
            Max = 10,
            Default = 0,
            FirmwareMin = new Version(1, 6),
        });
        LockConfiguration = Add(new DeviceSetting(252, nameof(LockConfiguration))
        {
            Label = "Lock Configuration",
            Description = "When enabled, the sensor ignores every configuration change.",
            Default = 0,
            IsUnsigned = true,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(0, "A locked configuration ignores every change, including these settings."),
        });
        FactoryReset = Add(new DeviceSetting(255, nameof(FactoryReset))
        {
            Label = "Reset to Factory Default Setting",
            Description = "Write 1 to set all parameters back to their defaults. 1431655765 resets the sensor to factory settings and removes it from the network.",
            Size = 4,
            Default = 0,
            IsUnsigned = true,
            IsWriteOnly = true,
            Options = new Dictionary<long, string> { [0] = "Normal Operation", [1431655765] = "Reset the product to factory default setting and exclude from Z-Wave network", [1] = "Resets all configuration parameters to default setting" },
            OnlyOptions = true,
        });
    }

    /// <summary>Stay awake for 10 minutes after the batteries are inserted, so the sensor can be set up without waking it by hand.</summary>
    public DeviceSetting StayAwakeAfterPowerOn { get; }

    /// <summary>Seconds without motion before the sensor reports that the motion has ended.</summary>
    public DeviceSetting MotionTimeout { get; }

    /// <summary>Motion sensitivity: 0 turns motion detection off, 5 is the most sensitive.</summary>
    public DeviceSetting MotionSensitivity { get; }

    /// <summary>How motion is sent to the controller: as Basic Set (the factory setting) or as a Binary Sensor report.</summary>
    public DeviceSetting MotionReportType { get; }

    /// <summary>Seconds the sensor stays awake after a wake-up before it sleeps again (battery only).</summary>
    public DeviceSetting WakeUpTimeout { get; }

    /// <summary>Whether the sensor runs on USB power or on battery (read-only).</summary>
    public DeviceSetting PowerMode { get; }

    /// <summary>Whether the sensor is asleep or awake (read-only).</summary>
    public DeviceSetting SleepState { get; }

    /// <summary>Battery level at which the sensor reports a low battery.</summary>
    public DeviceSetting LowBatteryThreshold { get; }

    /// <summary>Report only when the defined threshold is exceeded.</summary>
    public DeviceSetting SelectiveReporting { get; }

    /// <summary>Temperature change that is reported at once when selective reporting (40) is on (0.1 °C/°F steps). Depends on the firmware; null when it is not known yet or the device does not have it.</summary>
    public DeviceSetting? TemperatureChangeThreshold => Find(nameof(TemperatureChangeThreshold));

    /// <summary>Unit of the temperature threshold. Depends on the firmware; null when it is not known yet or the device does not have it.</summary>
    public DeviceSetting? TemperatureChangeUnit => Find(nameof(TemperatureChangeUnit));

    /// <summary>Humidity change that is reported at once when selective reporting (40) is on.</summary>
    public DeviceSetting HumidityChangeThreshold { get; }

    /// <summary>Light change that is reported at once when selective reporting (40) is on.</summary>
    public DeviceSetting LuminanceChangeThreshold { get; }

    /// <summary>Battery change that is reported at once when selective reporting (40) is on.</summary>
    public DeviceSetting BatteryChangeThreshold { get; }

    /// <summary>UV change that is reported at once when selective reporting (40) is on.</summary>
    public DeviceSetting UltravioletChangeThreshold { get; }

    /// <summary>Send an alarm when the temperature drops below -15 °C.</summary>
    public DeviceSetting LowTemperatureAlarm { get; }

    /// <summary>Report when the temperature goes below its limit (parameters 49-56).</summary>
    public DeviceSetting ReportTemperatureBelowLimit { get; }

    /// <summary>Report when the humidity goes below its limit (parameters 49-56).</summary>
    public DeviceSetting ReportHumidityBelowLimit { get; }

    /// <summary>Report when the light goes below its limit (parameters 49-56).</summary>
    public DeviceSetting ReportLuminanceBelowLimit { get; }

    /// <summary>Report when the UV goes below its limit (parameters 49-56).</summary>
    public DeviceSetting ReportUltravioletBelowLimit { get; }

    /// <summary>Report when the temperature goes above its limit (parameters 49-56).</summary>
    public DeviceSetting ReportTemperatureAboveLimit { get; }

    /// <summary>Report when the humidity goes above its limit (parameters 49-56).</summary>
    public DeviceSetting ReportHumidityAboveLimit { get; }

    /// <summary>Report when the light goes above its limit (parameters 49-56).</summary>
    public DeviceSetting ReportLuminanceAboveLimit { get; }

    /// <summary>Report when the UV goes above its limit (parameters 49-56).</summary>
    public DeviceSetting ReportUltravioletAboveLimit { get; }

    /// <summary>Unit of the upper temperature limit. Depends on the firmware; null when it is not known yet or the device does not have it.</summary>
    public DeviceSetting? UpperTemperatureLimitUnit => Find(nameof(UpperTemperatureLimitUnit));

    /// <summary>Upper temperature limit for the limit reports (parameter 48), in 0.1 °C/°F. Depends on the firmware; null when it is not known yet or the device does not have it.</summary>
    public DeviceSetting? UpperTemperatureLimit => Find(nameof(UpperTemperatureLimit));

    /// <summary>Unit of the lower temperature limit. Depends on the firmware; null when it is not known yet or the device does not have it.</summary>
    public DeviceSetting? LowerTemperatureLimitUnit => Find(nameof(LowerTemperatureLimitUnit));

    /// <summary>Lower temperature limit for the limit reports (parameter 48), in 0.1 °C/°F. Depends on the firmware; null when it is not known yet or the device does not have it.</summary>
    public DeviceSetting? LowerTemperatureLimit => Find(nameof(LowerTemperatureLimit));

    /// <summary>Upper humidity limit for the limit reports (parameter 48).</summary>
    public DeviceSetting UpperHumidityLimit { get; }

    /// <summary>Lower humidity limit for the limit reports (parameter 48).</summary>
    public DeviceSetting LowerHumidityLimit { get; }

    /// <summary>Upper light limit for the limit reports (parameter 48).</summary>
    public DeviceSetting UpperLuminanceLimit { get; }

    /// <summary>Lower light limit for the limit reports (parameter 48).</summary>
    public DeviceSetting LowerLuminanceLimit { get; }

    /// <summary>Upper UV limit for the limit reports (parameter 48).</summary>
    public DeviceSetting UpperUltravioletLimit { get; }

    /// <summary>Lower UV limit for the limit reports (parameter 48).</summary>
    public DeviceSetting LowerUltravioletLimit { get; }

    /// <summary>Defines the difference below or above the upper/lower limit after which the limit is reenabled.</summary>
    public DeviceSetting TemperatureRecoverLimit { get; }

    /// <summary>Unit of the temperature recover limit.</summary>
    public DeviceSetting TemperatureRecoverLimitUnit { get; }

    /// <summary>How far the humidity must come back inside its limit before the next limit report.</summary>
    public DeviceSetting HumidityRecoverLimit { get; }

    /// <summary>How far the light must come back inside its limit before the next limit report.</summary>
    public DeviceSetting LuminanceRecoverLimit { get; }

    /// <summary>How far the UV must come back inside its limit before the next limit report.</summary>
    public DeviceSetting UltravioletRecoverLimit { get; }

    /// <summary>Temperature limit status as the sensor keeps it.</summary>
    public DeviceSetting TemperatureBelowLowerLimit { get; }

    /// <summary>Temperature limit status as the sensor keeps it.</summary>
    public DeviceSetting TemperatureAboveLowerLimit { get; }

    /// <summary>Humidity limit status as the sensor keeps it.</summary>
    public DeviceSetting HumidityBelowLowerLimit { get; }

    /// <summary>Humidity limit status as the sensor keeps it.</summary>
    public DeviceSetting HumidityAboveLowerLimit { get; }

    /// <summary>Light limit status as the sensor keeps it.</summary>
    public DeviceSetting LuminanceBelowLowerLimit { get; }

    /// <summary>Light limit status as the sensor keeps it.</summary>
    public DeviceSetting LuminanceAboveLowerLimit { get; }

    /// <summary>Uv limit status as the sensor keeps it.</summary>
    public DeviceSetting UltravioletBelowLowerLimit { get; }

    /// <summary>Uv limit status as the sensor keeps it.</summary>
    public DeviceSetting UltravioletAboveLowerLimit { get; }

    /// <summary>Whether the LED blinks on motion and other events. Depends on the firmware; null when it is not known yet or the device does not have it.</summary>
    public DeviceSetting? LedBlinking => Find(nameof(LedBlinking));

    /// <summary>Include the battery in the timed reports of group 1 (the lifeline: the controller).</summary>
    public DeviceSetting Group1Battery { get; }

    /// <summary>Include the UV in the timed reports of group 1 (the lifeline: the controller).</summary>
    public DeviceSetting Group1Ultraviolet { get; }

    /// <summary>Include the temperature in the timed reports of group 1 (the lifeline: the controller).</summary>
    public DeviceSetting Group1Temperature { get; }

    /// <summary>Include the humidity in the timed reports of group 1 (the lifeline: the controller).</summary>
    public DeviceSetting Group1Humidity { get; }

    /// <summary>Include the light in the timed reports of group 1 (the lifeline: the controller).</summary>
    public DeviceSetting Group1Luminance { get; }

    /// <summary>Include the battery in the timed reports of group 2.</summary>
    public DeviceSetting Group2Battery { get; }

    /// <summary>Include the UV in the timed reports of group 2.</summary>
    public DeviceSetting Group2Ultraviolet { get; }

    /// <summary>Include the temperature in the timed reports of group 2.</summary>
    public DeviceSetting Group2Temperature { get; }

    /// <summary>Include the humidity in the timed reports of group 2.</summary>
    public DeviceSetting Group2Humidity { get; }

    /// <summary>Include the light in the timed reports of group 2.</summary>
    public DeviceSetting Group2Luminance { get; }

    /// <summary>Include the battery in the timed reports of group 3.</summary>
    public DeviceSetting Group3Battery { get; }

    /// <summary>Include the UV in the timed reports of group 3.</summary>
    public DeviceSetting Group3Ultraviolet { get; }

    /// <summary>Include the temperature in the timed reports of group 3.</summary>
    public DeviceSetting Group3Temperature { get; }

    /// <summary>Include the humidity in the timed reports of group 3.</summary>
    public DeviceSetting Group3Humidity { get; }

    /// <summary>Include the light in the timed reports of group 3.</summary>
    public DeviceSetting Group3Luminance { get; }

    /// <summary>Unit of the temperature in the timed reports.</summary>
    public DeviceSetting TemperatureUnit { get; }

    /// <summary>Write 1 to set parameters 101-103 back to their defaults.</summary>
    public DeviceSetting ResetReportGroups { get; }

    /// <summary>Seconds between the timed reports of group 1 (the lifeline: the controller).</summary>
    public DeviceSetting Group1Interval { get; }

    /// <summary>Seconds between the timed reports of group 2.</summary>
    public DeviceSetting Group2Interval { get; }

    /// <summary>Seconds between the timed reports of group 3.</summary>
    public DeviceSetting Group3Interval { get; }

    /// <summary>Write 1 to set parameters 111-113 back to their defaults.</summary>
    public DeviceSetting ResetReportIntervals { get; }

    /// <summary>Unit of the temperature offset.</summary>
    public DeviceSetting TemperatureCalibrationUnit { get; }

    /// <summary>Offset added to the measured temperature, in 0.1 °C/°F.</summary>
    public DeviceSetting TemperatureCalibration { get; }

    /// <summary>Offset added to the measured humidity.</summary>
    public DeviceSetting HumidityCalibration { get; }

    /// <summary>Offset added to the measured light level.</summary>
    public DeviceSetting LuminanceCalibration { get; }

    /// <summary>Offset added to the measured UV index.</summary>
    public DeviceSetting UltravioletCalibration { get; }

    /// <summary>When enabled, the sensor ignores every configuration change.</summary>
    public DeviceSetting LockConfiguration { get; }

    /// <summary>Write 1 to set all parameters back to their defaults. 1431655765 resets the sensor to factory settings and removes it from the network.</summary>
    public DeviceSetting FactoryReset { get; }
}
