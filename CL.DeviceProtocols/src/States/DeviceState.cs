
namespace CL.DeviceProtocols;

/// <summary>What the values of a state are. It is known also before the first value came.</summary>
public enum StateKind
{
    /// <summary>Yes or no.</summary>
    Flag,
    /// <summary>A number, or one of the <see cref="DeviceState.Options"/>.</summary>
    Number,
    /// <summary>Text.</summary>
    Text,
}

/// <summary>
/// What a device is or measures right now, under a name that is the same for every device: see <see cref="StateNames"/>.
/// </summary>
/// <param name="Name">The name, e.g. <c>on</c>, <c>temperature</c> or <c>motion</c>.</param>
/// <param name="Value">True or false, a number or a text; null when it is not known yet.</param>
public sealed record DeviceState(string Name, object? Value)
{
    /// <summary>The name for people.</summary>
    public required string Label { get; init; }

    /// <summary>What its values are.</summary>
    public StateKind Kind { get; init; }

    /// <summary>The names of its values, when there are only some; else empty.</summary>
    public IReadOnlyDictionary<long, string> Options { get; init; } = new Dictionary<long, string>();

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
    /// <summary>A yes or no that the device keeps for itself (<see cref="IStatus"/>).</summary>
    public const string Status = "status";
    /// <summary>Brightness, 0 to 100.</summary>
    public const string Level = "level";
    /// <summary>Colour, rrggbb.</summary>
    public const string Color = "color";
    /// <summary>Colour temperature in kelvin.</summary>
    public const string ColorTemperature = "colorTemperature";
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

/// <summary>Makes the states of a device from its capabilities.</summary>
internal static class DeviceStates
{
    public static IReadOnlyList<DeviceState> Of(Device device)
    {
        var all = new Dictionary<(string, byte), DeviceState>();
        foreach (var s in device.Capabilities.SelectMany(Of))
        {
            var key = (s.Name, s.Endpoint);
            // Told twice: what is known, and then what is newer.
            if (all.TryGetValue(key, out var other) && (s.Value is null || (other.Value is not null && (other.UpdatedAt ?? DateTimeOffset.MinValue) >= (s.UpdatedAt ?? DateTimeOffset.MinValue)))) continue;
            all[key] = s;
        }
        return [.. all.Values.OrderBy(s => s.Endpoint)];
    }

    private static IEnumerable<DeviceState> Of(IDeviceCapability c)
    {
        DeviceState Make(string name, string label, object? value, StateKind kind, string? unit = null, string? text = null) =>
            new(name, value) { Label = label, Kind = kind, Unit = unit, Text = text, Endpoint = c.Endpoint, UpdatedAt = c.UpdatedAt };

        if (c is ISwitch on) yield return Make(StateNames.On, "On", on.IsOn, StateKind.Flag);
        if (c is IStatus status)
        {
            yield return Make(StateNames.Status, status.Name, status.IsActive, StateKind.Flag, null, status.IsActive switch { true => status.ActiveText, false => status.InactiveText, null => null })
                with { Options = new Dictionary<long, string> { [1] = status.ActiveText, [0] = status.InactiveText } };
        }
        if (c is IDimmer dimmer) yield return Make(StateNames.Level, "Brightness", dimmer.Level, StateKind.Number, "%");
        if (c is IColorLight light) yield return Make(StateNames.Color, "Colour", light.Color, StateKind.Text);
        if (c is IWhiteLight white) yield return Make(StateNames.ColorTemperature, "Colour temperature", white.ColorTemperature, StateKind.Number, "K");
        if (c is ICover cover) yield return Make(StateNames.Position, "Position", cover.Position, StateKind.Number, "%");
        if (c is ILock door) yield return Make(StateNames.Locked, "Locked", door.IsLocked, StateKind.Flag);
        if (c is ISiren siren) yield return Make(StateNames.Playing, "Playing", siren.IsPlaying, StateKind.Flag);
        if (c is IThermostat t)
        {
            if (t.Temperature is { } measured) yield return Make(StateNames.Temperature, "Temperature", measured, StateKind.Number, t.Unit);
            yield return Make(StateNames.TargetTemperature, "Set temperature", t.TargetTemperature, StateKind.Number, t.Unit);
            if (t.Modes.Count > 0) yield return Make(StateNames.Mode, "Mode", t.Mode, StateKind.Number, null, t.Mode is { } m ? t.Modes.GetValueOrDefault(m) : null) with { Options = t.Modes };
        }
        foreach (var r in (c as IMeter)?.Readings ?? (c as ISensor)?.Readings ?? [])
            yield return new DeviceState(r.State, r.Value) { Label = r.Name, Kind = StateKind.Number, Unit = r.Unit, Endpoint = c.Endpoint, UpdatedAt = r.UpdatedAt, Options = r.Options, Text = r.Value is { } v && r.Options.Count > 0 ? r.Options.GetValueOrDefault((long)v) : null };
        foreach (var d in (c as IDetector)?.Detections ?? [])
            yield return new DeviceState(d.State, d.IsActive) { Label = d.Name, Kind = StateKind.Flag, Text = d.Text, Endpoint = c.Endpoint, UpdatedAt = d.UpdatedAt };
        if (c is IBattery battery)
        {
            yield return Make(StateNames.Battery, "Battery", battery.Level, StateKind.Number, "%");
            if (battery.IsLow is { } low) yield return Make(StateNames.BatteryLow, "Battery low", low, StateKind.Flag);
        }
    }
}
