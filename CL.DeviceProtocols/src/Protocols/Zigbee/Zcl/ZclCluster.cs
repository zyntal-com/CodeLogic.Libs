namespace CL.DeviceProtocols.Protocols.Zigbee.Zcl;

/// <summary>A cluster: things that belong together, e.g. everything about on and off.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name, as zigbee-herdsman has it.</param>
public sealed class ZclCluster(ushort Id, string Name)
{
    /// <summary>Its number.</summary>
    public ushort Id { get; } = Id;

    /// <summary>Its name, as zigbee-herdsman has it.</summary>
    public string Name { get; } = Name;

    /// <summary>The number of the manufacturer whose own cluster it is, or null for one of the standard.</summary>
    public ushort? Manufacturer { get; init; }

    /// <summary>Its values.</summary>
    public IReadOnlyList<ZclAttribute> Attributes { get; init; } = [];

    /// <summary>The commands to a device that has it.</summary>
    public IReadOnlyList<ZclCommand> Commands { get; init; } = [];

    /// <summary>The commands from a device that has it.</summary>
    public IReadOnlyList<ZclCommand> Responses { get; init; } = [];

    /// <summary>One of its values by number. The one of the manufacturer goes first, when there is one.</summary>
    /// <param name="id">The number.</param>
    /// <param name="manufacturer">The number of the manufacturer in the frame, or null.</param>
    public ZclAttribute? Attribute(ushort id, ushort? manufacturer = null) =>
        (manufacturer is null ? null : Attributes.FirstOrDefault(a => a.Id == id && a.Manufacturer == manufacturer)) ?? Attributes.FirstOrDefault(a => a.Id == id && a.Manufacturer is null);

    /// <summary>One of its values by name.</summary>
    /// <exception cref="KeyNotFoundException">There is none.</exception>
    public ZclAttribute this[string name] => Attributes.FirstOrDefault(a => a.Name == name) ?? throw new KeyNotFoundException($"The cluster {Name} has no attribute \"{name}\".");

    /// <summary>A command by its number.</summary>
    /// <param name="id">The number.</param>
    /// <param name="fromDevice">Whether the device that has the cluster sends it.</param>
    public ZclCommand? Command(byte id, bool fromDevice) => (fromDevice ? Responses : Commands).FirstOrDefault(c => c.Id == id);

    /// <summary>A command to a device by its name.</summary>
    /// <exception cref="KeyNotFoundException">There is none.</exception>
    public ZclCommand Command(string name) => Commands.FirstOrDefault(c => c.Name == name) ?? throw new KeyNotFoundException($"The cluster {Name} has no command \"{name}\".");

    /// <summary>This one with what a product adds to it, or has in another way.</summary>
    /// <param name="more">The additions.</param>
    public ZclCluster With(ZclCluster more)
    {
        ArgumentNullException.ThrowIfNull(more);
        return new(Id, Name)
        {
            Manufacturer = more.Manufacturer ?? Manufacturer,
            Attributes = [.. more.Attributes, .. Attributes.Where(a => !more.Attributes.Any(m => m.Id == a.Id && m.Manufacturer == a.Manufacturer))],
            Commands = [.. more.Commands, .. Commands.Where(c => !more.Commands.Any(m => m.Id == c.Id))],
            Responses = [.. more.Responses, .. Responses.Where(c => !more.Responses.Any(m => m.Id == c.Id))],
        };
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>A value in a cluster.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its type.</param>
/// <param name="Manufacturer">The number of the manufacturer whose own value it is, or null for one of the standard.</param>
public sealed record ZclAttribute(ushort Id, string Name, ZclType Type, ushort? Manufacturer = null)
{
    /// <summary>Whether the number that usually means "no value" is a real value here.</summary>
    public bool HasNoInvalid { get; init; }
}

/// <summary>A command of a cluster.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name.</param>
/// <param name="Parameters">What it has with it, in this order.</param>
public sealed record ZclCommand(byte Id, string Name, params IReadOnlyList<ZclParameter> Parameters)
{
    /// <summary>The number of the command that answers it, or null when there is none.</summary>
    public byte? Response { get; init; }
}

/// <summary>A value that a command has with it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its type.</param>
/// <param name="When">When it is there; null for always.</param>
public sealed record ZclParameter(string Name, ZclType Type, ZclCondition? When = null);

/// <summary>When a parameter is part of a command: it depends on one before it, or on whether there are bytes left.</summary>
/// <param name="Kind">What is looked at.</param>
/// <param name="Parameter">The parameter before it, or null.</param>
/// <param name="Value">What it must be, or must have.</param>
/// <param name="Offset">The first bit that is looked at.</param>
/// <param name="Size">How many bits are looked at.</param>
/// <param name="Not">Whether it is the other way round.</param>
/// <param name="And">Another condition that must be so too, or null.</param>
public sealed record ZclCondition(ZclConditionKind Kind, string? Parameter, long Value, int Offset = 0, int Size = 0, bool Not = false, ZclCondition? And = null);

/// <summary>What a <see cref="ZclCondition"/> looks at.</summary>
public enum ZclConditionKind
{
    /// <summary>At least so many bytes are left.</summary>
    BytesLeft,
    /// <summary>All bits of a mask are set.</summary>
    BitsSet,
    /// <summary>Some bits have a value.</summary>
    BitsEqual,
    /// <summary>A parameter has a value.</summary>
    Equal,
    /// <summary>A parameter is greater.</summary>
    Greater,
}
