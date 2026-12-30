using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Aeotec;

// Parameters from the zwave-js device database (0x0086/zw100.json), MIT license.

/// <summary>The settings of the Aeotec MultiSensor 6 (ZW100).</summary>
public class MultiSensor6Settings : DeviceSettings
{
    private static readonly SettingGroup PirSensor = new("aeotec_multisensor6/pir", "PIR motion sensor") { Order = 10 };
    private static readonly SettingGroup AutomaticReports = new("aeotec_multisensor6/reports", "Automatic reports") { Order = 30 };
    private static readonly SettingGroup TemperatureAlerts = new("aeotec_multisensor6/temperature_alerts", "Temperature alerts") { Order = 40 };
    private static readonly SettingGroup HumidityAlerts = new("aeotec_multisensor6/humidity_alerts", "Humidity alerts") { Order = 50 };
    private static readonly SettingGroup LightAlerts = new("aeotec_multisensor6/light_alerts", "Light level alerts") { Order = 60 };
    private static readonly SettingGroup UvAlerts = new("aeotec_multisensor6/uv_alerts", "UV alerts") { Order = 70 };
    private static readonly SettingGroup Calibration = new("aeotec_multisensor6/calibration", "Sensor calibration") { Order = 80 };
    private static readonly SettingGroup BatteryLevel = new("aeotec_multisensor6/battery", "Battery") { Order = 90 };
    private static readonly SettingGroup Reset = new("aeotec_multisensor6/reset", "Reset") { Order = 100 };

