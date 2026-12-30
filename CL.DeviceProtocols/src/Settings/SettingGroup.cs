namespace CL.DeviceProtocols;

/// <summary>A capability used to organize settings. Use the key for sorting and localization.</summary>
public sealed record SettingGroup(string Key, string Label)
{
    /// <summary>Sort ascending, breaking ties by first appearance on this product.</summary>
    public int Order { get; init; } = 10;
}

/// <summary>One populated section of a device's settings.</summary>
public sealed record DeviceSettingGroup(SettingGroup Group, IReadOnlyList<DeviceSetting> Settings);

/// <summary>Shared capability groups. Products can also supply a group with a product-qualified key.</summary>
public static class SettingGroups
{
    internal static SettingGroup FromMetadata(string? label, string? unit)
    {
        if (unit is "lux" or "lx") return Light;
        if (unit is "\u00b0C" or "\u00b0F") return Temperature;
        if (unit is "W" or "kWh" or "Wh" or "V" or "A") return Metering;
        if (string.IsNullOrWhiteSpace(label)) return Additional;
        foreach (var word in label.ToLowerInvariant().Split([' ', '-', '_', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            var group = word switch
            {
                "lux" or "illuminance" or "luminance" or "light" => Light,
                "humidity" => Humidity,
                "temperature" => Temperature,
                "motion" or "occupancy" or "presence" => Motion,
                "battery" => Battery,
                "dimming" or "brightness" or "led" => Lighting,
                "voltage" or "energy" or "wattage" => Metering,
                "reports" or "reporting" => Reporting,
                _ => null
            };
            if (group is not null) return group;
        }
        return Additional;
    }

    /// <summary>Locks and access section.</summary>
    public static SettingGroup Access { get; } = new("access", "Locks and access");

    /// <summary>Additional settings section.</summary>
    public static SettingGroup Additional { get; } = new("additional", "Additional settings") { Order = 100 };

    /// <summary>Air quality sensor section.</summary>
    public static SettingGroup AirQuality { get; } = new("air_quality", "Air quality sensor");

    /// <summary>Battery section.</summary>
    public static SettingGroup Battery { get; } = new("battery", "Battery") { Order = 20 };

    /// <summary>Climate section.</summary>
    public static SettingGroup Climate { get; } = new("climate", "Climate");

    /// <summary>Network settings section.</summary>
    public static SettingGroup Connectivity { get; } = new("connectivity", "Network settings") { Order = 20 };

    /// <summary>Controls section.</summary>
    public static SettingGroup Controls { get; } = new("controls", "Controls");

    /// <summary>Blinds and curtains section.</summary>
    public static SettingGroup Covers { get; } = new("covers", "Blinds and curtains");

    /// <summary>Gas detector section.</summary>
    public static SettingGroup Gas { get; } = new("gas", "Gas detector");

    /// <summary>General settings section.</summary>
    public static SettingGroup General { get; } = new("general", "General settings") { Order = 0 };

    /// <summary>Humidity sensor section.</summary>
    public static SettingGroup Humidity { get; } = new("humidity", "Humidity sensor");

    /// <summary>Light sensor section.</summary>
    public static SettingGroup Light { get; } = new("light_sensor", "Light sensor");

    /// <summary>Lighting section.</summary>
    public static SettingGroup Lighting { get; } = new("lighting", "Lighting");

    /// <summary>Energy monitoring section.</summary>
    public static SettingGroup Metering { get; } = new("metering", "Energy monitoring");

    /// <summary>Motion sensor section.</summary>
    public static SettingGroup Motion { get; } = new("motion", "Motion sensor");

    /// <summary>Power section.</summary>
    public static SettingGroup Power { get; } = new("power", "Power") { Order = 20 };

    /// <summary>Protection section.</summary>
    public static SettingGroup Protection { get; } = new("protection", "Protection");

    /// <summary>Reporting settings section.</summary>
    public static SettingGroup Reporting { get; } = new("reporting", "Reporting settings") { Order = 20 };

    /// <summary>Safety section.</summary>
    public static SettingGroup Safety { get; } = new("safety", "Safety");

    /// <summary>Smoke alarm section.</summary>
    public static SettingGroup Smoke { get; } = new("smoke", "Smoke alarm");

    /// <summary>Sound and alerts section.</summary>
    public static SettingGroup Sound { get; } = new("sound", "Sound and alerts");

    /// <summary>Temperature sensor section.</summary>
    public static SettingGroup Temperature { get; } = new("temperature", "Temperature sensor");

    /// <summary>Timers section.</summary>
    public static SettingGroup Timers { get; } = new("timers", "Timers");

    /// <summary>UV sensor section.</summary>
    public static SettingGroup Ultraviolet { get; } = new("ultraviolet", "UV sensor");

    /// <summary>Vibration sensor section.</summary>
    public static SettingGroup Vibration { get; } = new("vibration", "Vibration sensor");

    /// <summary>Water sensor section.</summary>
    public static SettingGroup Water { get; } = new("water", "Water sensor");
}
