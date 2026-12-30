using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ManufacturerProprietaryCC.ts (implemented version 1).

/// <summary>
/// Manufacturer Proprietary CC (0x91): vendor-defined data after a 16-bit manufacturer ID. Only the generic form is
/// implemented: the manufacturer ID and the raw payload, without vendor-specific subclasses.
/// </summary>
/// <remarks>
/// The CC has no command byte: <see cref="CcFrame.Parse"/> hands the whole payload (manufacturer ID first) to the parser
/// registered under command 0. zwave-js only interviews this CC through vendor-specific subclasses, so there is no
/// interviewer here.
/// </remarks>
public static class ManufacturerProprietaryCc
{
    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ManufacturerProprietary, 1, new Dictionary<byte, CcParser>
    {
        [0] = ManufacturerProprietaryCommand.Parse,
    });
}

/// <summary>A Manufacturer Proprietary command: manufacturer ID and raw data.</summary>
/// <param name="manufacturerId">The manufacturer ID.</param>
/// <param name="data">The data after the manufacturer ID.</param>
/// <param name="expectsResponse">
/// Whether sending waits for a Manufacturer Proprietary response with the same manufacturer ID (zwave-js
/// <c>sendAndReceiveData</c>).
/// </param>
public sealed class ManufacturerProprietaryCommand(ushort manufacturerId, ReadOnlyMemory<byte> data = default, bool expectsResponse = false)
    : CommandClass
{
    /// <summary>The manufacturer ID.</summary>
    public ushort ManufacturerId => manufacturerId;

    /// <summary>The data after the manufacturer ID.</summary>
    public ReadOnlyMemory<byte> Data => data;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ManufacturerProprietary;

    /// <summary>The high byte of the manufacturer ID, which takes the place of the command byte on the wire.</summary>
    public override byte Command => (byte)(manufacturerId >> 8);

    /// <inheritdoc/>
    public override bool ExpectsReport => expectsResponse;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) =>
        expectsResponse && received is ManufacturerProprietaryCommand m && m.ManufacturerId == manufacturerId;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)manufacturerId).Bytes(data.Span);

    internal static ManufacturerProprietaryCommand Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var id = r.ReadUInt16();
        return new ManufacturerProprietaryCommand(id, frame.Payload[2..]);
    }
}
