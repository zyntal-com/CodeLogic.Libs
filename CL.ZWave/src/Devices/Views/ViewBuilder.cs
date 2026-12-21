using System.Globalization;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Cc.Management;
using CL.ZWave.Cc.Specialized;
using CL.ZWave.Core;
using CL.ZWave.Devices.Files;
using CL.ZWave.Nodes;

namespace CL.ZWave.Devices.Views;

/// <summary>
/// Builds a <see cref="NodeView"/> for a node: from its app file when it has one, with each widget resolved against
/// the node's values (widgets for values the node does not have are left out), else a generic view built from the
/// values (<see cref="GenericViewBuilder"/>).
/// </summary>
public static class ViewBuilder
{
    /// <summary>Builds the views of a node.</summary>
    public static NodeView Build(ZWaveNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var handler = node.Device as DeviceFileHandler;
        var name = handler is null ? $"Node {node.Id}" : $"{handler.File.Manufacturer} {handler.File.Name}";
        if (handler?.Entry.App is { } app)
        {
            var views = app.Views
                .Select(v => new ViewModel(v.Id, v.Title, Resolve(node, handler, v.Widgets)))
                .Where(v => v.Widgets.Count > 0)
                .ToList();
            if (views.Count > 0) return WithRecommendations(new NodeView(node.Id, handler.File.Id, name, app.Icon, app.Category, false, views), node, handler);
        }
        var generic = GenericViewBuilder.Build(node);
        return WithRecommendations(generic with { DeviceId = handler?.File.Id, Name = name }, node, handler);
    }

    /// <summary>
    /// Every device whose file recommends settings gets the "Optimized settings" widget: at the top of its first view,
    /// unless the app file places it itself.
    /// </summary>
    private static NodeView WithRecommendations(NodeView view, ZWaveNode node, DeviceFileHandler? handler)
    {
        if (handler is null || view.Views.Count == 0 || Flatten(view.Views.SelectMany(v => v.Widgets)).Any(w => w.Type == WidgetType.Recommendations)) return view;
        if (RecommendationsWidget(node, handler, null) is not { } widget) return view;
        var first = view.Views[0];
        return view with { Views = [first with { Widgets = [widget, .. first.Widgets] }, .. view.Views.Skip(1)] };
    }

    private static IEnumerable<WidgetModel> Flatten(IEnumerable<WidgetModel> widgets) =>
        widgets.SelectMany(w => w.Widgets.Count > 0 ? Flatten(w.Widgets).Prepend(w) : [w]);

    private static WidgetModel? RecommendationsWidget(ZWaveNode node, DeviceFileHandler handler, string? label)
    {
        var settings = handler.Recommendations;
        if (settings.Count == 0) return null;
        return new WidgetModel
        {
            Type = WidgetType.Recommendations,
            Label = label ?? "Optimized settings",
            Text = $"Settings that make the {handler.File.Name} report reliably with CL.ZWave. {settings.Count(s => s.Applied)} of {settings.Count} in place.",
            State = settings,
            Actions = settings.All(s => s.Applied) ? [] : ["apply"],
        };
    }

