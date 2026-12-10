namespace CL.Zwave.Devices.Compat;

/// <summary>
/// The <c>compat</c> section of a device file: fixes for devices that do not follow the specification. Each option
/// names a kind of mistake, not a device, so every device that makes it uses the same option (zwave-js keeps these
/// as compat flags in its device configuration).
/// </summary>
public sealed record DeviceCompat
{
    /// <summary>No fixes.</summary>
    public static DeviceCompat None { get; } = new();

    /// <summary>How Basic Set commands from the device are read, or null for the default (as a report).</summary>
    public BasicSetMapping? BasicSet { get; init; }

    /// <summary>The number encoding the device accepts in setpoints, or null for the smallest encoding.</summary>
    public FloatEncoding? FloatEncoding { get; init; }

    /// <summary>Whether Supervision may be used with the device. False for devices that claim it but answer it wrongly.</summary>
    public bool Supervision { get; init; } = true;
}

/// <summary>How Basic Set commands from a device are read (zwave-js <c>mapBasicSet</c>).</summary>
public enum BasicSetMapping
{
    /// <summary>As a report of the device's state (default): stored as the Basic current value.</summary>
    Report,

    /// <summary>As a Binary Sensor report, e.g. motion sensors that send Basic Set instead.</summary>
    BinarySensor,

    /// <summary>As an event without state (Basic "event" value), e.g. remotes and buttons.</summary>
    Event,
}

/// <summary>A fixed "precision/scale/size" number encoding (zwave-js <c>overrideFloatEncoding</c>).</summary>
/// <param name="Precision">Decimal places, or null for as few as the value needs.</param>
/// <param name="Size">Least number of value bytes (1, 2 or 4), or null for the smallest that fits.</param>
public sealed record FloatEncoding(int? Precision, int? Size);
