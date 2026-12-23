using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CL.Domotics.Protocols.ZWave.Home;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>
/// The devices of a network in plain data: what each one is, what can be set, what it can do and what to show. Made from the
/// device classes, for applications that read JSON (see <see cref="ToJson"/>) instead of using this library.
/// </summary>
/// <remarks>It has no live values, and no codes, tags or keys.</remarks>
/// <param name="Generated">When it was made.</param>
/// <param name="Controller">The name of the controller.</param>
/// <param name="Devices">The devices, by node ID.</param>
public sealed record DevicesDescription(DateTimeOffset Generated, string Controller, IReadOnlyList<DeviceDescription> Devices)
{
    /// <summary>The version of the format. It goes up when something changes that readers must know about.</summary>
    public int Version { get; init; } = 1;

    /// <summary>The objects of the home, each one before what is in it.</summary>
    public IReadOnlyList<HomeObject> Objects { get; init; } = [];

    /// <summary>The description as JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, DescriptionJson.Readable.DevicesDescription);
}

/// <summary>A device in plain data.</summary>
/// <param name="Node">The node ID.</param>
/// <param name="Id">The ID of the device class, e.g. <c>acme/blind</c>; null for a device that no class knows.</param>
/// <param name="Name">What the user calls it, else manufacturer and product, or "Node 5".</param>
public sealed record DeviceDescription(ushort Node, string? Id, string Name)
{
    /// <summary>The number of the object it belongs to (see <see cref="DevicesDescription.Objects"/>).</summary>
    public int? Object { get; init; }

    /// <summary>Its name with the objects it is in, e.g. "House/Kitchen/Lamp".</summary>
    public string? Path { get; init; }

    /// <summary>The manufacturer.</summary>
    public string? Manufacturer { get; init; }

    /// <summary>The product name.</summary>
    public string? Product { get; init; }

    /// <summary>A short description.</summary>
    public string? Description { get; init; }

    /// <summary>An icon name.</summary>
    public string? Icon { get; init; }

    /// <summary>A category, e.g. "climate".</summary>
    public string? Category { get; init; }

    /// <summary>Whether the interview is done. Until then things can be missing.</summary>
    public bool Ready { get; init; }

    /// <summary>Whether it sleeps, and so gets commands only when it wakes up.</summary>
    public bool Sleeps { get; init; }

    /// <summary>What it can do, by the names of the contracts, e.g. <c>switch</c>, <c>thermostat</c> or <c>battery</c>.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>The address of the manual.</summary>
    public string? Manual { get; init; }

    /// <summary>How to include, exclude, reset and wake it.</summary>
    public DeviceInstructions? Instructions { get; init; }

    /// <summary>Its buttons, by the number of their scene.</summary>
    public IReadOnlyList<DeviceButton>? Buttons { get; init; }

    /// <summary>The names of its endpoints.</summary>
    public IReadOnlyList<OptionDescription>? Endpoints { get; init; }

    /// <summary>Good to know.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>What it tells about itself, without what it is now.</summary>
    public IReadOnlyList<StateDescription> States { get; init; } = [];

    /// <summary>What can be set.</summary>
    public IReadOnlyList<SettingDescription> Settings { get; init; } = [];

    /// <summary>What it can do.</summary>
    public IReadOnlyList<FunctionDescription> Functions { get; init; } = [];

    /// <summary>What to show.</summary>
    public IReadOnlyList<ViewDescription> Views { get; init; } = [];