    /// <summary>Creates the settings.</summary>
    public MultiSensor6Settings()
    {
        StayAwakeAfterPowerOn = Add(new DeviceSetting(nameof(StayAwakeAfterPowerOn), new ZWaveParameter(2) { IsUnsigned = true })
        {
            Group = SettingGroups.General,
            Label = "Wake Device for 10 minutes After Power On",
            Description = "Stay awake for 10 minutes after the batteries are inserted, so the sensor can be set up without waking it by hand.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        MotionTimeout = Add(new DeviceSetting(nameof(MotionTimeout), new ZWaveParameter(3, 2))
        {
            Group = PirSensor,
            Label = "PIR Sensor Timeout",
            Description = "Seconds without motion before the sensor reports that the motion has ended.",
            Min = 10,
            Max = 3600,
            Default = 240,
        });
        MotionSensitivity = Add(new DeviceSetting(nameof(MotionSensitivity), new ZWaveParameter(4))
        {
            Group = PirSensor,
            Label = "PIR Sensitivity",
            Description = "Motion sensitivity: 0 turns motion detection off, 5 is the most sensitive.",
            Min = 0,
            Max = 5,
            Default = 5,
        });
        MotionReportType = Add(new DeviceSetting(nameof(MotionReportType), new ZWaveParameter(5) { IsUnsigned = true })
        {
            Group = PirSensor,
            Label = "Motion Sensor Report Type to Send",
            Description = "How motion is sent to the controller: as Basic Set (the factory setting) or as a Binary Sensor report.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Basic CC Report", [2] = "Binary Sensor CC Report" },
            OnlyOptions = true,
            Recommended = new(2, "Binary Sensor reports are the standard sensor report: motion shows as a sensor state and does not depend on the Basic Set fix."),
        });
        WakeUpTimeout = Add(new DeviceSetting(nameof(WakeUpTimeout), new ZWaveParameter(8) { IsUnsigned = true, FirmwareMin = new Version(1, 8) })
        {
            Group = SettingGroups.General,
            Label = "Wake Up Timeout",
            Description = "Seconds the sensor stays awake after a wake-up before it sleeps again (battery only).",
            Min = 8,
            Max = 127,
            Default = 15,
            Unit = "seconds",
        });
        PowerMode = Add(new DeviceSetting(nameof(PowerMode), new ZWaveParameter(9, 2, BitMask: 0xFF00) { IsUnsigned = true })
        {
            Group = SettingGroups.General,
            Label = "Current Power Mode",
            Description = "Whether the sensor runs on USB power or on battery (read-only).",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "USB Power", [1] = "Battery" },
            OnlyOptions = true,
        });
        SleepState = Add(new DeviceSetting(nameof(SleepState), new ZWaveParameter(9, 2, BitMask: 0xFF))
        {
            Group = SettingGroups.General,
            Label = "Sleep State",
            Description = "Whether the sensor is asleep or awake (read-only).",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "Asleep", [1] = "Awake", [2] = "Always awake on USB power" },
            OnlyOptions = true,
        });
        LowBatteryThreshold = Add(new DeviceSetting(nameof(LowBatteryThreshold), new ZWaveParameter(39) { IsUnsigned = true })
        {
            Group = BatteryLevel,
            Label = "Low Battery Threshold",
            Description = "Battery level at which the sensor reports a low battery.",
            Min = 10,
            Max = 50,
            Default = 20,
            Unit = "%",
        });
        SelectiveReporting = Add(new DeviceSetting(nameof(SelectiveReporting), new ZWaveParameter(40) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Selective Reporting",
            Description = "Report only when the defined threshold is exceeded",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(TemperatureChangeThreshold), new ZWaveParameter(41, 2, BitMask: 0xFFFF) { FirmwareMax = new Version(1, 6) })
        {
            Group = TemperatureAlerts,
            Label = "Temperature Change Threshold",
            Description = "Temperature change that is reported at once when selective reporting (40) is on (0.1 °C/°F steps).",
            Min = 10,
            Max = 2120,
            Default = 200,
        });
        Add(new DeviceSetting(nameof(TemperatureChangeUnit), new ZWaveParameter(41, 3, BitMask: 0xF) { FirmwareMin = new Version(1, 7), FirmwareMax = new Version(1, 9) })
        {
            Group = TemperatureAlerts,
            Label = "Temperature Threshold Unit",
            Description = "Unit of the temperature threshold.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(TemperatureChangeThreshold), new ZWaveParameter(41, 3, BitMask: 0xFFFF00) { FirmwareMin = new Version(1, 7), FirmwareMax = new Version(1, 9) })
        {
            Group = TemperatureAlerts,
            Label = "Temperature Change Threshold",
            Description = "Temperature change that is reported at once when selective reporting (40) is on (0.1 °C/°F steps).",
            Min = 10,
            Max = 2120,
            Default = 20,
            Unit = "0.1 °C/°F",
        });
        Add(new DeviceSetting(nameof(TemperatureChangeUnit), new ZWaveParameter(41, 4, BitMask: 0xF00) { FirmwareMin = new Version(1, 10) })
        {
            Group = TemperatureAlerts,
            Label = "Temperature Threshold Unit",
            Description = "Unit of the temperature threshold.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(TemperatureChangeThreshold), new ZWaveParameter(41, 4, BitMask: 0xFFFF0000) { FirmwareMin = new Version(1, 10) })
        {
            Group = TemperatureAlerts,
            Label = "Temperature Change Threshold",
            Description = "Temperature change that is reported at once when selective reporting (40) is on (0.1 °C/°F steps).",
            Min = 10,
            Max = 2120,
            Default = 20,
            Unit = "0.1 °C/°F",
        });
        HumidityChangeThreshold = Add(new DeviceSetting(nameof(HumidityChangeThreshold), new ZWaveParameter(42) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Humidity Change Threshold",
            Description = "Humidity change that is reported at once when selective reporting (40) is on.",
            Min = 1,
            Max = 100,
            Default = 10,
            Unit = "%",
        });
        LuminanceChangeThreshold = Add(new DeviceSetting(nameof(LuminanceChangeThreshold), new ZWaveParameter(43, 2))
        {
            Group = LightAlerts,
            Label = "Luminance Change Threshold",
            Description = "Light change that is reported at once when selective reporting (40) is on.",
            Min = 1,
            Max = 1000,
            Default = 100,
            Unit = "lux",
        });
        BatteryChangeThreshold = Add(new DeviceSetting(nameof(BatteryChangeThreshold), new ZWaveParameter(44) { IsUnsigned = true })
        {
            Group = BatteryLevel,
            Label = "Battery Level Threshold",
            Description = "Battery change that is reported at once when selective reporting (40) is on.",
            Min = 1,
            Max = 100,
            Default = 10,
            Unit = "%",
        });
        UltravioletChangeThreshold = Add(new DeviceSetting(nameof(UltravioletChangeThreshold), new ZWaveParameter(45))
        {
            Group = UvAlerts,
            Label = "Ultraviolet Change Threshold",
            Description = "UV change that is reported at once when selective reporting (40) is on.",
            Min = 1,
            Max = 11,
            Default = 2,
        });
        LowTemperatureAlarm = Add(new DeviceSetting(nameof(LowTemperatureAlarm), new ZWaveParameter(46) { IsUnsigned = true })
        {
            Group = TemperatureAlerts,
            Label = "Low Temperature Alarm (-15 °C)",
            Description = "Send an alarm when the temperature drops below -15 °C.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportTemperatureBelowLimit = Add(new DeviceSetting(nameof(ReportTemperatureBelowLimit), new ZWaveParameter(48, BitMask: 0x1) { IsUnsigned = true })
        {
            Group = TemperatureAlerts,
            Label = "Report Below Temperature Threshold",
            Description = "Report when the temperature goes below its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportHumidityBelowLimit = Add(new DeviceSetting(nameof(ReportHumidityBelowLimit), new ZWaveParameter(48, BitMask: 0x2) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Report Below Humidity Threshold",
            Description = "Report when the humidity goes below its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportLuminanceBelowLimit = Add(new DeviceSetting(nameof(ReportLuminanceBelowLimit), new ZWaveParameter(48, BitMask: 0x4) { IsUnsigned = true })
        {
            Group = LightAlerts,
            Label = "Report Below Luminance Threshold",
            Description = "Report when the light goes below its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportUltravioletBelowLimit = Add(new DeviceSetting(nameof(ReportUltravioletBelowLimit), new ZWaveParameter(48, BitMask: 0x8) { IsUnsigned = true })
        {
            Group = UvAlerts,
            Label = "Report Below Ultraviolet Threshold",
            Description = "Report when the UV goes below its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportTemperatureAboveLimit = Add(new DeviceSetting(nameof(ReportTemperatureAboveLimit), new ZWaveParameter(48, BitMask: 0x10) { IsUnsigned = true })
        {
            Group = TemperatureAlerts,
            Label = "Report Above Temperature Threshold",
            Description = "Report when the temperature goes above its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportHumidityAboveLimit = Add(new DeviceSetting(nameof(ReportHumidityAboveLimit), new ZWaveParameter(48, BitMask: 0x20) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Report Above Humidity Threshold",
            Description = "Report when the humidity goes above its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportLuminanceAboveLimit = Add(new DeviceSetting(nameof(ReportLuminanceAboveLimit), new ZWaveParameter(48, BitMask: 0x40) { IsUnsigned = true })
        {
            Group = LightAlerts,
            Label = "Report Above Luminance Threshold",
            Description = "Report when the light goes above its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        ReportUltravioletAboveLimit = Add(new DeviceSetting(nameof(ReportUltravioletAboveLimit), new ZWaveParameter(48, BitMask: 0x80) { IsUnsigned = true })
        {
            Group = UvAlerts,
            Label = "Report Above Ultraviolet Threshold",
            Description = "Report when the UV goes above its limit (parameters 49-56).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(UpperTemperatureLimitUnit), new ZWaveParameter(49, 3, BitMask: 0xFF) { FirmwareMax = new Version(1, 9) })
        {
            Group = TemperatureAlerts,
            Label = "Upper Temperature Limit Unit",
            Description = "Unit of the upper temperature limit.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(UpperTemperatureLimit), new ZWaveParameter(49, 3, BitMask: 0xFFFF00) { FirmwareMax = new Version(1, 9) })
        {
            Group = TemperatureAlerts,
            Label = "Upper Temperature Limit",
            Description = "Upper temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Min = -400,
            Max = 2120,
            Default = 280,
            Unit = "0.1 °C/°F",
        });
        Add(new DeviceSetting(nameof(UpperTemperatureLimitUnit), new ZWaveParameter(49, 4, BitMask: 0xF00) { FirmwareMin = new Version(1, 10) })
        {
            Group = TemperatureAlerts,
            Label = "Upper Temperature Limit Unit",
            Description = "Unit of the upper temperature limit.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(UpperTemperatureLimit), new ZWaveParameter(49, 4, BitMask: 0xFFFF0000) { FirmwareMin = new Version(1, 10) })
        {
            Group = TemperatureAlerts,
            Label = "Upper Temperature Limit",
            Description = "Upper temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Min = -400,
            Max = 2120,
            Default = 280,
            Unit = "0.1 °C/°F",
        });
        Add(new DeviceSetting(nameof(LowerTemperatureLimitUnit), new ZWaveParameter(50, 3, BitMask: 0xFF) { FirmwareMax = new Version(1, 9) })
        {
            Group = TemperatureAlerts,
            Label = "Lower Temperature Limit Unit",
            Description = "Unit of the lower temperature limit.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(LowerTemperatureLimit), new ZWaveParameter(50, 3, BitMask: 0xFFFF00) { FirmwareMax = new Version(1, 9) })
        {
            Group = TemperatureAlerts,
            Label = "Lower Temperature Limit",
            Description = "Lower temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Min = -400,
            Max = 2120,
            Default = 0,
            Unit = "0.1 °C/°F",
        });
        Add(new DeviceSetting(nameof(LowerTemperatureLimitUnit), new ZWaveParameter(50, 4, BitMask: 0xF00) { FirmwareMin = new Version(1, 10) })
        {
            Group = TemperatureAlerts,
            Label = "Lower Temperature Limit Unit",
            Description = "Unit of the lower temperature limit.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(LowerTemperatureLimit), new ZWaveParameter(50, 4, BitMask: 0xFFFF0000) { FirmwareMin = new Version(1, 10) })
        {
            Group = TemperatureAlerts,
            Label = "Lower Temperature Limit",
            Description = "Lower temperature limit for the limit reports (parameter 48), in 0.1 °C/°F.",
            Min = -400,
            Max = 2120,
            Default = 0,
            Unit = "0.1 °C/°F",
        });
        UpperHumidityLimit = Add(new DeviceSetting(nameof(UpperHumidityLimit), new ZWaveParameter(51) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Upper Humidity Limit",
            Description = "Upper humidity limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 100,
            Default = 60,
            Unit = "%",
        });
        LowerHumidityLimit = Add(new DeviceSetting(nameof(LowerHumidityLimit), new ZWaveParameter(52) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Lower Humidity Limit",
            Description = "Lower humidity limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 100,
            Default = 50,
            Unit = "%",
        });
        UpperLuminanceLimit = Add(new DeviceSetting(nameof(UpperLuminanceLimit), new ZWaveParameter(53, 2))
        {
            Group = LightAlerts,
            Label = "Upper Lighting Limit",
            Description = "Upper light limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 30000,
            Default = 1000,
            Unit = "lux",
        });
        LowerLuminanceLimit = Add(new DeviceSetting(nameof(LowerLuminanceLimit), new ZWaveParameter(54, 2))
        {
            Group = LightAlerts,
            Label = "Lower Lighting Limit",
            Description = "Lower light limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 30000,
            Default = 100,
            Unit = "lux",
        });
        UpperUltravioletLimit = Add(new DeviceSetting(nameof(UpperUltravioletLimit), new ZWaveParameter(55))
        {
            Group = UvAlerts,
            Label = "Upper Ultraviolet Limit",
            Description = "Upper UV limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 11,
            Default = 8,
        });
        LowerUltravioletLimit = Add(new DeviceSetting(nameof(LowerUltravioletLimit), new ZWaveParameter(56))
        {
            Group = UvAlerts,
            Label = "Lower Ultraviolet Limit",
            Description = "Lower UV limit for the limit reports (parameter 48).",
            Min = 0,
            Max = 11,
            Default = 4,
        });
        TemperatureRecoverLimit = Add(new DeviceSetting(nameof(TemperatureRecoverLimit), new ZWaveParameter(57, 2, BitMask: 0xFF00) { IsUnsigned = true })
        {
            Group = TemperatureAlerts,
            Label = "Temperature Recover Limit",
            Description = "Defines the difference below or above the upper/lower limit after which the limit is reenabled",
            Min = 1,
            Max = 255,
            Default = 20,
        });
        TemperatureRecoverLimitUnit = Add(new DeviceSetting(nameof(TemperatureRecoverLimitUnit), new ZWaveParameter(57, 2, BitMask: 0xFF))
        {
            Group = TemperatureAlerts,
            Label = "Recover Limit Temperature Unit",
            Description = "Unit of the temperature recover limit.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Celsius", [1] = "Fahrenheit" },
            OnlyOptions = true,
        });
        HumidityRecoverLimit = Add(new DeviceSetting(nameof(HumidityRecoverLimit), new ZWaveParameter(58) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Humidity Recover Limit",
            Description = "How far the humidity must come back inside its limit before the next limit report.",
            Min = 1,
            Max = 50,
            Default = 5,
            Unit = "%",
        });
        LuminanceRecoverLimit = Add(new DeviceSetting(nameof(LuminanceRecoverLimit), new ZWaveParameter(59) { IsUnsigned = true })
        {
            Group = LightAlerts,
            Label = "Lighting Recover Limit",
            Description = "How far the light must come back inside its limit before the next limit report.",
            Min = 10,
            Max = 255,
            Default = 100,
            Unit = "lux",
        });
        UltravioletRecoverLimit = Add(new DeviceSetting(nameof(UltravioletRecoverLimit), new ZWaveParameter(60) { IsUnsigned = true })
        {
            Group = UvAlerts,
            Label = "Ultraviolet Recover Limit",
            Description = "How far the UV must come back inside its limit before the next limit report.",
            Min = 1,
            Max = 5,
            Default = 2,
        });
        TemperatureBelowLowerLimit = Add(new DeviceSetting(nameof(TemperatureBelowLowerLimit), new ZWaveParameter(61, BitMask: 0x1) { IsUnsigned = true })
        {
            Group = TemperatureAlerts,
            Label = "Temperature: Below Lower Limit",
            Description = "Temperature limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        TemperatureAboveLowerLimit = Add(new DeviceSetting(nameof(TemperatureAboveLowerLimit), new ZWaveParameter(61, BitMask: 0x10) { IsUnsigned = true })
        {
            Group = TemperatureAlerts,
            Label = "Temperature: Above Lower Limit",
            Description = "Temperature limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        HumidityBelowLowerLimit = Add(new DeviceSetting(nameof(HumidityBelowLowerLimit), new ZWaveParameter(61, BitMask: 0x2) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Humidity: Below Lower Limit",
            Description = "Humidity limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        HumidityAboveLowerLimit = Add(new DeviceSetting(nameof(HumidityAboveLowerLimit), new ZWaveParameter(61, BitMask: 0x20) { IsUnsigned = true })
        {
            Group = HumidityAlerts,
            Label = "Humidity: Above Lower Limit",
            Description = "Humidity limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        LuminanceBelowLowerLimit = Add(new DeviceSetting(nameof(LuminanceBelowLowerLimit), new ZWaveParameter(61, BitMask: 0x4) { IsUnsigned = true })
        {
            Group = LightAlerts,
            Label = "Luminance: Below Lower Limit",
            Description = "Light limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        LuminanceAboveLowerLimit = Add(new DeviceSetting(nameof(LuminanceAboveLowerLimit), new ZWaveParameter(61, BitMask: 0x40) { IsUnsigned = true })
        {
            Group = LightAlerts,
            Label = "Luminance: Above Lower Limit",
            Description = "Light limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        UltravioletBelowLowerLimit = Add(new DeviceSetting(nameof(UltravioletBelowLowerLimit), new ZWaveParameter(61, BitMask: 0x8) { IsUnsigned = true })
        {
            Group = UvAlerts,
            Label = "Ultraviolet: Below Lower Limit",
            Description = "Uv limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        UltravioletAboveLowerLimit = Add(new DeviceSetting(nameof(UltravioletAboveLowerLimit), new ZWaveParameter(61, BitMask: 0x80) { IsUnsigned = true })
        {
            Group = UvAlerts,
            Label = "Ultraviolet: Above Lower Limit",
            Description = "Uv limit status as the sensor keeps it.",
            Default = 0,
            IsReadOnly = true,
            Options = new Dictionary<long, string> { [0] = "False", [1] = "True" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(LedBlinking), new ZWaveParameter(81) { IsUnsigned = true, FirmwareMin = new Version(1, 8), FirmwareMax = new Version(1, 8) })
        {
            Group = SettingGroups.General,
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(LedBlinking), new ZWaveParameter(81) { IsUnsigned = true, FirmwareMin = new Version(1, 9), FirmwareMax = new Version(1, 9) })
        {
            Group = SettingGroups.General,
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(LedBlinking), new ZWaveParameter(81) { IsUnsigned = true, FirmwareMin = new Version(1, 13) })
        {
            Group = SettingGroups.General,
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable" },
            OnlyOptions = true,
        });
        Add(new DeviceSetting(nameof(LedBlinking), new ZWaveParameter(81) { FirmwareMin = new Version(1, 10), FirmwareMax = new Version(1, 12) })
        {
            Group = SettingGroups.General,
            Label = "LED Blinking",
            Description = "Whether the LED blinks on motion and other events.",
            Default = 1,
            Options = new Dictionary<long, string> { [0] = "Enable", [1] = "Disable (Only when PIR is triggered)", [2] = "Disable completely" },
            OnlyOptions = true,
        });
        Group1Battery = Add(new DeviceSetting(nameof(Group1Battery), new ZWaveParameter(101, 4, BitMask: 0x1) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 1 - Battery",
            Description = "Include the battery in the timed reports of group 1 (the lifeline: the controller).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the battery only changes when DeviceProtocols reads it."),
        });
        Group1Ultraviolet = Add(new DeviceSetting(nameof(Group1Ultraviolet), new ZWaveParameter(101, 4, BitMask: 0x10) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 1 - Ultraviolet",
            Description = "Include the UV in the timed reports of group 1 (the lifeline: the controller).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the UV only changes when DeviceProtocols reads it."),
        });
        Group1Temperature = Add(new DeviceSetting(nameof(Group1Temperature), new ZWaveParameter(101, 4, BitMask: 0x20) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 1 - Temperature",
            Description = "Include the temperature in the timed reports of group 1 (the lifeline: the controller).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the temperature only changes when DeviceProtocols reads it."),
        });
        Group1Humidity = Add(new DeviceSetting(nameof(Group1Humidity), new ZWaveParameter(101, 4, BitMask: 0x40) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 1 - Humidity",
            Description = "Include the humidity in the timed reports of group 1 (the lifeline: the controller).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the humidity only changes when DeviceProtocols reads it."),
        });
        Group1Luminance = Add(new DeviceSetting(nameof(Group1Luminance), new ZWaveParameter(101, 4, BitMask: 0x80) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 1 - Luminance",
            Description = "Include the light in the timed reports of group 1 (the lifeline: the controller).",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(1, "Without it the light only changes when DeviceProtocols reads it."),
        });
        Group2Battery = Add(new DeviceSetting(nameof(Group2Battery), new ZWaveParameter(102, 4, BitMask: 0x1) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 2 - Battery",
            Description = "Include the battery in the timed reports of group 2.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Ultraviolet = Add(new DeviceSetting(nameof(Group2Ultraviolet), new ZWaveParameter(102, 4, BitMask: 0x10) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 2 - Ultraviolet",
            Description = "Include the UV in the timed reports of group 2.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Temperature = Add(new DeviceSetting(nameof(Group2Temperature), new ZWaveParameter(102, 4, BitMask: 0x20) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 2 - Temperature",
            Description = "Include the temperature in the timed reports of group 2.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Humidity = Add(new DeviceSetting(nameof(Group2Humidity), new ZWaveParameter(102, 4, BitMask: 0x40) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 2 - Humidity",
            Description = "Include the humidity in the timed reports of group 2.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group2Luminance = Add(new DeviceSetting(nameof(Group2Luminance), new ZWaveParameter(102, 4, BitMask: 0x80) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 2 - Luminance",
            Description = "Include the light in the timed reports of group 2.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Battery = Add(new DeviceSetting(nameof(Group3Battery), new ZWaveParameter(103, 4, BitMask: 0x1) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 3 - Battery",
            Description = "Include the battery in the timed reports of group 3.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Ultraviolet = Add(new DeviceSetting(nameof(Group3Ultraviolet), new ZWaveParameter(103, 4, BitMask: 0x10) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 3 - Ultraviolet",
            Description = "Include the UV in the timed reports of group 3.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Temperature = Add(new DeviceSetting(nameof(Group3Temperature), new ZWaveParameter(103, 4, BitMask: 0x20) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 3 - Temperature",
            Description = "Include the temperature in the timed reports of group 3.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Humidity = Add(new DeviceSetting(nameof(Group3Humidity), new ZWaveParameter(103, 4, BitMask: 0x40) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 3 - Humidity",
            Description = "Include the humidity in the timed reports of group 3.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        Group3Luminance = Add(new DeviceSetting(nameof(Group3Luminance), new ZWaveParameter(103, 4, BitMask: 0x80) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Report: Group 3 - Luminance",
            Description = "Include the light in the timed reports of group 3.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
        });
        TemperatureUnit = Add(new DeviceSetting(nameof(TemperatureUnit), new ZWaveParameter(64))
        {
            Group = AutomaticReports,
            Label = "Automatic Temperature Reporting Unit",
            Description = "Unit of the temperature in the timed reports.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        ResetReportGroups = Add(new DeviceSetting(nameof(ResetReportGroups), new ZWaveParameter(100) { IsUnsigned = true })
        {
            Group = Reset,
            Label = "Reset Parameters 101-103 to Default Values",
            Description = "Write 1 to set parameters 101-103 back to their defaults.",
            Default = 0,
            IsWriteOnly = true,
            Options = new Dictionary<long, string> { [0] = "Normal Operation", [1] = "Reset" },
            OnlyOptions = true,
        });
        Group1Interval = Add(new DeviceSetting(nameof(Group1Interval), new ZWaveParameter(111, 4) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Reporting Interval: Group 1",
            Description = "Seconds between the timed reports of group 1 (the lifeline: the controller).",
            Min = 1,
            Max = 2678400,
            Default = 600,
            Unit = "seconds",
            Recommended = new(600, "Fresh readings every 10 minutes. On battery a longer interval (3600) saves battery."),
        });
        Group2Interval = Add(new DeviceSetting(nameof(Group2Interval), new ZWaveParameter(112, 4) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Reporting Interval: Group 2",
            Description = "Seconds between the timed reports of group 2.",
            Min = 1,
            Max = 2678400,
            Default = 600,
            Unit = "seconds",
        });
        Group3Interval = Add(new DeviceSetting(nameof(Group3Interval), new ZWaveParameter(113, 4) { IsUnsigned = true })
        {
            Group = AutomaticReports,
            Label = "Automatic Reporting Interval: Group 3",
            Description = "Seconds between the timed reports of group 3.",
            Min = 1,
            Max = 2678400,
            Default = 600,
            Unit = "seconds",
        });
        ResetReportIntervals = Add(new DeviceSetting(nameof(ResetReportIntervals), new ZWaveParameter(110) { IsUnsigned = true })
        {
            Group = Reset,
            Label = "Reset Parameters 111-113 to Default Values",
            Description = "Write 1 to set parameters 111-113 back to their defaults.",
            Default = 0,
            IsWriteOnly = true,
            Options = new Dictionary<long, string> { [0] = "Normal Operation", [1] = "Reset" },
            OnlyOptions = true,
        });
        TemperatureCalibrationUnit = Add(new DeviceSetting(nameof(TemperatureCalibrationUnit), new ZWaveParameter(201, 2, BitMask: 0xFF) { FirmwareMin = new Version(1, 6) })
        {
            Group = Calibration,
            Label = "Temperature Calibration Unit",
            Description = "Unit of the temperature offset.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Celsius", [2] = "Fahrenheit" },
            OnlyOptions = true,
        });
        TemperatureCalibration = Add(new DeviceSetting(nameof(TemperatureCalibration), new ZWaveParameter(201, 2, BitMask: 0xFF00) { FirmwareMin = new Version(1, 6) })
        {
            Group = Calibration,
            Label = "Temperature Calibration Offset",
            Description = "Offset added to the measured temperature, in 0.1 °C/°F.",
            Min = -128,
            Max = 127,
            Default = 0,
            Unit = "0.1 °C/°F",
        });
        HumidityCalibration = Add(new DeviceSetting(nameof(HumidityCalibration), new ZWaveParameter(202) { FirmwareMin = new Version(1, 6) })
        {
            Group = Calibration,
            Label = "Humidity Sensor Calibration",
            Description = "Offset added to the measured humidity.",
            Min = -50,
            Max = 50,
            Default = 0,
            Unit = "% rH",
        });
        LuminanceCalibration = Add(new DeviceSetting(nameof(LuminanceCalibration), new ZWaveParameter(203, 2) { FirmwareMin = new Version(1, 6) })
        {
            Group = Calibration,
            Label = "Luminance Sensor Calibration",
            Description = "Offset added to the measured light level.",
            Min = -1000,
            Max = 1000,
            Default = 0,
            Unit = "lux",
        });
        UltravioletCalibration = Add(new DeviceSetting(nameof(UltravioletCalibration), new ZWaveParameter(204) { FirmwareMin = new Version(1, 6) })
        {
            Group = Calibration,
            Label = "Ultraviolet Sensor Calibration",
            Description = "Offset added to the measured UV index.",
            Min = -10,
            Max = 10,
            Default = 0,
        });
        LockConfiguration = Add(new DeviceSetting(nameof(LockConfiguration), new ZWaveParameter(252) { IsUnsigned = true })
        {
            Group = SettingGroups.General,
            Label = "Lock Configuration",
            Description = "When enabled, the sensor ignores every configuration change.",
            Default = 0,
            Options = new Dictionary<long, string> { [0] = "Disable", [1] = "Enable" },
            OnlyOptions = true,
            Recommended = new(0, "A locked configuration ignores every change, including these settings."),
        });
        FactoryReset = Add(new DeviceSetting(nameof(FactoryReset), new ZWaveParameter(255, 4) { IsUnsigned = true })
        {
            Group = Reset,
            Label = "Reset to Factory Default Setting",
            Description = "Write 1 to set all parameters back to their defaults. 1431655765 resets the sensor to factory settings and removes it from the network.",
            Default = 0,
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
