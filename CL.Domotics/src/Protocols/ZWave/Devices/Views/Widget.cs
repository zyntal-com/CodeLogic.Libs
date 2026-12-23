using CL.Domotics.Protocols.ZWave.Cc;

namespace CL.Domotics.Protocols.ZWave.Devices.Views;

/// <summary>Short ways to write the widgets of a view.</summary>
public static class Widget
{
    /// <summary>On/off.</summary>
    public static WidgetDefinition Switch(string label) => new() { Type = WidgetType.Switch, Label = label };

    /// <summary>A number with a range.</summary>
    public static WidgetDefinition Slider(string label, ValueId value) => new() { Type = WidgetType.Slider, Label = label, Value = value };

    /// <summary>A reading.</summary>
    public static WidgetDefinition Sensor(string label, ValueId value, string? unit = null) => new() { Type = WidgetType.Sensor, Label = label, Value = value, Unit = unit };

    /// <summary>A meter reading.</summary>
    public static WidgetDefinition Meter(string label, ValueId value, string unit) => new() { Type = WidgetType.Meter, Label = label, Value = value, Unit = unit };

    /// <summary>Yes or no: from true and false, or from the states that mean yes.</summary>
    public static WidgetDefinition BinarySensor(string label, ValueId value, params IReadOnlyList<long> on) =>
        new() { Type = WidgetType.BinarySensor, Label = label, Value = value, On = on };

    /// <summary>The battery level.</summary>
    public static WidgetDefinition Battery { get; } = new() { Type = WidgetType.Battery };

    /// <summary>The last event of a value.</summary>
    public static WidgetDefinition Event(string label, ValueId value) => new() { Type = WidgetType.Event, Label = label, Value = value };

    /// <summary>A setpoint, with the mode and the temperature when the node has them.</summary>
    public static WidgetDefinition Thermostat(string label, ValueId setpoint, string? text = null) =>
        new() { Type = WidgetType.Thermostat, Label = label, Bindings = new Dictionary<string, ValueId> { ["setpoint"] = setpoint }, Text = text };

    /// <summary>A button that runs functions of the device.</summary>
    public static WidgetDefinition Button(string label, params IReadOnlyList<string> functions) => new() { Type = WidgetType.Button, Label = label, Actions = functions };

    /// <summary>The slots of a keypad.</summary>
    public static WidgetDefinition Slots(string label, string feature, string? text = null) =>
        new() { Type = WidgetType.CredentialSlots, Label = label, Feature = feature, Text = text };
}
