using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

/// <summary>
/// Any command, given as bytes: for commands this library does not know, and for trying things out. It is sent like every
/// other command, with the node's encryption and its queue.
/// </summary>
/// <param name="commandClass">The command class.</param>
/// <param name="command">The command byte.</param>
/// <param name="payload">The bytes after the command.</param>
/// <param name="reportCommand">
/// The command byte of the answer to wait for, in the same class; null when there is none. The bytes of the answer are in
/// <see cref="CommandClass.ReceivedBytes"/>.
/// </param>
/// <remarks>
/// Manufacturer Proprietary has no command byte; use <see cref="Specialized.ManufacturerProprietaryCommand"/> for it.
/// </remarks>
public sealed class RawCommand(CommandClasses commandClass, byte command, ReadOnlyMemory<byte> payload = default, byte? reportCommand = null) : CommandClass
{
    /// <summary>The bytes after the command.</summary>
    public ReadOnlyMemory<byte> Payload => payload;

    /// <inheritdoc/>
    public override CommandClasses Cc => commandClass;

    /// <inheritdoc/>
    public override byte Command => command;

    /// <inheritdoc/>
    public override bool ExpectsReport => reportCommand is not null;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) => reportCommand is { } report && received.Cc == commandClass && received.Command == report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(payload.Span);
}
