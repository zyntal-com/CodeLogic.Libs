using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Wintop;

// Parameters from the zwave-js device database (0x0097/mini_keypad_rfid.json), MIT license.

/// <summary>The settings of the Wintop Mini Keypad RFID.</summary>
public class MiniKeypadRfidSettings : DeviceSettings
{
    private static readonly SettingGroup Feedback = new("wintop_minikeypad/feedback", "Sound and light feedback") { Order = 10 };

    /// <summary>Creates the settings.</summary>
    public MiniKeypadRfidSettings()
    {
        ResetToDefault = Add(new DeviceSetting(nameof(ResetToDefault), new ZWaveParameter(1) { IsUnsigned = true })
        {
            Group = SettingGroups.General,
            Label = "Set to Default",
            Description = "Set all configuration to factory settings",
            Min = 0,
            Max = 255,
            Default = 0,
            Options = new Dictionary<long, string> { [255] = "Reset to default factory" },
        });
        FeedbackTime = Add(new DeviceSetting(nameof(FeedbackTime), new ZWaveParameter(2) { IsUnsigned = true })
        {
            Group = Feedback,
            Label = "Feedback Time",
            Description = "The time the beep is automatically turned off in seconds.",
            Default = 15,
            Options = new Dictionary<long, string> { [255] = "Endless", [0] = "Disabled" },
            OnlyOptions = true,
        });
        FeedbackTimeout = Add(new DeviceSetting(nameof(FeedbackTimeout), new ZWaveParameter(3))
        {
            Group = Feedback,
            Label = "Feedback Timeout",
            Description = "Timeout beep",
            Min = -128,
            Max = 127,
            Default = 0,
        });
        FeedbackBeepsPerSecond = Add(new DeviceSetting(nameof(FeedbackBeepsPerSecond), new ZWaveParameter(4))
        {
            Group = Feedback,
            Label = "Feedback Beeps Per Second",
            Description = "The number of beeps per second. Every beep is fixed about 10ms.",
            Min = -128,
            Max = 127,
            Default = 2,
            Unit = "ms",
        });
        OperatingMode = Add(new DeviceSetting(nameof(OperatingMode), new ZWaveParameter(5))
        {
            Group = SettingGroups.General,
            Label = "Operating Mode",
            Description = "Normal (1): the keypad sleeps between key presses. 3 keeps the radio on, which drains the batteries fast.",
            Default = 1,
            Options = new Dictionary<long, string> { [1] = "Normal operating mode", [2] = "Normal operating mode (Like 1)", [3] = "Z-Wave chip is always on to request" },
            OnlyOptions = true,
            Recommended = new(1, "DeviceProtocols keeps commands for a sleeping keypad and sends them when it wakes, so the radio does not need to stay on."),
        });
        WakeUpInterval = Add(new DeviceSetting(nameof(WakeUpInterval), new ZWaveValue(WakeUpCc.WakeUpInterval))
        {
            Group = SettingGroups.General,
            Label = "Wake up interval",
            Description = "Seconds between wake-ups. Changes and readings wait for the next one.",
            Unit = "seconds",
            Recommended = new(7200, "The battery level is refreshed and queued changes arrive every 2 hours, also without a key press."),
        });
    }

    /// <summary>Set all configuration to factory settings.</summary>
    public DeviceSetting ResetToDefault { get; }

    /// <summary>The time the beep is automatically turned off in seconds.</summary>
    public DeviceSetting FeedbackTime { get; }

    /// <summary>Timeout beep.</summary>
    public DeviceSetting FeedbackTimeout { get; }

    /// <summary>The number of beeps per second. Every beep is fixed about 10ms.</summary>
    public DeviceSetting FeedbackBeepsPerSecond { get; }

    /// <summary>Normal (1): the keypad sleeps between key presses. 3 keeps the radio on, which drains the batteries fast.</summary>
    public DeviceSetting OperatingMode { get; }

    /// <summary>Seconds between wake-ups.</summary>
    public DeviceSetting WakeUpInterval { get; }
}
