using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

/// <summary>Parses one command of a CC from its frame.</summary>
public delegate CommandClass CcParser(CcFrame frame, CcContext context);

/// <summary>Everything the library knows about one command class.</summary>
/// <param name="CommandClass">The CC.</param>
/// <param name="ImplementedVersion">Highest version implemented here.</param>
/// <param name="Commands">Parsers per command byte.</param>
public sealed record CcDefinition(CommandClasses CommandClass, byte ImplementedVersion, IReadOnlyDictionary<byte, CcParser> Commands)
{
    /// <summary>Interview and refresh logic, when the CC has any.</summary>
    public ICcInterviewer? Interviewer { get; init; }

    /// <summary>
    /// Whether the CC may be sent without encryption even when the node is secure (zwave-js
    /// <c>isEncapsulationCC</c> and the CCs that are never encrypted).
    /// </summary>
    public bool NeverSecure { get; init; }

    /// <summary>Builds the command that sets a writeable value (null: the property is not writeable).</summary>
    public CcSetValue? SetValue { get; init; }

    /// <summary>Builds the Get that refreshes a value (null: it cannot be polled).</summary>
    public Func<ValueId, CommandClass?>? PollValue { get; init; }

    /// <summary>
    /// Writeable values that are only remembered, for use by a later command; nothing is sent. The second argument reads
    /// the stored values of the node.
    /// </summary>
    public Func<ValueId, Func<ValueId, object?>, bool>? StoreOnly { get; init; }

    /// <summary>
    /// For "split state" targets: the value that reflects a target once it is reached (e.g. targetValue →
    /// currentValue), updated optimistically after a successful set.
    /// </summary>
    public Func<ValueId, ValueId?>? CurrentValueFor { get; init; }

    /// <summary>Maps a Basic CC value onto this CC (zwave-js <c>setMappedBasicValue</c>), for actuator CCs.</summary>
    public Func<byte, int, IEnumerable<ValueUpdate>>? MapBasicValue { get; init; }

    /// <summary>A copy with more commands, or other parsers for the ones it has. For devices that add commands to a class.</summary>
    /// <param name="commands">Parsers per command byte.</param>
    public CcDefinition WithCommands(IReadOnlyDictionary<byte, CcParser> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var all = new Dictionary<byte, CcParser>(Commands);
        foreach (var (command, parser) in commands) all[command] = parser;
        return this with { Commands = all };
    }
}

/// <summary>Builds the command for setting a value.</summary>
/// <param name="id">The value.</param>
/// <param name="value">The new value.</param>
/// <param name="options">Transition duration and similar.</param>
public delegate CommandClass? CcSetValue(ValueId id, object? value, ValueSetOptions options);

/// <summary>Options for setting a value.</summary>
public sealed record ValueSetOptions
{
    /// <summary>No options.</summary>
    public static ValueSetOptions None { get; } = new();

    /// <summary>Transition duration for CCs that support one.</summary>
    public Duration? TransitionDuration { get; init; }

    /// <summary>How the node differs from the specification. Set by the driver.</summary>
    internal Devices.DeviceQuirks Quirks { get; init; } = Devices.DeviceQuirks.None;

    /// <summary>Volume for Sound Switch and similar.</summary>
    public int? Volume { get; init; }

    /// <summary>
    /// The node's stored values, for CCs whose Set depends on them (Configuration: the value size and format of a
    /// parameter, and the other bit fields of a partial parameter). Set by the driver.
    /// </summary>
    public IReadOnlyDictionary<ValueId, object?>? StoredValues { get; init; }
}

/// <summary>
/// The table of implemented CCs. An explicit list instead of reflection, so the library stays trimming- and
/// AOT-friendly. Unknown CCs and commands parse as <see cref="UnknownCommand"/>.
/// </summary>
public static partial class CcRegistry
{
    private static readonly Lazy<IReadOnlyDictionary<CommandClasses, CcDefinition>> Table = new(() =>
    {
        var d = new Dictionary<CommandClasses, CcDefinition>();
        foreach (var def in AllDefinitions()) d[def.CommandClass] = def;
        return d;
    });

    /// <summary>All definitions.</summary>
    public static IReadOnlyCollection<CcDefinition> Definitions => (IReadOnlyCollection<CcDefinition>)Table.Value.Values;

    /// <summary>The definition of a CC, or null.</summary>
    public static CcDefinition? Get(CommandClasses cc) => Table.Value.GetValueOrDefault(cc);

