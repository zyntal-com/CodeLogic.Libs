using System.Text.Json;
using CL.ZWave.Cc;

namespace CL.ZWave.Devices.Files;

/// <summary>
/// A <c>&lt;device&gt;.app.json</c> file: what an application shows for a device. It only describes views; the
/// application draws them (see <see cref="Views.ViewBuilder"/>).
/// </summary>
public sealed record DeviceAppFile
{
    /// <summary>The <see cref="DeviceFile.Id"/> it belongs to.</summary>
    public required string Device { get; init; }

    /// <summary>Icon name for the application (free text, e.g. "keypad", "thermostat").</summary>
    public string? Icon { get; init; }

    /// <summary>Category (free text, e.g. "security", "climate", "lighting").</summary>
    public string? Category { get; init; }

    /// <summary>The views, the first being the main one.</summary>
    public required IReadOnlyList<ViewDefinition> Views { get; init; }

    /// <summary>Where the file came from, for messages.</summary>
    public string Source { get; init; } = "";
}

/// <summary>One view (a page or tab) of a device.</summary>
/// <param name="Id">ID, unique in the file.</param>
/// <param name="Title">Title.</param>
/// <param name="Widgets">Widgets in order.</param>
public sealed record ViewDefinition(string Id, string Title, IReadOnlyList<WidgetDefinition> Widgets);

/// <summary>The generic widget types an app file can use.</summary>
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
    /// <summary>Every configuration parameter of the device (from the device file, else the known values).</summary>
    Parameters,
    /// <summary>Writes a fixed value or runs a feature action.</summary>
    Button,
    /// <summary>The last event of a value (e.g. a notification).</summary>
    Event,
    /// <summary>Static text or device information.</summary>
    Info,
    /// <summary>A group of widgets.</summary>
    Section,
    /// <summary>The slots of a <c>credentialSlots</c> feature.</summary>
    CredentialSlots,
    /// <summary>The settings the device file recommends, how many are in place, and an action to apply them.</summary>
    Recommendations,
}

/// <summary>A widget as written in the app file.</summary>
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

    /// <summary>Feature ID (<see cref="WidgetType.CredentialSlots"/>, or a <see cref="WidgetType.Button"/> action).</summary>
    public string? Feature { get; init; }

    /// <summary>Allowed actions (feature widgets) or the action of a button.</summary>
    public IReadOnlyList<string> Actions { get; init; } = [];

    /// <summary>States that mean "on" (<see cref="WidgetType.BinarySensor"/>).</summary>
    public IReadOnlyList<long> On { get; init; } = [];

    /// <summary>Value a <see cref="WidgetType.Button"/> writes.</summary>
    public JsonElement? Press { get; init; }

    /// <summary>Text for <see cref="WidgetType.Info"/>, or a hint shown with the widget.</summary>
    public string? Text { get; init; }

    /// <summary>Unit, when the metadata has none.</summary>
    public string? Unit { get; init; }

    /// <summary>Child widgets (<see cref="WidgetType.Section"/>).</summary>
    public IReadOnlyList<WidgetDefinition> Widgets { get; init; } = [];
}