    /// <summary>Describes a device.</summary>
    /// <param name="device">A device that belongs to a node.</param>
    public static DeviceDescription Of(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var (info, node, view) = (device.Info, device.Node, ViewBuilder.Build(device));
        return new DeviceDescription(node.Id, info.Id, device.Name)
        {
            Object = device.Object?.Id,
            Path = device.Path,
            Manufacturer = info.Manufacturer,
            Product = info.Manufacturer is null ? null : info.Name,
            Description = info.Description,
            Icon = view.Icon,
            Category = view.Category,
            Ready = node.IsReady,
            Sleeps = node.IsSleeping,
            Capabilities = [.. device.Capabilities.SelectMany(Device.NamesOf).Distinct()],
            Manual = info.Manual,
            Instructions = info.Instructions == DeviceInstructions.None ? null : info.Instructions,
            Buttons = info.Buttons.Count == 0 ? null : info.Buttons,
            Endpoints = OptionDescription.Of(info.Endpoints.Keys.Union(node.EndpointNames.Keys.Select(e => (int)e)).ToDictionary(e => (long)e, e => device.NameOfEndpoint((byte)e))),
            States = [.. device.States.Select(s => new StateDescription(s.Name, s.Label, s.Endpoint, s.Unit))],
            Notes = info.Notes,
            Settings = [.. device.Settings.Where(s => !s.IsHidden).Select(SettingDescription.Of)],
            Functions = [.. device.Functions.Select(FunctionDescription.Of)],
            // "Optimized settings" is about the current values; the recommended ones are with the settings.
            Views = [.. view.Views.Select(v => new ViewDescription(v.Id, v.Title,
                [.. v.Widgets.Where(w => w.Type != WidgetType.Recommendations).Select(WidgetDescription.Of)]))],
        };
    }
}

/// <summary>A value ID as JSON, in the form that a <see cref="WidgetAction"/> takes.</summary>
/// <param name="CommandClass">The command class, e.g. <c>binarySwitch</c>.</param>
/// <param name="Endpoint">The endpoint.</param>
/// <param name="Property">The property.</param>
/// <param name="PropertyKey">The property key, or null.</param>
public sealed record ValueIdDescription(string CommandClass, int Endpoint, string Property, string? PropertyKey)
{
    internal static ValueIdDescription Of(ValueId id) => new(DescriptionJson.Name(id.CommandClass), id.Endpoint, id.Property, id.PropertyKey);
}

/// <summary>A state in plain data, without its value.</summary>
/// <param name="Name">The name, the same for every device: see <see cref="StateNames"/>.</param>
/// <param name="Label">The name for people.</param>
/// <param name="Endpoint">The endpoint.</param>
/// <param name="Unit">Unit.</param>
public sealed record StateDescription(string Name, string Label, byte Endpoint, string? Unit);

/// <summary>A device and what it is right now, in plain data, for a page or another application.</summary>
/// <param name="Node">The node ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="Object">The number of the object it belongs to.</param>
/// <param name="Path">Its name with the objects it is in.</param>
/// <param name="Online">Whether it answers.</param>
/// <param name="LastSeen">When it was last heard.</param>
/// <param name="States">What it is and measures.</param>
public sealed record DeviceSnapshot(ushort Node, string Name, int? Object, string Path, bool Online, DateTimeOffset? LastSeen, IReadOnlyList<DeviceState> States)
{
    /// <summary>The current state of a device.</summary>
    public static DeviceSnapshot Of(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new(device.Id, device.Name, device.Object?.Id, device.Path, device.IsOnline, device.LastSeen, device.States);
    }

    /// <summary>Some of them as JSON.</summary>
    /// <param name="devices">The devices, e.g. <c>controller.GetDevices()</c>.</param>
    public static string ToJson(IEnumerable<Device> devices) => JsonSerializer.Serialize([.. devices.Select(Of)], DescriptionJson.Readable.IReadOnlyListDeviceSnapshot);
}

/// <summary>A named number.</summary>
/// <param name="Value">The number.</param>
/// <param name="Label">Its name.</param>
public sealed record OptionDescription(long Value, string Label)
{
    internal static IReadOnlyList<OptionDescription>? Of(IReadOnlyDictionary<long, string>? options) =>
        options is { Count: > 0 } ? [.. options.OrderBy(o => o.Key).Select(o => new OptionDescription(o.Key, o.Value))] : null;
}

/// <summary>A setting in plain data.</summary>
/// <param name="Name">The name in code.</param>
/// <param name="Label">The name for people.</param>
/// <param name="Value">The value it stands for.</param>
public sealed record SettingDescription(string Name, string Label, ValueIdDescription Value)
{
    /// <summary>What it does.</summary>
    public string? Description { get; init; }

