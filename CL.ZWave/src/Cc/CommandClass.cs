using CL.ZWave.Core;
using CL.ZWave.Serial.Api.Application;

namespace CL.ZWave.Cc;

/// <summary>
/// One command of a command class, incoming or outgoing. Outgoing commands are built with their arguments and
/// addressed with <see cref="NodeId"/> and <see cref="EndpointIndex"/>; incoming ones are parsed by
/// <see cref="CcRegistry"/> and carry where they came from and how they were encapsulated.
/// </summary>
/// <remarks>Ported from zwave-js <c>CommandClass</c> (cc/src/lib/CommandClass.ts).</remarks>
public abstract class CommandClass
{
    /// <summary>The command class.</summary>
    public abstract CommandClasses Cc { get; }

    /// <summary>The command within the class.</summary>
    public abstract byte Command { get; }

    /// <summary>Destination (outgoing) or source (incoming) node.</summary>
    public ushort NodeId { get; set; }

    /// <summary>Destination (outgoing) or source (incoming) endpoint; 0 is the root device.</summary>
    public byte EndpointIndex { get; set; }

    /// <summary>Encapsulations it was received in, or that the sender asked for.</summary>
    public EncapsulationFlags Encapsulation { get; set; }

    /// <summary>The security class it was received with (incoming).</summary>
    public SecurityClass? SecurityClass { get; set; }

    /// <summary>How it was addressed (incoming).</summary>
    public FrameType FrameType { get; set; }

    /// <summary>
    /// The bytes an incoming command was parsed from (CC ID, command, payload), after any decryption; empty for
    /// commands built here.
    /// </summary>
    public ReadOnlyMemory<byte> ReceivedBytes { get; internal set; }

    /// <summary>Writes the bytes after the command.</summary>
    protected virtual void WritePayload(PayloadWriter writer, CcContext context) { }

    /// <summary>The full frame: CC ID (1 or 2 bytes), command, payload.</summary>
    public virtual byte[] Serialize(CcContext context)
    {
        var writer = new PayloadWriter();
        WriteHeader(writer);
        WritePayload(writer, context);
        return writer.ToArray();
    }

    /// <summary>Writes CC ID and command.</summary>
    protected void WriteHeader(PayloadWriter writer)
    {
        var id = (ushort)Cc;
        if (id >= 0xF100) writer.UInt16(id);
        else writer.Byte((byte)id);
        // Manufacturer Proprietary has no command either: its payload starts with the manufacturer ID.
        if (Cc is not (CommandClasses.NoOperation or CommandClasses.ManufacturerProprietary)) writer.Byte(Command);
    }

    /// <summary>Whether sending this command should wait for a report from the node.</summary>
    public virtual bool ExpectsReport => false;

    /// <summary>Whether <paramref name="received"/> is the report this command waits for.</summary>
    public virtual bool IsExpectedReport(CommandClass received) => false;

    /// <summary>Values this command reports, keyed with its own endpoint.</summary>
    public virtual IEnumerable<ValueUpdate> GetValues() => [];

    /// <summary>
    /// Values this command reports, for commands whose meaning depends on what is stored already (zwave-js
    /// <c>persistValues</c>): the driver uses this one. The same as <see cref="GetValues()"/> for all others.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public virtual IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue) => GetValues();

    /// <summary>A value ID of this CC on this command's endpoint.</summary>
    protected ValueId Value(string property, string? propertyKey = null) => new(Cc, EndpointIndex, property, propertyKey);

    /// <summary>Copies addressing and receive info to an inner or derived command.</summary>
    public T AddressedLike<T>(T other) where T : CommandClass
    {
        other.NodeId = NodeId;
        other.EndpointIndex = EndpointIndex;
        other.Encapsulation = Encapsulation;
        other.SecurityClass = SecurityClass;
        other.FrameType = FrameType;
        return other;
    }

    /// <inheritdoc/>
    public override string ToString() => $"{GetType().Name} (node {NodeId}{(EndpointIndex != 0 ? $", endpoint {EndpointIndex}" : "")})";
}

/// <summary>A command that asks for a report of type <typeparamref name="TReport"/>.</summary>
/// <typeparam name="TReport">The report.</typeparam>
public abstract class CcGet<TReport> : CommandClass where TReport : CommandClass
{
    /// <inheritdoc/>
    public override bool ExpectsReport => true;

    /// <inheritdoc/>
    public sealed override bool IsExpectedReport(CommandClass received) => received is TReport report && Matches(report);

    /// <summary>Extra matching, e.g. the requested parameter number. True by default.</summary>
    protected virtual bool Matches(TReport report) => true;
}

/// <summary>A CC that carries another CC.</summary>
public interface IEncapsulatingCc
{
    /// <summary>The carried command (null when it could not be parsed or decrypted).</summary>
    CommandClass? Encapsulated { get; }
}

/// <summary>A CC that carries several CCs (Multi Command).</summary>
public interface IMultiEncapsulatingCc
{
    /// <summary>The carried commands.</summary>
    IReadOnlyList<CommandClass> EncapsulatedCommands { get; }
}

/// <summary>
/// A report that a node may split over several frames. The driver collects them and stores and delivers only the
/// merged one (zwave-js <c>PartialCCSessionManager</c>).
/// </summary>
public interface IPartialReport
{
    /// <summary>How many more frames follow; 0 in the last (or only) one.</summary>
    byte ReportsToFollow { get; }

    /// <summary>Tells apart reports of the same type that may arrive mixed, e.g. the group or parameter.</summary>
    int PartialSession { get; }

    /// <summary>Merges the frames.</summary>
    /// <param name="segments">All frames in the order they arrived; this one is the last.</param>
    CommandClass Merge(IReadOnlyList<CommandClass> segments);
}

/// <summary>A command the registry does not know (or could not parse); keeps the raw frame.</summary>
/// <param name="frame">The frame.</param>
/// <param name="reason">Why it is not typed, when parsing failed.</param>
/// <param name="error">The parser exception, when parsing failed.</param>
public sealed class UnknownCommand(CcFrame frame, string? reason = null, Exception? error = null) : CommandClass
{
    /// <summary>The parser's exception, if one failed (e.g. a <c>Security2DecodeException</c>).</summary>
    public Exception? Error => error;

    /// <summary>The raw frame.</summary>
    public CcFrame Frame => frame;

    /// <summary>Why it was not parsed, when a parser failed.</summary>
    public string? Reason => reason;

    /// <inheritdoc/>
    public override CommandClasses Cc => frame.CommandClass;

    /// <inheritdoc/>
    public override byte Command => frame.Command;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(frame.Payload.Span);
}
