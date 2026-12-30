using System.Collections.Frozen;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js core/src/registries/Notifications.ts. The data itself is in NotificationTables.Data.cs.

/// <summary>What the event parameters of a notification state or event contain.</summary>
public enum NotificationParameterKind : byte
{
    /// <summary>A duration (one Duration report byte).</summary>
    Duration,
    /// <summary>An encapsulated command class.</summary>
    CommandClass,
    /// <summary>A named unsigned number.</summary>
    Value,
    /// <summary>One byte out of an enumeration.</summary>
    Enum,
}

/// <summary>Describes the event parameters of a notification state or event.</summary>
/// <param name="Kind">What the parameters contain.</param>
/// <param name="PropertyName">The name of the value, for <see cref="NotificationParameterKind.Value"/>.</param>
/// <param name="EnumValues">The enumeration, for <see cref="NotificationParameterKind.Enum"/>.</param>
/// <param name="Default">The enum value assumed when the parameter is missing.</param>
public sealed record NotificationParameterInfo(NotificationParameterKind Kind, string? PropertyName = null,
    IReadOnlyDictionary<int, string>? EnumValues = null, int? Default = null);

/// <summary>A notification state (part of a variable) or a stateless event.</summary>
/// <param name="Value">The event/state byte.</param>
/// <param name="Label">The label.</param>
public sealed record NotificationValueInfo(int Value, string Label)
{
    /// <summary>True for a state of a variable, false for a stateless event.</summary>
    public bool IsState { get; init; }

    /// <summary>The variable a state belongs to (null for events).</summary>
    public string? VariableName { get; init; }

    /// <summary>Whether the variable of this state may be reset to idle.</summary>
    public bool Idle { get; init; }

    /// <summary>A longer description.</summary>
    public string? Description { get; init; }

    /// <summary>What the event parameters contain, if anything.</summary>
    public NotificationParameterInfo? Parameter { get; init; }

    /// <summary>States whose variables are reset to idle when this event is received.</summary>
    public IReadOnlyList<int> IdleVariables { get; init; } = [];
}

/// <summary>A group of states that refer to the same logical variable (e.g. "Door state").</summary>
/// <param name="Name">The variable name (the value's property key).</param>
/// <param name="Idle">Whether the variable may be reset to idle.</param>
/// <param name="States">The states by value.</param>
public sealed record NotificationVariableInfo(string Name, bool Idle, IReadOnlyDictionary<int, NotificationValueInfo> States);

/// <summary>A notification type with its variables and events.</summary>
/// <param name="Type">The notification type.</param>
/// <param name="Name">The name (the value's property).</param>
/// <param name="Variables">Variables with their states.</param>
/// <param name="Events">Stateless events by value.</param>
public sealed record NotificationTypeInfo(int Type, string Name, IReadOnlyList<NotificationVariableInfo> Variables,
    IReadOnlyDictionary<int, NotificationValueInfo> Events)
{
    /// <summary>The event or state with the given value (zwave-js <c>getNotificationValue</c>), or null.</summary>
    public NotificationValueInfo? GetValue(int value)
    {
        if (Events.TryGetValue(value, out var e)) return e;
        foreach (var v in Variables)
            if (v.States.TryGetValue(value, out var s)) return s;
        return null;
    }

    /// <summary>The variable that contains a state value, or null.</summary>
    public NotificationVariableInfo? VariableOf(int stateValue)
    {
        foreach (var v in Variables)
            if (v.States.ContainsKey(stateValue)) return v;
        return null;
    }
}

/// <summary>The notification types, variables, states and events defined by the Z-Wave specification.</summary>
public static partial class NotificationTables
{
    private static readonly FrozenDictionary<int, NotificationTypeInfo> Table = Build().ToFrozenDictionary(t => t.Type);

    /// <summary>All known notification types.</summary>
    public static IReadOnlyCollection<NotificationTypeInfo> All => Table.Values;

    /// <summary>A notification type, or null when it is unknown.</summary>
    public static NotificationTypeInfo? Get(int type) => Table.GetValueOrDefault(type);

    /// <summary>A notification type by its name (the property of its values), or null.</summary>
    public static NotificationTypeInfo? GetByName(string name) => ByName.GetValueOrDefault(name);

    private static readonly FrozenDictionary<string, NotificationTypeInfo> ByName =
        Table.Values.GroupBy(t => t.Name).ToFrozenDictionary(g => g.Key, g => g.First());

    /// <summary>The name of a notification type, or "Unknown (0x..)".</summary>
    public static string GetName(int type) => Get(type)?.Name ?? $"Unknown ({Hex(type)})";

    /// <summary>The label of a state or event of a type, or "Unknown (0x..)".</summary>
    public static string GetValueName(int type, int value) => Get(type)?.GetValue(value)?.Label ?? $"Unknown ({Hex(value)})";

    internal static string Hex(int value) => "0x" + value.ToString(value > 0xFF ? "x4" : "x2", System.Globalization.CultureInfo.InvariantCulture);

    // Builders used by the generated data.
    private static NotificationTypeInfo T(int type, string name, NotificationVariableInfo[] variables, NotificationValueInfo[] events) =>
        new(type, name, variables, events.ToDictionary(e => e.Value));

    private static NotificationVariableInfo V(string name, bool idle, params NotificationValueInfo[] states) =>
        new(name, idle, states.ToDictionary(s => s.Value, s => s with { IsState = true, VariableName = name, Idle = idle }));

    private static NotificationValueInfo S(int value, string label, string? description = null, NotificationParameterInfo? parameter = null,
        int[]? idleVariables = null) => new(value, label) { Description = description, Parameter = parameter, IdleVariables = idleVariables ?? [] };

    private static NotificationValueInfo E(int value, string label, string? description = null, NotificationParameterInfo? parameter = null,
        int[]? idleVariables = null) => S(value, label, description, parameter, idleVariables);

    private static class P
    {
        public static NotificationParameterInfo Duration { get; } = new(NotificationParameterKind.Duration);
        public static NotificationParameterInfo CommandClass { get; } = new(NotificationParameterKind.CommandClass);
        public static NotificationParameterInfo Value(string propertyName) => new(NotificationParameterKind.Value, propertyName);
        public static NotificationParameterInfo Enum(Dictionary<int, string> values, int? @default = null) =>
            new(NotificationParameterKind.Enum, EnumValues: values, Default: @default);
    }
}
