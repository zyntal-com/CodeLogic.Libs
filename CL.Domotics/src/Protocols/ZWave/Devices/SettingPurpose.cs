namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>
/// What a setting is for, the same for every device (<see cref="DeviceSetting.Purpose"/>), so that an application finds e.g. the
/// auto-off timer of any device with <see cref="DeviceSettings.For"/>. The names are those of zwave-js; a part after a dot narrows one down.
/// </summary>
public static class SettingPurpose
{
    /// <summary>What it does when the power comes back.</summary>
    public const string StateAfterPowerFailure = "state_after_power_failure";
    /// <summary>Turns off by itself after a while.</summary>
    public const string AutoOff = "timer.auto_off";
    /// <summary>Turns on by itself after a while.</summary>
    public const string AutoOn = "timer.auto_on";
    /// <summary>Speed of dimming.</summary>
    public const string RampRate = "ramp_rate";
    /// <summary>How long dimming takes in all.</summary>
    public const string DimmingDuration = "dimming_duration";
    /// <summary>How long dimming up takes in all.</summary>
    public const string DimmingDurationUp = "dimming_duration_up";
    /// <summary>How long dimming down takes in all.</summary>
    public const string DimmingDurationDown = "dimming_duration_down";
    /// <summary>Lowest brightness.</summary>
    public const string MinimumBrightness = "minimum_brightness";
    /// <summary>Highest brightness.</summary>
    public const string MaximumBrightness = "maximum_brightness";
    /// <summary>Which side is up.</summary>
    public const string Orientation = "orientation";
    /// <summary>How easily motion is seen.</summary>
    public const string MotionSensitivity = "motion_sensitivity";
    /// <summary>How long after the last motion there is none.</summary>
    public const string MotionClearDelay = "motion_clear_delay";
    /// <summary>How long motion is not looked for after it was seen.</summary>
    public const string MotionRetriggerInterval = "motion_retrigger_interval";
    /// <summary>Correction of a sensor, e.g. <c>calibration.temperature</c>.</summary>
    public const string Calibration = "calibration";
    /// <summary>Turns off at too much power.</summary>
    public const string OverloadProtection = "overload_protection";
    /// <summary>How big a change is reported, e.g. <c>reporting_threshold.power</c>.</summary>
    public const string ReportingThreshold = "reporting_threshold";
    /// <summary>How often it reports, e.g. <c>reporting_interval.temperature</c>.</summary>
    public const string ReportingInterval = "reporting_interval";
}
