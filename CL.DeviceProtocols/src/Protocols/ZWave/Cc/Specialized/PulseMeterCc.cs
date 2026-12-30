using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, section 2.2.80); zwave-js does not have this command class.

/// <summary>Pulse Meter CC (0x35, deprecated by Meter CC): the pulses counted by e.g. a gas or water meter.</summary>
public static class PulseMeterCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x04;
    /// <summary>Report.</summary>
    public const byte Report = 0x05;

    /// <summary>"pulseCount" (an unsigned 32-bit number).</summary>
    public static ValueId PulseCount(byte endpoint = 0) => new(CommandClasses.PulseMeter, endpoint, "pulseCount");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.PulseMeter, 1, new Dictionary<byte, CcParser>
    {
        [Get] = (_, _) => new PulseMeterGet(),
        [Report] = (f, _) => new PulseMeterReport(f.Reader().ReadUInt32()),
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying pulse count...");
            return (await ctx.GetAsync(new PulseMeterGet(), ct).ConfigureAwait(false)).Ok();
        }),
        PollValue = id => id.Property == "pulseCount" ? new PulseMeterGet() : null,
    };
}

/// <summary>Asks for the pulse count.</summary>
public sealed class PulseMeterGet : CcGet<PulseMeterReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.PulseMeter;

    /// <inheritdoc/>
    public override byte Command => PulseMeterCc.Get;
}

/// <summary>The pulse count.</summary>
/// <param name="pulseCount">Pulses counted.</param>
public sealed class PulseMeterReport(uint pulseCount) : CommandClass
{
    /// <summary>Pulses counted.</summary>
    public uint PulseCount => pulseCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.PulseMeter;

    /// <inheritdoc/>
    public override byte Command => PulseMeterCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt32(pulseCount);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(PulseMeterCc.PulseCount(EndpointIndex), pulseCount, ValueMetadata.ReadOnlyNumber("Pulse count", 0, uint.MaxValue));
    }
}