    /// <summary>Resolves widget definitions against a node; widgets that do not apply are left out.</summary>
    public static IReadOnlyList<WidgetModel> Resolve(ZWaveNode node, DeviceFileHandler? handler, IEnumerable<WidgetDefinition> widgets)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(widgets);
        var list = new List<WidgetModel>();
        foreach (var w in widgets) list.AddRange(Resolve(node, handler, w));
        return list;
    }

    private static IEnumerable<WidgetModel> Resolve(ZWaveNode node, DeviceFileHandler? handler, WidgetDefinition w)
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
            case WidgetType.Parameter:
                return ParameterWidget(node, w.Parameter!.Value, w.Label);
            case WidgetType.Parameters:
                return ParameterNumbers(node, handler).SelectMany(n => ParameterWidget(node, n, null));
            case WidgetType.Recommendations:
                return handler is not null && RecommendationsWidget(node, handler, w.Label) is { } rw ? [rw] : [];
            case WidgetType.Button:
                return ButtonWidget(node, handler, w);
            case WidgetType.Info:
                var info = w.Value is { } iv && Exists(node, iv) ? Bind(node, iv) : null;
                return w.Value is not null && info is null && w.Text is null
                    ? []
                    : [new WidgetModel { Type = w.Type, Label = w.Label ?? info?.Metadata?.Label ?? "", Value = info, Text = w.Text, Unit = w.Unit ?? info?.Metadata?.Unit }];
            case WidgetType.Section:
                var children = Resolve(node, handler, w.Widgets);
                return children.Count == 0 ? [] : [new WidgetModel { Type = w.Type, Label = w.Label ?? "", Widgets = children, Text = w.Text }];
            case WidgetType.CredentialSlots:
                return FeatureWidget(handler, w);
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

    internal static IEnumerable<WidgetModel> ParameterWidget(ZWaveNode node, int number, string? label)
    {
        var whole = ConfigurationCc.ParamValue(number);
        var partials = node.Metadata.Keys.Concat(node.Values.Keys)
            .Where(k => k.CommandClass == CommandClasses.Configuration && k.Endpoint == 0 && k.Property == whole.Property && k.PropertyKey is not null)
            .Distinct().OrderBy(k => long.Parse(k.PropertyKey!, CultureInfo.InvariantCulture)).ToList();
        var ids = partials.Count > 0 ? partials : Exists(node, whole) ? [whole] : [];
        var recommended = (node.Device as DeviceFileHandler)?.Recommendations.ToDictionary(r => r.Value);
        return ids.Select(id =>
        {
            var bound = Bind(node, id);
            var rec = recommended?.GetValueOrDefault(id);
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

    internal static IEnumerable<int> ParameterNumbers(ZWaveNode node, DeviceFileHandler? handler)
    {
        var numbers = new SortedSet<int>();
        if (handler is not null)
        {
            foreach (var p in handler.Parameters) numbers.Add(p.Number);
        }
        foreach (var k in node.Values.Keys.Concat(node.Metadata.Keys))
        {
            if (k.CommandClass == CommandClasses.Configuration && k.Endpoint == 0
                && int.TryParse(k.Property, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) numbers.Add(n);
        }
        return numbers;
    }

    private static IEnumerable<WidgetModel> ButtonWidget(ZWaveNode node, DeviceFileHandler? handler, WidgetDefinition w)
    {
        if (w.Feature is not null)
        {
            if (handler?.Features.GetValueOrDefault(w.Feature) is not { } feature) return [];
            var actions = w.Actions.Where(a => feature.Actions.Contains(a)).ToList();
            return actions.Count == 0 ? [] : [new WidgetModel { Type = w.Type, Label = w.Label ?? actions[0], Feature = w.Feature, Actions = actions, Text = w.Text }];
        }
        var target = (w.Target ?? w.Value)!.Value;
        if (!node.Supports(target.CommandClass, target.Endpoint) && !Exists(node, target)) return [];
        return [new WidgetModel
        {
            Type = w.Type,
            Label = w.Label ?? LabelOf(Bind(node, target)),
            Target = target,
            Press = w.Press is { } p ? DeviceFileHandler.ToValue(p) : true,
            Text = w.Text,
        }];
    }

    private static IEnumerable<WidgetModel> FeatureWidget(DeviceFileHandler? handler, WidgetDefinition w)
    {
        if (handler?.Features.GetValueOrDefault(w.Feature!) is not { } feature) return [];
        var actions = w.Actions.Count == 0 ? feature.Actions : [.. w.Actions.Where(a => feature.Actions.Contains(a))];
        return [new WidgetModel
        {
            Type = w.Type,
            Label = w.Label ?? feature.Id,
            Feature = feature.Id,
            Actions = actions,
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