    // Security, wrappers and the protocol itself: a device cannot change these.
    private static readonly HashSet<CommandClasses> Locked =
    [
        CommandClasses.Security, CommandClasses.Security2, CommandClasses.TransportService, CommandClasses.Supervision,
        CommandClasses.MultiChannel, CommandClasses.MultiCommand, CommandClasses.CRC16Encapsulation, CommandClasses.NoOperation,
        CommandClasses.ZWaveProtocol, CommandClasses.ZWaveLongRange,
    ];

    /// <summary>
    /// Whether devices can have their own definition of the CC. Not for security, encapsulation and protocol classes.
    /// </summary>
    public static bool CanBeOverridden(CommandClasses cc) => !Locked.Contains(cc);

    /// <summary>The definition of a CC for one node: its device's own (<see cref="CcContext.GetDefinition"/>), else the standard one, or null.</summary>
    /// <param name="cc">The CC.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="context">Knows the devices.</param>
    public static CcDefinition? Get(CommandClasses cc, ushort nodeId, CcContext context) =>
        (CanBeOverridden(cc) ? context.GetDefinition(nodeId, cc) : null) ?? Get(cc);

    /// <summary>Whether the CC is implemented.</summary>
    public static bool IsImplemented(CommandClasses cc) => Table.Value.ContainsKey(cc);

    /// <summary>The implemented version (0 when not implemented).</summary>
    public static byte ImplementedVersion(CommandClasses cc) => Get(cc)?.ImplementedVersion ?? 0;

    /// <summary>
    /// Parses CC bytes. Never throws for malformed input: an unknown or malformed command becomes
    /// <see cref="UnknownCommand"/> (with <see cref="UnknownCommand.Reason"/> set when a parser failed).
    /// </summary>
    public static CommandClass Parse(ReadOnlyMemory<byte> data, ushort nodeId, CcContext context, byte endpointIndex = 0,
        FrameType frameType = FrameType.Singlecast)
    {
        CcFrame frame;
        try
        {
            frame = CcFrame.Parse(data, nodeId, endpointIndex, frameType);
        }
        catch (PayloadTooShortException ex)
        {
            return new UnknownCommand(new CcFrame(data.Length > 0 ? (CommandClasses)data.Span[0] : CommandClasses.NoOperation, 0,
                ReadOnlyMemory<byte>.Empty, nodeId, endpointIndex, frameType), ex.Message) { NodeId = nodeId, EndpointIndex = endpointIndex, FrameType = frameType };
        }
        return Parse(frame, context);
    }

    // The bytes a split frame was made from.
    internal static byte[] FrameBytes(CcFrame frame)
    {
        var id = (ushort)frame.CommandClass;
        // The frame as it was received: CcFrame.Parse gives these a command that is not in the bytes, or splits it.
        if (frame.CommandClass == CommandClasses.NoOperation) return [(byte)id];
        if (frame.CommandClass == CommandClasses.ManufacturerProprietary) return [(byte)id, .. frame.Payload.Span];
        if (frame is { CommandClass: CommandClasses.TransportService, Payload.Length: > 0 })
            return [(byte)id, (byte)(frame.Command | frame.Payload.Span[0]), .. frame.Payload.Span[1..]];
        var header = id >= 0xF100 ? 3 : 2;
        var bytes = new byte[header + frame.Payload.Length];
        if (id >= 0xF100)
        {
            bytes[0] = (byte)(id >> 8);
            bytes[1] = (byte)id;
        }
        else
        {
            bytes[0] = (byte)id;
        }
        bytes[header - 1] = frame.Command;
        frame.Payload.Span.CopyTo(bytes.AsSpan(header));
        return bytes;
    }

    /// <summary>Parses a split frame; see <see cref="Parse(ReadOnlyMemory{byte}, ushort, CcContext, byte, FrameType)"/>.</summary>
    public static CommandClass Parse(CcFrame frame, CcContext context)
    {
        CommandClass cc;
        var def = Get(frame.CommandClass, frame.NodeId, context);
        if (def is null || !def.Commands.TryGetValue(frame.Command, out var parser))
        {
            cc = new UnknownCommand(frame);
        }
        else
        {
            try
            {
                cc = parser(frame, context);
            }
            catch (Exception ex) when (ex is PayloadTooShortException or ArgumentException or IndexOutOfRangeException or InvalidOperationException)
            {
                cc = new UnknownCommand(frame, ex.Message, ex);
            }
        }
        cc.NodeId = frame.NodeId;
        cc.EndpointIndex = frame.EndpointIndex;
        cc.FrameType = frame.FrameType;
        cc.ReceivedBytes = FrameBytes(frame);
        return cc;
    }
}
