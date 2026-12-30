using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, section 2.2.66); zwave-js does not have this command class.

/// <summary>Move To Position Window Covering CC (0x51, obsolete): the position of a window covering.</summary>
public static class MoveToPositionWindowCoveringCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"currentValue": 0 closed to 99 open.</summary>
    public static ValueId CurrentValue(byte endpoint = 0) => new(CommandClasses.MoveToPositionWindowCovering, endpoint, "currentValue");
    /// <summary>"targetValue": 0 closed to 99 open.</summary>
    public static ValueId TargetValue(byte endpoint = 0) => new(CommandClasses.MoveToPositionWindowCovering, endpoint, "targetValue");

    /// <summary>Metadata of "currentValue".</summary>
    public static ValueMetadata CurrentValueMetadata { get; } = ValueMetadata.ReadOnlyNumber("Current value", 0, 99);
    /// <summary>Metadata of "targetValue".</summary>
    public static ValueMetadata TargetValueMetadata { get; } = ValueMetadata.Number("Target value", 0, 99);

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.MoveToPositionWindowCovering, 1, new Dictionary<byte, CcParser>
    {
        [Set] = (f, _) => new MoveToPositionSet(f.Reader().ReadByte()),
        [Get] = (_, _) => new MoveToPositionGet(),
        [Report] = (f, _) => new MoveToPositionReport(f.Reader().ReadByte()),
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) => id.Property == "targetValue" ? new MoveToPositionSet(Position(value)) : null,
        PollValue = id => id.Property is "currentValue" or "targetValue" ? new MoveToPositionGet() : null,
        CurrentValueFor = id => id.Property == "targetValue" ? CurrentValue(id.Endpoint) : null,
    };

    // 100 to 254 are reserved and must not be sent.
    private static byte Position(object? value)
    {
        var position = Sg2.InRange(value, 0, 255, "Position");
        return position is <= 99 or 255 ? (byte)position : throw new ArgumentException($"Position must be 0 to 99, or 255 for open, got {position}.");
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // Reports have no target, but it can be set.
            ctx.SetMetadata(TargetValue(ctx.EndpointIndex), TargetValueMetadata);
            return RefreshValuesAsync(ctx, ct);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying window covering position...");
            return (await ctx.GetAsync(new MoveToPositionGet(), ct).ConfigureAwait(false)).Ok();
        }
    }
}

/// <summary>Moves a window covering.</summary>
/// <param name="position">0 closed to 99 open; 255 is open too.</param>
public sealed class MoveToPositionSet(byte position) : CommandClass
{
    /// <summary>The position.</summary>
    public byte Position => position;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MoveToPositionWindowCovering;

    /// <inheritdoc/>
    public override byte Command => MoveToPositionWindowCoveringCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(position);
}

/// <summary>Asks for the position.</summary>
public sealed class MoveToPositionGet : CcGet<MoveToPositionReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MoveToPositionWindowCovering;

    /// <inheritdoc/>
    public override byte Command => MoveToPositionWindowCoveringCc.Get;
}

/// <summary>The position, also while it moves.</summary>
/// <param name="position">0 closed to 99 open; 255 is open too.</param>
public sealed class MoveToPositionReport(byte position) : CommandClass
{
    /// <summary>The position as it was reported.</summary>
    public byte Position => position;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MoveToPositionWindowCovering;

    /// <inheritdoc/>
    public override byte Command => MoveToPositionWindowCoveringCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(position);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (position is > 99 and < 255) yield break; // reserved
        yield return new ValueUpdate(MoveToPositionWindowCoveringCc.CurrentValue(EndpointIndex), CcEncoding.ParseLevel(position),
            MoveToPositionWindowCoveringCc.CurrentValueMetadata);
    }
}
