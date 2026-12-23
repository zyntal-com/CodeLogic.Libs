using System.Globalization;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Cc.Specialized;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Nodes;

namespace CL.Domotics.Protocols.ZWave.Devices.Views;

/// <summary>
/// Builds a <see cref="NodeView"/> for a device: its own views, with each widget resolved against the values of the node
/// (widgets for values the node does not have are left out), else a generic view built from the values
/// (<see cref="GenericViewBuilder"/>).
/// </summary>
public static class ViewBuilder
{
    /// <summary>Builds the views of a device.</summary>
    public static NodeView Build(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var info = device.Info;
        var views = device.Views
            .Select(v => new ViewModel(v.Id, v.Title, Resolve(device, v.Widgets)))
            .Where(v => v.Widgets.Count > 0)
            .ToList();
        return WithRecommendations(views.Count > 0
            ? new NodeView(device.Node.Id, info.Id, info.FullName, info.Icon, info.Category, false, views)
            : GenericViewBuilder.Build(device) with { DeviceId = info.Id, Name = info.FullName }, device);
    }

    /// <summary>
    /// Every device with recommended settings gets the "Optimized settings" widget: at the top of its first view, unless a
    /// view has it already.
    /// </summary>
    private static NodeView WithRecommendations(NodeView view, Device device)
    {
        if (view.Views.Count == 0 || Flatten(view.Views.SelectMany(v => v.Widgets)).Any(w => w.Type == WidgetType.Recommendations)) return view;
        if (RecommendationsWidget(device, null) is not { } widget) return view;
        var first = view.Views[0];
        return view with { Views = [first with { Widgets = [widget, .. first.Widgets] }, .. view.Views.Skip(1)] };
    }

    private static IEnumerable<WidgetModel> Flatten(IEnumerable<WidgetModel> widgets) =>
        widgets.SelectMany(w => w.Widgets.Count > 0 ? Flatten(w.Widgets).Prepend(w) : [w]);

    private static WidgetModel? RecommendationsWidget(Device device, string? label)
    {
        var settings = device.Recommendations;
        if (settings.Count == 0) return null;
        return new WidgetModel
        {
            Type = WidgetType.Recommendations,
            Label = label ?? "Optimized settings",
            Text = $"Settings that make the {device.Info.Name} report reliably with CL.Domotics. {settings.Count(s => s.Applied)} of {settings.Count} in place.",
            State = settings,
            Actions = settings.All(s => s.Applied) ? [] : ["apply"],
        };
    }

