using CL.Domotics.Protocols.ZWave.Cc;

namespace CL.Domotics.Protocols.ZWave.Devices.Views;

/// <summary>
/// What an application shows for one node, resolved against the node's values: the views of its device, or a
/// generic view built from its values. Applications render it without knowing Z-Wave.
/// </summary>
/// <param name="NodeId">The node.</param>
/// <param name="DeviceId">The ID of the device, or null when it is not known.</param>
/// <param name="Name">Display name (the device, else "Node n").</param>
/// <param name="Icon">Icon name of the device, or a guess for generic views.</param>
/// <param name="Category">Category of the device, or a guess for generic views.</param>
/// <param name="IsGeneric">True when built from the values (the device has no views, or nothing of them applied).</param>
/// <param name="Views">The views; the first is the main one.</param>
public sealed record NodeView(ushort NodeId, string? DeviceId, string Name, string? Icon, string? Category, bool IsGeneric, IReadOnlyList<ViewModel> Views);

/// <summary>A resolved view.</summary>
/// <param name="Id">ID.</param>
/// <param name="Title">Title.</param>
/// <param name="Widgets">The widgets that apply to the node.</param>
public sealed record ViewModel(string Id, string Title, IReadOnlyList<WidgetModel> Widgets);

/// <summary>A value with its current state and metadata.</summary>
/// <param name="Id">The value.</param>
/// <param name="Current">Its current value, or null.</param>
/// <param name="Metadata">Its metadata, or null.</param>
/// <param name="State">When the value was stored, where it came from and whether the node confirmed it; null when there is no value.</param>
public sealed record BoundValue(ValueId Id, object? Current, ValueMetadata? Metadata, Nodes.ValueState? State = null);

/// <summary>A resolved widget: everything needed to draw it and to act on it.</summary>
public sealed record WidgetModel
{
    /// <summary>The type.</summary>
    public required WidgetType Type { get; init; }

    /// <summary>Label.</summary>
    public required string Label { get; init; }

    /// <summary>The value shown, or null.</summary>
    public BoundValue? Value { get; init; }

    /// <summary>The value to write, or null when the widget is read-only.</summary>
    public ValueId? Target { get; init; }

    /// <summary>Further values by role (thermostat: setpoint, mode, temperature; event: one per key).</summary>
    public IReadOnlyDictionary<string, BoundValue> Bindings { get; init; } = new Dictionary<string, BoundValue>();

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Configuration parameter number, or null.</summary>
    public int? Parameter { get; init; }

    /// <summary>Feature ID, or null.</summary>
    public string? Feature { get; init; }

    /// <summary>The functions the application can run.</summary>
    public IReadOnlyList<string> Actions { get; init; } = [];

    /// <summary>States that mean "on" for a binary sensor.</summary>
    public IReadOnlyList<long> On { get; init; } = [];

    /// <summary>The value a button writes.</summary>
    public object? Press { get; init; }

    /// <summary>Static text or a hint.</summary>
    public string? Text { get; init; }

    /// <summary>The value recommended for this setting, or null.</summary>
    public WidgetRecommendation? Recommended { get; init; }

    /// <summary>Feature state (e.g. the credential slots).</summary>
    public object? State { get; init; }

    /// <summary>Child widgets of a section.</summary>
    public IReadOnlyList<WidgetModel> Widgets { get; init; } = [];
}

/// <summary>A recommended value shown with a setting.</summary>
/// <param name="Value">The recommended value.</param>
/// <param name="Reason">Why.</param>
/// <param name="Applied">Whether the current value is the recommended one.</param>
public sealed record WidgetRecommendation(object? Value, string Reason, bool Applied);
