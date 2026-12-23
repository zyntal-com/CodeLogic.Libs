using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Nodes;

namespace CL.Domotics.Protocols.ZWave.Devices.Views;

/// <summary>
/// Builds a view from a node's values alone, for devices without views: switches and dimmers, thermostats,
/// sensors, meters, notification states and the battery on a main view, and every configuration parameter on a
/// settings view.
/// </summary>
public static class GenericViewBuilder
{
    // Notification values that are bookkeeping, not states.
    private static readonly HashSet<string> InternalProperties = new(StringComparer.Ordinal)
    {
        "supportsV1Alarm", "supportedNotificationTypes", "notificationMode", "lastRefresh", "alarmType", "alarmLevel",
        "supportedSensorTypes",
    };

    /// <summary>Builds the generic view.</summary>
    public static NodeView Build(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var node = device.Node;
        var main = new List<WidgetModel>();
        var endpoints = new List<byte> { 0 };
        endpoints.AddRange(node.EndpointIndexes);
        foreach (var ep in endpoints) main.AddRange(Endpoint(device, ep, endpoints.Count > 1));
        main.AddRange(Resolve(node, new WidgetDefinition { Type = WidgetType.Battery }));

        var settings = ViewBuilder.Parameters(device)
            .SelectMany(p => ViewBuilder.ParameterWidget(device, p.Number, null, p.Endpoint)).ToList();

        var views = new List<ViewModel>();
        if (main.Count > 0) views.Add(new ViewModel("main", "Device", main));
        if (settings.Count > 0) views.Add(new ViewModel("settings", "Settings", settings));
        var (icon, category) = Guess(node);
        return new NodeView(node.Id, null, $"Node {node.Id}", icon, category, true, views);
    }

    private static IEnumerable<WidgetModel> Endpoint(Device device, byte ep, bool multi)
    {
        var node = device.Node;
        string? Label(string label) => multi && ep > 0 ? device.Info.Endpoints.GetValueOrDefault(ep) ?? $"{label} ({ep})" : null;
        var list = new List<WidgetModel>();
        if (node.Supports(CommandClasses.BinarySwitch, ep))
            list.AddRange(Resolve(node, new WidgetDefinition { Type = WidgetType.Switch, Value = BinarySwitchCc.CurrentValue(ep), Label = Label("Switch") }));
        if (node.Supports(CommandClasses.MultilevelSwitch, ep))
            list.AddRange(Resolve(node, new WidgetDefinition { Type = WidgetType.Slider, Value = MultilevelSwitchCc.CurrentValue(ep), Label = Label("Level") }));

        var values = node.Values.Keys.Concat(node.Metadata.Keys).Where(k => k.Endpoint == ep).Distinct()
            .OrderBy(k => k.CommandClass).ThenBy(k => k.Property, StringComparer.Ordinal).ThenBy(k => k.PropertyKey, StringComparer.Ordinal).ToList();

        var setpoints = values.Where(k => k.CommandClass == CommandClasses.ThermostatSetpoint && k.Property == "setpoint").ToList();
        if (setpoints.Count > 0)
        {
            var thermostat = new WidgetDefinition
            {
                Type = WidgetType.Thermostat,
                Bindings = new Dictionary<string, ValueId>
                {
                    ["setpoint"] = setpoints.Contains(Cc.Specialized.ThermostatSetpointCc.Setpoint(1, ep)) ? Cc.Specialized.ThermostatSetpointCc.Setpoint(1, ep) : setpoints[0],
                    ["mode"] = Cc.Specialized.ThermostatModeCc.Mode(ep),
                    ["temperature"] = MultilevelSensorCc.SensorValue(1, ep),
                },
            };
            list.AddRange(Resolve(node, thermostat));
            var main = thermostat.Bindings["setpoint"];
            foreach (var other in setpoints.Where(s => s != main))
                list.AddRange(Resolve(node, new WidgetDefinition { Type = WidgetType.Slider, Value = other, Target = other }));
        }

        foreach (var k in values)
        {
            if (InternalProperties.Contains(k.Property)) continue;
            var widget = k.CommandClass switch
            {
                CommandClasses.MultilevelSensor when k.Property != "supportedSensorTypes" && !k.Property.StartsWith("supported", StringComparison.Ordinal)
                    => new WidgetDefinition { Type = WidgetType.Sensor, Value = k },
                CommandClasses.Meter when k.Property == "value" => new WidgetDefinition { Type = WidgetType.Meter, Value = k },
                CommandClasses.BinarySensor => new WidgetDefinition { Type = WidgetType.BinarySensor, Value = k },
                CommandClasses.Notification when k.PropertyKey is not null and not "unknown" => new WidgetDefinition { Type = WidgetType.Sensor, Value = k },
                _ => null,
            };
            if (widget is not null) list.AddRange(Resolve(node, widget));
        }
        return list;
    }

    private static IReadOnlyList<WidgetModel> Resolve(ZWaveNode node, WidgetDefinition w) => ViewBuilder.ResolveValues(node, w);

    private static (string Icon, string Category) Guess(ZWaveNode node)
    {
        if (node.Supports(CommandClasses.ThermostatSetpoint)) return ("thermostat", "climate");
        if (node.Supports(CommandClasses.UserCode) || node.Supports(CommandClasses.DoorLock)) return ("lock", "security");
        if (node.Supports(CommandClasses.MultilevelSwitch)) return ("dimmer", "lighting");
        if (node.Supports(CommandClasses.Meter)) return ("plug", "energy");
        if (node.Supports(CommandClasses.BinarySwitch)) return ("switch", "lighting");
        if (node.Supports(CommandClasses.MultilevelSensor) || node.Supports(CommandClasses.BinarySensor)) return ("sensor", "sensors");
        return ("device", "other");
    }
}