    /// <summary>Resolves widget definitions against a device; widgets that do not apply are left out.</summary>
    public static IReadOnlyList<WidgetModel> Resolve(Device device, IEnumerable<WidgetDefinition> widgets)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(widgets);
        return [.. widgets.SelectMany(w => Resolve(device, w))];
    }

    private static IEnumerable<WidgetModel> Resolve(Device device, WidgetDefinition w)
    {
        switch (w.Type)
        {
            case WidgetType.Parameter:
                return ParameterWidget(device, w.Parameter!.Value, w.Label);
            case WidgetType.Parameters:
                return Parameters(device).SelectMany(p => ParameterWidget(device, p.Number, null, p.Endpoint));
            case WidgetType.Recommendations:
                return RecommendationsWidget(device, w.Label) is { } rw ? [rw] : [];
            case WidgetType.Button:
                return ButtonWidget(device, w);
            case WidgetType.Section:
                var children = Resolve(device, w.Widgets);
                return children.Count == 0 ? [] : [new WidgetModel { Type = w.Type, Label = w.Label ?? "", Widgets = children, Text = w.Text }];
            case WidgetType.CredentialSlots:
                return FeatureWidget(device, w);
            default:
                return ResolveValues(device.Node, w);
        }
    }

    // The widgets that only need the values of the node.
    internal static IReadOnlyList<WidgetModel> ResolveValues(ZWaveNode node, WidgetDefinition w) => [.. ValueWidgets(node, w)];

    private static IEnumerable<WidgetModel> ValueWidgets(ZWaveNode node, WidgetDefinition w)
    {
        switch (w.Type)
        {
            case WidgetType.Switch:
                return ValueWidget(node, w, w.Value ?? BinarySwitchCc.CurrentValue(), w.Target ?? TargetOf(node, w.Value ?? BinarySwitchCc.CurrentValue()));
            case WidgetType.Slider:
                return ValueWidget(node, w, w.Value ?? MultilevelSwitchCc.CurrentValue(), w.Target ?? TargetOf(node, w.Value ?? MultilevelSwitchCc.CurrentValue()));
            case WidgetType.Sensor or WidgetType.Meter:
                return ValueWidget(node, w, w.Value!.Value, null);
            case WidgetType.Select:
                return ValueWidget(node, w, w.Value!.Value, w.Target ?? (IsWriteable(node, w.Value!.Value) ? w.Value : null));
            case WidgetType.BinarySensor:
                var sensor = w.Value ?? node.Values.Keys.Where(k => k.CommandClass == CommandClasses.BinarySensor && k.Property != "supportedSensorTypes")
                    .OrderBy(k => k.Property, StringComparer.Ordinal).Cast<ValueId?>().FirstOrDefault();
                return sensor is null ? [] : ValueWidget(node, w, sensor.Value, null);
            case WidgetType.Battery:
                return ValueWidget(node, w with { Label = w.Label ?? "Battery", Unit = w.Unit ?? "%" }, w.Value ?? BatteryCc.Level(), null);
            case WidgetType.Event:
                return EventWidget(node, w);
            case WidgetType.Thermostat:
                return ThermostatWidget(node, w);
            case WidgetType.Info:
                var info = w.Value is { } iv && Exists(node, iv) ? Bind(node, iv) : null;
                return w.Value is not null && info is null && w.Text is null
                    ? []
                    : [new WidgetModel { Type = w.Type, Label = w.Label ?? info?.Metadata?.Label ?? "", Value = info, Text = w.Text, Unit = w.Unit ?? info?.Metadata?.Unit }];
            default:
                return [];
        }
    }

    private static IEnumerable<WidgetModel> ValueWidget(ZWaveNode node, WidgetDefinition w, ValueId value, ValueId? target)
    {
        if (!Exists(node, value)) return [];
        var bound = Bind(node, value);
        return [new WidgetModel
        {
            Type = w.Type,
            Label = w.Label ?? LabelOf(bound),
            Value = bound,
            Target = target,
            Unit = w.Unit ?? bound.Metadata?.Unit,
            On = w.On,
            Text = w.Text,
        }];
    }

    private static IEnumerable<WidgetModel> EventWidget(ZWaveNode node, WidgetDefinition w)
    {
        var v = w.Value!.Value;
        if (v.PropertyKey is not null) return ValueWidget(node, w, v, null);
        // No key: every value of the property (e.g. all variables of one notification type).
        var keys = node.Values.Keys
            .Where(k => k.CommandClass == v.CommandClass && k.Endpoint == v.Endpoint && k.Property == v.Property && k.PropertyKey is not null)
            .OrderBy(k => k.PropertyKey, StringComparer.Ordinal)
            .ToList();
        if (keys.Count == 0 && !Exists(node, v)) return [];
        return [new WidgetModel
        {
            Type = w.Type,
            Label = w.Label ?? v.Property,
            Value = Exists(node, v) ? Bind(node, v) : null,
            Bindings = keys.ToDictionary(k => k.PropertyKey!, k => Bind(node, k)),
            Text = w.Text,
        }];
    }

    private static IEnumerable<WidgetModel> ThermostatWidget(ZWaveNode node, WidgetDefinition w)
    {
        var setpoint = w.Bindings.TryGetValue("setpoint", out var s) ? s : ThermostatSetpointCc.Setpoint(1);
        if (!Exists(node, setpoint))
        {
            // The first setpoint the node has.
            var first = node.Values.Keys.Where(k => k.CommandClass == CommandClasses.ThermostatSetpoint && k.Property == "setpoint")
                .OrderBy(k => int.TryParse(k.PropertyKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) ? t : int.MaxValue)
                .Cast<ValueId?>().FirstOrDefault();
            if (w.Bindings.ContainsKey("setpoint") || first is null) return [];
            setpoint = first.Value;
        }
        var bindings = new Dictionary<string, BoundValue> { ["setpoint"] = Bind(node, setpoint) };
        var mode = w.Bindings.TryGetValue("mode", out var m) ? m : ThermostatModeCc.Mode();
        if (Exists(node, mode)) bindings["mode"] = Bind(node, mode);
        var temperature = w.Bindings.TryGetValue("temperature", out var t2) ? t2 : MultilevelSensorCc.SensorValue(1);
        if (Exists(node, temperature)) bindings["temperature"] = Bind(node, temperature);
        foreach (var (role, id) in w.Bindings.Where(b => b.Key is not ("setpoint" or "mode" or "temperature")))
        {
            if (Exists(node, id)) bindings[role] = Bind(node, id);
        }
        return [new WidgetModel
        {
            Type = w.Type,
            Label = w.Label ?? "Thermostat",
            Value = bindings["setpoint"],
            Target = setpoint,
            Bindings = bindings,
            Unit = w.Unit ?? bindings["setpoint"].Metadata?.Unit ?? "°C",
            Text = w.Text,
        }];
    }

    internal static IEnumerable<WidgetModel> ParameterWidget(Device device, int number, string? label, byte endpoint = 0)
    {
        var node = device.Node;
        var whole = ConfigurationCc.ParamValue(number, null, endpoint);
        var hidden = device.Settings.Where(s => s.IsHidden).Select(s => s.ValueId).ToHashSet();
        var partials = node.Metadata.Keys.Concat(node.Values.Keys)
            .Where(k => k.CommandClass == CommandClasses.Configuration && k.Endpoint == endpoint && k.Property == whole.Property && k.PropertyKey is not null)
            .Distinct().OrderBy(k => long.Parse(k.PropertyKey!, CultureInfo.InvariantCulture)).ToList();
        var ids = partials.Count > 0 ? partials : Exists(node, whole) ? [whole] : [];
        var recommended = device.Recommendations.ToDictionary(r => r.Value);
        return ids.Where(id => !hidden.Contains(id)).Select(id =>
        {
            var bound = Bind(node, id);
            var rec = recommended.GetValueOrDefault(id);
            return new WidgetModel
            {
                Type = WidgetType.Parameter,
                Label = label ?? bound.Metadata?.Label ?? $"Parameter {number}",
                Value = bound,
                Target = bound.Metadata?.Writeable == false ? null : id,
                Unit = bound.Metadata?.Unit,
                Parameter = number,
                Text = bound.Metadata?.Description,
                Recommended = rec is null ? null : new WidgetRecommendation(rec.Recommended, rec.Reason, rec.Applied),
            };
        });
    }

    internal static IEnumerable<(byte Endpoint, int Number)> Parameters(Device device) =>
        device.Settings.Where(s => s is { Parameter: not null, IsHidden: false }).Select(s => (s.ValueId.Endpoint, s.Parameter!.Value)).Distinct().Order();

    private static IEnumerable<WidgetModel> ButtonWidget(Device device, WidgetDefinition w)
    {
        var node = device.Node;
        if (w.Actions.Count > 0)
        {
            var functions = w.Actions.Select(device.Functions.Find).OfType<DeviceFunction>().ToList();
            return functions.Count == 0 ? [] : [new WidgetModel { Type = w.Type, Label = w.Label ?? functions[0].Label, Actions = [.. functions.Select(f => f.Name)], Text = w.Text }];
        }
        var target = (w.Target ?? w.Value)!.Value;
        if (!node.Supports(target.CommandClass, target.Endpoint) && !Exists(node, target)) return [];
        return [new WidgetModel
        {
            Type = w.Type,
            Label = w.Label ?? LabelOf(Bind(node, target)),
            Target = target,
            Press = w.Press ?? true,
            Text = w.Text,
        }];
    }

    private static IEnumerable<WidgetModel> FeatureWidget(Device device, WidgetDefinition w)
    {
        if (device.Features.FirstOrDefault(f => f.Id == w.Feature) is not { } feature) return [];
        var names = feature.Functions.Select(f => f.Name).ToList();
        return [new WidgetModel
        {
            Type = w.Type,
            Label = w.Label ?? feature.Id,
            Feature = feature.Id,
            Actions = w.Actions.Count == 0 ? names : [.. w.Actions.Where(names.Contains)],
            State = feature.State,
            Text = w.Text,
        }];
    }

    /// <summary>The value with its current state and metadata.</summary>
    public static BoundValue Bind(ZWaveNode node, ValueId id)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new BoundValue(id, node.GetValue(id), node.GetMetadata(id), node.GetState(id));
    }

    /// <summary>Whether the node has the value (a stored value or metadata).</summary>
    public static bool Exists(ZWaveNode node, ValueId id)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.HasValue(id) || node.GetMetadata(id) is not null;
    }

    private static bool IsWriteable(ZWaveNode node, ValueId id) => node.GetMetadata(id)?.Writeable == true;

    /// <summary>The write target of a value: "targetValue" next to a "currentValue", else the value itself when writeable.</summary>
    internal static ValueId? TargetOf(ZWaveNode node, ValueId value)
    {
        if (value.Property == "currentValue")
        {
            var target = value with { Property = "targetValue" };
            if (Exists(node, target) || node.Supports(value.CommandClass, value.Endpoint)) return target;
        }
        return IsWriteable(node, value) ? value : null;
    }

    internal static string LabelOf(BoundValue v) =>
        v.Metadata?.Label ?? (v.Id.PropertyKey is null ? v.Id.Property : $"{v.Id.Property} {v.Id.PropertyKey}");
}