    /// <summary>Configuration parameter number, or null.</summary>
    public int? Parameter { get; init; }

    /// <summary>What it is for, the same for every device (see <see cref="SettingPurpose"/>).</summary>
    public string? Purpose { get; init; }

    /// <summary>Whether changing it can destroy something, so that an application should ask first.</summary>
    public bool Destructive { get; init; }

    /// <summary>The values that it takes, when that is not everything from the lowest to the highest.</summary>
    public IReadOnlyList<AllowedValues>? Allowed { get; init; }

    /// <summary>Lowest value.</summary>
    public long? Min { get; init; }

    /// <summary>Highest value.</summary>
    public long? Max { get; init; }

    /// <summary>Factory setting.</summary>
    public long? Default { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Named values.</summary>
    public IReadOnlyList<OptionDescription>? Options { get; init; }

    /// <summary>Whether only the options can be set.</summary>
    public bool OnlyOptions { get; init; }

    /// <summary>Whether it can only be read.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Whether it is for experts.</summary>
    public bool Advanced { get; init; }

    /// <summary>The recommended value, or null.</summary>
    public object? Recommended { get; init; }

    /// <summary>Why that value.</summary>
    public string? RecommendedReason { get; init; }

    internal static SettingDescription Of(DeviceSetting s)
    {
        var range = s.Parameter is null ? (s.Min, s.Max) : ((long?)s.Range.Min, (long?)s.Range.Max);
        return new SettingDescription(s.Name, s.Label, ValueIdDescription.Of(s.ValueId))
        {
            Description = s.Description,
            Parameter = s.Parameter,
            Purpose = s.Purpose,
            Destructive = s.IsDestructive,
            Allowed = s.Allowed.Count == 0 ? null : s.Allowed,
            Min = range.Item1,
            Max = range.Item2,
            Default = s.Default,
            Unit = s.Unit,
            Options = OptionDescription.Of(s.Options),
            OnlyOptions = s.OnlyOptions,
            ReadOnly = s.IsReadOnly,
            Advanced = s.IsAdvanced,
            Recommended = DescriptionJson.Plain(s.Recommended?.Value),
            RecommendedReason = s.Recommended?.Reason,
        };
    }
}

/// <summary>A function in plain data.</summary>
/// <param name="Name">The name in code.</param>
/// <param name="Label">The name for people.</param>
/// <param name="Description">What it does, or null.</param>
/// <param name="Arguments">What it needs.</param>
public sealed record FunctionDescription(string Name, string Label, string? Description, IReadOnlyList<ArgumentDescription> Arguments)
{
    internal static FunctionDescription Of(DeviceFunction f) => new(f.Name, f.Label, f.Description,
        [.. f.Arguments.Select(a => new ArgumentDescription(a.Name, a.Label, DescriptionJson.Name(a.Kind), a.IsOptional, a.Min, a.Max, a.Unit, OptionDescription.Of(a.Options)))]);
}

/// <summary>An argument of a function in plain data.</summary>
/// <param name="Name">The name in code.</param>
/// <param name="Label">The name for people.</param>
/// <param name="Kind"><c>number</c>, <c>text</c> or <c>flag</c>.</param>
/// <param name="Optional">Whether it can be left out.</param>
/// <param name="Min">Lowest number.</param>
/// <param name="Max">Highest number.</param>
/// <param name="Unit">Unit.</param>
/// <param name="Options">The numbers to choose from, or null.</param>
public sealed record ArgumentDescription(string Name, string Label, string Kind, bool Optional, double? Min, double? Max, string? Unit,
    IReadOnlyList<OptionDescription>? Options);

/// <summary>A view in plain data.</summary>
/// <param name="Id">ID.</param>
/// <param name="Title">Title.</param>
/// <param name="Widgets">The widgets.</param>
public sealed record ViewDescription(string Id, string Title, IReadOnlyList<WidgetDescription> Widgets);

/// <summary>A value in plain data, without what it is now.</summary>
/// <param name="Id">The value.</param>
/// <param name="Label">Label.</param>
/// <param name="Kind">The kind, e.g. <c>number</c>.</param>
/// <param name="Writeable">Whether it can be set.</param>
/// <param name="Min">Lowest value.</param>
/// <param name="Max">Highest value.</param>
/// <param name="Unit">Unit.</param>
/// <param name="States">Named values.</param>
public sealed record ValueDescription(ValueIdDescription Id, string? Label, string? Kind, bool Writeable, double? Min, double? Max, string? Unit,
    IReadOnlyList<OptionDescription>? States)
{
    internal static ValueDescription Of(BoundValue v) => new(ValueIdDescription.Of(v.Id), v.Metadata?.Label,
        v.Metadata is { } m ? DescriptionJson.Name(m.Kind) : null, v.Metadata?.Writeable == true, v.Metadata?.Min, v.Metadata?.Max, v.Metadata?.Unit,
        OptionDescription.Of(v.Metadata?.States));
}

/// <summary>A widget in plain data, without current values.</summary>
/// <param name="Type">The type, e.g. <c>thermostat</c> (see <see cref="WidgetType"/>).</param>
/// <param name="Label">Label.</param>
public sealed record WidgetDescription(string Type, string Label)
{
    /// <summary>The value shown. Parameters have it with the setting.</summary>
    public ValueDescription? Value { get; init; }

