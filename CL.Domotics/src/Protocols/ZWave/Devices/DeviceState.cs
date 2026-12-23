using System.Text;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Nodes;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>
/// What a device is or measures right now, under a name that is the same for every device: see <see cref="StateNames"/>.
/// </summary>
/// <param name="Name">The name, e.g. <c>on</c>, <c>temperature</c> or <c>motion</c>.</param>
/// <param name="Value">True or false, a number or a text; null when it is not known yet.</param>
public sealed record DeviceState(string Name, object? Value)
{
    /// <summary>The name for people.</summary>
    public required string Label { get; init; }

    /// <summary>Unit, or null.</summary>
    public string? Unit { get; init; }

    /// <summary>The value in words when it has any, e.g. "Heat" or "Window/door is open".</summary>
    public string? Text { get; init; }

    /// <summary>The endpoint, e.g. the outlet of a power strip; 0 for the device itself.</summary>
    public byte Endpoint { get; init; }

    /// <summary>When it was last reported or set, or null when that is not known.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>The value as true or false, or null.</summary>
    public bool? Flag => Value as bool?;

    /// <summary>The value as a number, or null.</summary>
    public double? Number => Value is null or bool or string ? null : Convert.ToDouble(Value, System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// The names of states. A sensor for something else has its own name in the same style, e.g. <c>carbonDioxideLevel</c>.
/// </summary>
public static class StateNames
{
    /// <summary>On or off.</summary>
    public const string On = "on";
    /// <summary>Brightness, 0 to 100.</summary>
    public const string Level = "level";
    /// <summary>Colour, rrggbb.</summary>
    public const string Color = "color";
    /// <summary>How far a cover is open, 0 to 100.</summary>
    public const string Position = "position";
    /// <summary>Measured temperature.</summary>
    public const string Temperature = "temperature";
    /// <summary>The temperature a thermostat is set to.</summary>
    public const string TargetTemperature = "targetTemperature";
    /// <summary>The mode of a thermostat.</summary>
    public const string Mode = "mode";
    /// <summary>Locked or not.</summary>
    public const string Locked = "locked";
    /// <summary>Playing a tone or not.</summary>
    public const string Playing = "playing";
    /// <summary>Battery, 0 to 100.</summary>
    public const string Battery = "battery";
    /// <summary>Whether the battery must be replaced or charged.</summary>
    public const string BatteryLow = "batteryLow";
    /// <summary>Power.</summary>
    public const string Power = "power";
    /// <summary>Energy.</summary>
    public const string Energy = "energy";
    /// <summary>Voltage.</summary>
    public const string Voltage = "voltage";
    /// <summary>Current.</summary>
    public const string Current = "current";
    /// <summary>Humidity.</summary>
    public const string Humidity = "humidity";
    /// <summary>Light.</summary>
    public const string Illuminance = "illuminance";
    /// <summary>Motion.</summary>
    public const string Motion = "motion";
    /// <summary>A door or window: true is open.</summary>
    public const string Door = "door";
    /// <summary>A water leak.</summary>
    public const string Water = "water";
    /// <summary>Smoke.</summary>
    public const string Smoke = "smoke";
    /// <summary>Carbon monoxide.</summary>
    public const string CarbonMonoxide = "carbonMonoxide";
    /// <summary>Carbon dioxide.</summary>
    public const string CarbonDioxide = "carbonDioxide";
    /// <summary>Heat.</summary>
    public const string Heat = "heat";
    /// <summary>Someone opened the device itself.</summary>
    public const string Tamper = "tamper";
}

/// <summary>Makes the states of a device from its contracts.</summary>
internal static class DeviceStates
{
    // Several command classes can tell the same: Binary Sensor and Notification for motion.
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Air temperature"] = StateNames.Temperature,
        ["Door/Window"] = StateNames.Door,
        ["CO"] = StateNames.CarbonMonoxide,
        ["CO2"] = StateNames.CarbonDioxide,
        ["Home Security/Motion sensor status"] = StateNames.Motion,
        ["Home Security/Cover status"] = StateNames.Tamper,
        ["Access Control/Door state"] = StateNames.Door,
        ["Water Alarm/Sensor status"] = StateNames.Water,
        ["Smoke Alarm/Sensor status"] = StateNames.Smoke,
        ["CO Alarm/Sensor status"] = StateNames.CarbonMonoxide,
        ["CO2 Alarm/Sensor status"] = StateNames.CarbonDioxide,
        ["Heat Alarm/Heat sensor status"] = StateNames.Heat,
    };

    public static IReadOnlyList<DeviceState> Of(Device device)
    {
        var all = new Dictionary<(string, byte), DeviceState>();
        foreach (var capability in device.Capabilities)
        {
            foreach (var s in Of(device, capability))
            {
                var key = (s.Name, s.Endpoint);
                // Told twice: what is known, and then what is newer.
                if (all.TryGetValue(key, out var other) && (s.Value is null || (other.Value is not null && (other.UpdatedAt ?? DateTimeOffset.MinValue) >= (s.UpdatedAt ?? DateTimeOffset.MinValue)))) continue;
                all[key] = s;
            }
        }
        return [.. all.Values.OrderBy(s => s.Endpoint)];
    }

    private static IEnumerable<DeviceState> Of(Device device, IDeviceCapability c)
    {
        var node = device.Node;
        DateTimeOffset? At(ValueId? id) => id is { } v && node.GetState(v) is { } s && s.UpdatedAt != DateTimeOffset.MinValue ? s.UpdatedAt : null;
        DeviceState Make(string name, string label, object? value, string? unit = null, string? text = null, ValueId? id = null) =>
            new(name, value) { Label = label, Unit = unit, Text = text, Endpoint = c.Endpoint, UpdatedAt = At(id ?? (c as GenericCapabilities.IPart)?.Main) };

        if (c is ISwitch on) yield return Make(StateNames.On, "On", on.IsOn);
        if (c is IDimmer dimmer) yield return Make(StateNames.Level, "Brightness", dimmer.Level, "%");
        if (c is IColorLight light) yield return Make(StateNames.Color, "Colour", light.Color);
        if (c is ICover cover) yield return Make(StateNames.Position, "Position", cover.Position, "%");
        if (c is ILock door) yield return Make(StateNames.Locked, "Locked", door.IsLocked);
        if (c is ISiren siren) yield return Make(StateNames.Playing, "Playing", siren.IsPlaying);
        if (c is IThermostat t)
        {
            if (t.Temperature is { } measured) yield return Make(StateNames.Temperature, "Temperature", measured, t.Unit);
            yield return Make(StateNames.TargetTemperature, "Set temperature", t.TargetTemperature, t.Unit);
            if (t.Modes.Count > 0) yield return Make(StateNames.Mode, "Mode", t.Mode, null, t.Mode is { } m ? t.Modes.GetValueOrDefault(m) : null);
        }
        if (c is IMeter meter)
        {
            foreach (var r in meter.Readings) yield return Make(NameOf(r, meter), r.Name, r.Value, r.Unit, null, r.Id);
        }
        if (c is ISensor sensor)
        {
            foreach (var r in sensor.Readings) yield return Make(Known.GetValueOrDefault(r.Id.Property) ?? Camel(r.Id.Property), r.Name, r.Value, r.Unit, null, r.Id);
        }
        if (c is IDetector detector)
        {
            foreach (var d in detector.Detections)
            {
                var source = d.Id.PropertyKey is { } variable ? $"{d.Id.Property}/{variable}" : d.Id.Property;
                yield return Make(Known.GetValueOrDefault(source) ?? Camel(source), d.Name, d.IsActive, null, d.State, d.Id);
            }
        }
        if (c is IBattery battery)
        {
            yield return Make(StateNames.Battery, "Battery", battery.Level, "%");
            if (battery.IsLow is { } low) yield return Make(StateNames.BatteryLow, "Battery low", low);
        }
    }

    // By unit. A second value with the same unit (e.g. produced instead of consumed) keeps its long name.
    private static string NameOf(Reading r, IMeter meter)
    {
        var name = r.Unit switch { "W" => StateNames.Power, "kWh" => StateNames.Energy, "V" => StateNames.Voltage, "A" => StateNames.Current, _ => null };
        return name is not null && meter.Readings.First(x => x.Unit == r.Unit).Id == r.Id ? name : Camel(r.Name);
    }

    /// <summary>"Relative humidity" as "relativeHumidity".</summary>
    internal static string Camel(string text)
    {
        var s = new StringBuilder();
        var up = false;
        foreach (var ch in text)
        {
            if (!char.IsAsciiLetterOrDigit(ch)) { up = s.Length > 0; continue; }
            s.Append(up ? char.ToUpperInvariant(ch) : s.Length == 0 ? char.ToLowerInvariant(ch) : ch);
            up = false;
        }
        return s.Length == 0 ? "value" : s.ToString();
    }
}
