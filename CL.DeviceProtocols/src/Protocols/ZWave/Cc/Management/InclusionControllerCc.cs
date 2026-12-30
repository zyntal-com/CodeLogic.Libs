using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

// Ported from zwave-js cc/src/cc/InclusionControllerCC.ts (implemented version 1) and the InclusionController* enums in
// cc/src/lib/_Types.ts.

/// <summary>An inclusion step one controller asks another to carry out.</summary>
/// <remarks>Ported from zwave-js <c>InclusionControllerStep</c>.</remarks>
public enum InclusionControllerStep : byte
{
    /// <summary>Include a node on behalf of the inclusion controller (proxy inclusion).</summary>
    ProxyInclusion = 0x01,
    /// <summary>Bootstrap a node with S0.</summary>
    S0Inclusion = 0x02,
    /// <summary>Replace a failed node on behalf of the inclusion controller.</summary>
    ProxyInclusionReplace = 0x03,
}

/// <summary>Outcome of an inclusion step.</summary>
/// <remarks>Ported from zwave-js <c>InclusionControllerStatus</c>.</remarks>
public enum InclusionControllerStatus : byte
{
    /// <summary>The step succeeded.</summary>
    Ok = 0x01,
    /// <summary>The user rejected the step.</summary>
    UserRejected = 0x02,
    /// <summary>The step failed.</summary>
    Failed = 0x03,
    /// <summary>The step is not supported.</summary>
    NotSupported = 0x04,
}

/// <summary>
/// Inclusion Controller CC (0x74): lets an inclusion controller hand a newly included node to the SIS for the steps it
/// cannot do itself (security bootstrapping, proxy inclusion), and report back when a step is done. No interview, no values.
/// </summary>
/// <remarks>
/// Ported from zwave-js <c>InclusionControllerCC</c>. Only the commands are ported; acting on an Initiate (zwave-js
/// <c>handleInclusionControllerCCInitiateProxyInclusion</c> / <c>...Replace</c>) is not part of the driver yet.
/// </remarks>
public static class InclusionControllerCc
{
    /// <summary>Initiate.</summary>
    public const byte Initiate = 0x01;
    /// <summary>Complete.</summary>
    public const byte Complete = 0x02;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.InclusionController, 1, new Dictionary<byte, CcParser>
    {
        [Initiate] = InclusionControllerInitiate.Parse,
        [Complete] = InclusionControllerComplete.Parse,
    });

    internal static InclusionControllerStep ParseStep(byte value) =>
        Enum.IsDefined((InclusionControllerStep)value)
            ? (InclusionControllerStep)value
            : throw new ArgumentException($"Invalid inclusion controller step {value}.");
}

/// <summary>Asks the receiving controller (the SIS) to carry out an inclusion step for a node.</summary>
/// <remarks>Ported from zwave-js <c>InclusionControllerCCInitiate</c>.</remarks>
/// <param name="includedNodeId">The node the step is about.</param>
/// <param name="step">The step.</param>
public sealed class InclusionControllerInitiate(byte includedNodeId, InclusionControllerStep step) : CommandClass
{
    /// <summary>The node the step is about.</summary>
    public byte IncludedNodeId => includedNodeId;

    /// <summary>The step.</summary>
    public InclusionControllerStep Step => step;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.InclusionController;

    /// <inheritdoc/>
    public override byte Command => InclusionControllerCc.Initiate;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(includedNodeId).Byte((byte)step);

    internal static InclusionControllerInitiate Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var node = r.ReadByte();
        return new InclusionControllerInitiate(node, InclusionControllerCc.ParseStep(r.ReadByte()));
    }
}

/// <summary>Reports that an inclusion step is done, and how it went.</summary>
/// <remarks>Ported from zwave-js <c>InclusionControllerCCComplete</c>.</remarks>
/// <param name="step">The step.</param>
/// <param name="status">How it went. Not validated when parsing (as in zwave-js).</param>
public sealed class InclusionControllerComplete(InclusionControllerStep step, InclusionControllerStatus status) : CommandClass
{
    /// <summary>The step.</summary>
    public InclusionControllerStep Step => step;

    /// <summary>How it went.</summary>
    public InclusionControllerStatus Status => status;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.InclusionController;

    /// <inheritdoc/>
    public override byte Command => InclusionControllerCc.Complete;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)step).Byte((byte)status);

    internal static InclusionControllerComplete Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var step = InclusionControllerCc.ParseStep(r.ReadByte());
        return new InclusionControllerComplete(step, (InclusionControllerStatus)r.ReadByte());
    }
}