    /// <summary>The value to write, or null when it is read-only.</summary>
    public ValueIdDescription? Target { get; init; }

    /// <summary>More values by role, e.g. <c>setpoint</c>, <c>mode</c> and <c>temperature</c>.</summary>
    public IReadOnlyDictionary<string, ValueDescription>? Bindings { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Configuration parameter number: it shows the setting with this number and value.</summary>
    public int? Parameter { get; init; }

    /// <summary>The names of the functions it runs.</summary>
    public IReadOnlyList<string>? Functions { get; init; }

    /// <summary>States that mean "on".</summary>
    public IReadOnlyList<long>? On { get; init; }

    /// <summary>The value that a button writes to its target.</summary>
    public object? Press { get; init; }

    /// <summary>Text or a hint.</summary>
    public string? Text { get; init; }

    /// <summary>Widgets of a section.</summary>
    public IReadOnlyList<WidgetDescription>? Widgets { get; init; }

    // The current value and the state of a widget are left out on purpose: they get old, and slots hold tags and codes.
    internal static WidgetDescription Of(WidgetModel w)
    {
        var isSetting = w.Type == WidgetType.Parameter;
        return new WidgetDescription(DescriptionJson.Name(w.Type), w.Label)
        {
            Value = w.Value is { } v && !isSetting ? ValueDescription.Of(v) : null,
            Target = w.Target is { } t ? ValueIdDescription.Of(t) : null,
            Bindings = w.Bindings.Count == 0 ? null : w.Bindings.ToDictionary(b => b.Key, b => ValueDescription.Of(b.Value)),
            Unit = w.Unit,
            Parameter = w.Parameter,
            Functions = w.Actions.Count == 0 ? null : w.Actions,
            On = w.On.Count == 0 ? null : w.On,
            Press = w.Target is null ? null : DescriptionJson.Plain(w.Press),
            Text = isSetting ? null : w.Text,
            Widgets = w.Widgets.Count == 0 ? null : [.. w.Widgets.Select(Of)],
        };
    }
}

[JsonSerializable(typeof(DevicesDescription))]
[JsonSerializable(typeof(IReadOnlyList<DeviceSnapshot>))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(string))]
internal sealed partial class DescriptionJson : JsonSerializerContext
{
    /// <summary>With "°C" as it is, and not as an escape. The JSON is a file or an API answer, not part of an HTML page.</summary>
    public static DescriptionJson Readable { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    /// <summary>The name of an enum member, e.g. <c>binarySwitch</c>.</summary>
    public static string Name<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>A value of a device class as something that JSON has.</summary>
    public static object? Plain(object? value) => value switch
    {
        null or bool or string => value,
        float or double or decimal => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
        Enum or byte or sbyte or short or ushort or int or uint or long => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
