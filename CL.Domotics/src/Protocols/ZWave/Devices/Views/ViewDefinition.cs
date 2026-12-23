using CL.Domotics.Protocols.ZWave.Cc;

namespace CL.Domotics.Protocols.ZWave.Devices.Views;

/// <summary>One view (a page or tab) of a device.</summary>
/// <param name="Id">ID, unique on the device.</param>
/// <param name="Title">Title.</param>
/// <param name="Widgets">Widgets in order.</param>
public sealed record ViewDefinition(string Id, string Title, params IReadOnlyList<WidgetDefinition> Widgets)
{
    /// <summary>A view with every setting.</summary>
    public static ViewDefinition Settings { get; } = new("settings", "Settings", new WidgetDefinition { Type = WidgetType.Parameters });
}

/// <summary>The widget types.</summary>
public enum WidgetType
{
    /// <summary>On/off value (Binary Switch by default).</summary>
    Switch,
    /// <summary>Number with a range (Multilevel Switch by default).</summary>
    Slider,
    /// <summary>Read-only value with a unit.</summary>
    Sensor,
    /// <summary>A value shown as on/off, from a boolean or from states listed in <c>on</c>.</summary>
    BinarySensor,
    /// <summary>A meter reading.</summary>
    Meter,
    /// <summary>Setpoint, mode and current temperature together.</summary>
    Thermostat,
    /// <summary>Battery level.</summary>
    Battery,
    /// <summary>A value picked from its states.</summary>
    Select,
    /// <summary>A configuration parameter.</summary>
    Parameter,
    /// <summary>Every configuration parameter of the device.</summary>
    Parameters,
    /// <summary>Writes a fixed value or runs functions of the device.</summary>
    Button,
    /// <summary>The last event of a value (e.g. a notification).</summary>
    Event,
    /// <summary>Static text or device information.</summary>
    Info,
    /// <summary>A group of widgets.</summary>
    Section,
    /// <summary>The slots of a <see cref="CredentialSlots"/> feature.</summary>
    CredentialSlots,
    /// <summary>The recommended settings, how many are in place, and an action to apply them.</summary>
    Recommendations,
}

/// <summary>A widget of a view.</summary>
public sealed record WidgetDefinition
{
    /// <summary>The type.</summary>
    public required WidgetType Type { get; init; }

    /// <summary>Label (default: from the value's metadata).</summary>
    public string? Label { get; init; }

    /// <summary>The value shown, or null for the type's default.</summary>
    public ValueId? Value { get; init; }

    /// <summary>The value written, when it differs from <see cref="Value"/> (e.g. targetValue).</summary>
    public ValueId? Target { get; init; }

    /// <summary>Further named values (thermostat: "setpoint", "mode", "temperature").</summary>
    public IReadOnlyDictionary<string, ValueId> Bindings { get; init; } = new Dictionary<string, ValueId>();

    /// <summary>Configuration parameter number (<see cref="WidgetType.Parameter"/>).</summary>
    public int? Parameter { get; init; }

    /// <summary>The ID of the feature shown (<see cref="WidgetType.CredentialSlots"/>).</summary>
    public string? Feature { get; init; }

    /// <summary>The functions it offers; none: all of the feature.</summary>
    public IReadOnlyList<string> Actions { get; init; } = [];

    /// <summary>States that mean "on" (<see cref="WidgetType.BinarySensor"/>).</summary>
    public IReadOnlyList<long> On { get; init; } = [];

    /// <summary>Value a <see cref="WidgetType.Button"/> writes.</summary>
    public object? Press { get; init; }

    /// <summary>Text for <see cref="WidgetType.Info"/>, or a hint shown with the widget.</summary>
    public string? Text { get; init; }

    /// <summary>Unit, when the metadata has none.</summary>
    public string? Unit { get; init; }

    /// <summary>Child widgets (<see cref="WidgetType.Section"/>).</summary>
    public IReadOnlyList<WidgetDefinition> Widgets { get; init; } = [];
}
