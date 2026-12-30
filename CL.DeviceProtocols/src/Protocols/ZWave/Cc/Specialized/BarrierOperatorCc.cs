using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/BarrierOperatorCC.ts (implemented version 1).

/// <summary>State of a barrier.</summary>
public enum BarrierState : byte
{
    /// <summary>Closed.</summary>
    Closed = 0x00,
    /// <summary>Closing.</summary>
    Closing = 0xFC,
    /// <summary>Stopped (somewhere between closed and open).</summary>
    Stopped = 0xFD,
    /// <summary>Opening.</summary>
    Opening = 0xFE,
    /// <summary>Open.</summary>
    Open = 0xFF,
}

/// <summary>A signaling subsystem of a barrier.</summary>
public enum SubsystemType : byte
{
    /// <summary>Audible notification.</summary>
    Audible = 0x01,
    /// <summary>Visual notification.</summary>
    Visual = 0x02,
}

/// <summary>State of a signaling subsystem.</summary>
public enum SubsystemState : byte
{
    /// <summary>Off.</summary>
    Off = 0x00,
    /// <summary>On.</summary>
    On = 0xFF,
}

/// <summary>Barrier Operator CC (0x66): garage doors and gates.</summary>
public static class BarrierOperatorCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Signaling Capabilities Get.</summary>
    public const byte SignalingCapabilitiesGet = 0x04;
    /// <summary>Signaling Capabilities Report.</summary>
    public const byte SignalingCapabilitiesReport = 0x05;
    /// <summary>Event Signaling Set.</summary>
    public const byte EventSignalingSet = 0x06;
    /// <summary>Event Signaling Get.</summary>
    public const byte EventSignalingGet = 0x07;
    /// <summary>Event Signaling Report.</summary>
    public const byte EventSignalingReport = 0x08;

    /// <summary>"supportedSubsystemTypes" (internal, int[] of <see cref="SubsystemType"/>).</summary>
    public static ValueId SupportedSubsystemTypes(byte endpoint = 0) => new(CommandClasses.BarrierOperator, endpoint, "supportedSubsystemTypes");
    /// <summary>"position" (0–100 %).</summary>
    public static ValueId Position(byte endpoint = 0) => new(CommandClasses.BarrierOperator, endpoint, "position");
    /// <summary>"targetState".</summary>
    public static ValueId TargetState(byte endpoint = 0) => new(CommandClasses.BarrierOperator, endpoint, "targetState");
    /// <summary>"currentState".</summary>
    public static ValueId CurrentState(byte endpoint = 0) => new(CommandClasses.BarrierOperator, endpoint, "currentState");
    /// <summary>"signalingState" of a subsystem.</summary>
    public static ValueId SignalingState(SubsystemType subsystem, byte endpoint = 0) =>
        new(CommandClasses.BarrierOperator, endpoint, "signalingState", Cch.Key((int)subsystem));

    private static readonly IReadOnlyDictionary<long, string> AllStates = new Dictionary<long, string>
    {
        [(long)BarrierState.Closed] = "Closed",
        [(long)BarrierState.Closing] = "Closing",
        [(long)BarrierState.Stopped] = "Stopped",
        [(long)BarrierState.Opening] = "Opening",
        [(long)BarrierState.Open] = "Open",
    };

    /// <summary>Metadata of "position".</summary>
    public static ValueMetadata PositionMetadata { get; } = ValueMetadata.ReadOnlyNumber("Barrier Position", 0, 100, "%");
    /// <summary>Metadata of "targetState".</summary>
    public static ValueMetadata TargetStateMetadata { get; } = ValueMetadata.Number("Target Barrier State", 0, 255) with
    {
        States = new Dictionary<long, string> { [(long)BarrierState.Open] = "Open", [(long)BarrierState.Closed] = "Closed" },
    };
    /// <summary>Metadata of "currentState".</summary>
    public static ValueMetadata CurrentStateMetadata { get; } = ValueMetadata.ReadOnlyNumber("Current Barrier State", 0, 255) with { States = AllStates };

    /// <summary>Metadata of "signalingState" for a subsystem.</summary>
    public static ValueMetadata SignalingStateMetadata(SubsystemType subsystem) =>
        ValueMetadata.Number($"Signaling State ({SubsystemName(subsystem)})", 0, 255) with
        {
            States = new Dictionary<long, string> { [(long)SubsystemState.Off] = "Off", [(long)SubsystemState.On] = "On" },
        };

    private static string SubsystemName(SubsystemType t) => Enum.IsDefined(t) ? t.ToString() : $"unknown ({(byte)t})";

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.BarrierOperator, 1, new Dictionary<byte, CcParser>
    {
        [Set] = BarrierOperatorSet.Parse,
        [Get] = (_, _) => new BarrierOperatorGet(),
        [Report] = BarrierOperatorReport.Parse,
        [SignalingCapabilitiesGet] = (_, _) => new BarrierOperatorSignalingCapabilitiesGet(),
        [SignalingCapabilitiesReport] = BarrierOperatorSignalingCapabilitiesReport.Parse,
        [EventSignalingSet] = BarrierOperatorEventSignalingSet.Parse,
        [EventSignalingGet] = BarrierOperatorEventSignalingGet.Parse,
        [EventSignalingReport] = BarrierOperatorEventSignalingReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) =>
        {
            switch (id.Property)
            {
                case "targetState":
                    return new BarrierOperatorSet(Cch.ToInt(value) == (int)BarrierState.Closed ? BarrierState.Closed : BarrierState.Open);
                case "signalingState":
                    return new BarrierOperatorEventSignalingSet(Subsystem(id), Sg1.ToEnum<SubsystemState>(value, "signaling state"));
                default:
                    return null;
            }
        },
        PollValue = id => id.Property switch
        {
            "currentState" or "position" => new BarrierOperatorGet(),
            "signalingState" => new BarrierOperatorEventSignalingGet(Subsystem(id)),
            _ => null,
        },
        CurrentValueFor = id => id.Property == "targetState" ? CurrentState(id.Endpoint) : null,
    };

    private static SubsystemType Subsystem(ValueId id) => id.KeyAsInt() is { } type
        ? Sg1.ToEnum<SubsystemType>(type, "subsystem type")
        : throw new ArgumentException("Barrier Operator signalingState needs a subsystem type as property key.");

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.SetMetadata(TargetState(ctx.EndpointIndex), TargetStateMetadata);

            ctx.Log("Querying signaling capabilities...");
            var caps = await ctx.GetAsync(new BarrierOperatorSignalingCapabilitiesGet(), ct).ConfigureAwait(false);
            if (caps.IsSuccess)
            {
                var types = caps.Value!.SupportedSubsystemTypes;
                ctx.Log($"Received supported subsystem types: {string.Join(", ", types.Select(SubsystemName))}");
                // Some devices start with the subsystems off: enable all of them.
                foreach (var type in types)
                {
                    if (!Enum.IsDefined(type)) continue;
                    ctx.Log($"Enabling subsystem {type}...");
                    await ctx.SendAsync(new BarrierOperatorEventSignalingSet(type, SubsystemState.On), ct).ConfigureAwait(false);
                }
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var types = Sg1.Enums<SubsystemType>(ctx.GetValue(SupportedSubsystemTypes(ctx.EndpointIndex))) ?? [];
            foreach (var type in types)
            {
                if (!Enum.IsDefined(type)) continue;
                ctx.Log($"Querying event signaling state for subsystem {type}...");
                var state = await ctx.GetAsync(new BarrierOperatorEventSignalingGet(type), ct).ConfigureAwait(false);
                if (state.IsSuccess) ctx.Log($"Subsystem {type} has state {state.Value!.SubsystemState}");
            }
            ctx.Log("querying current barrier state...");
            await ctx.GetAsync(new BarrierOperatorGet(), ct).ConfigureAwait(false);
            return Result.Success();
        }
    }
}

/// <summary>Opens or closes the barrier.</summary>
/// <param name="targetState">Open or closed.</param>
public sealed class BarrierOperatorSet(BarrierState targetState) : CommandClass
{
    /// <summary>The target state (open or closed).</summary>
    public BarrierState TargetState { get; } = targetState is BarrierState.Open or BarrierState.Closed
        ? targetState
        : throw new ArgumentException("The target state must be Open or Closed.", nameof(targetState));

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)TargetState);

    internal static BarrierOperatorSet Parse(CcFrame frame, CcContext context) => new((BarrierState)frame.Reader().ReadByte());
}

/// <summary>Asks for the barrier state.</summary>
public sealed class BarrierOperatorGet : CcGet<BarrierOperatorReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.Get;
}

/// <summary>The barrier state.</summary>
/// <param name="position">Position in percent (null: unknown).</param>
/// <param name="currentState">State (null: unknown).</param>
public sealed class BarrierOperatorReport(int? position, BarrierState? currentState) : CommandClass
{
    /// <summary>Position 0–100 % (null: unknown).</summary>
    public int? Position => position;

    /// <summary>State (null: unknown).</summary>
    public BarrierState? CurrentState => currentState;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (currentState == BarrierState.Stopped && position is { } p) writer.Byte(p == 100 ? (byte)0xFF : (byte)p);
        else if (currentState is { } s) writer.Byte((byte)s);
        else throw new InvalidOperationException("Cannot serialize a Barrier Operator Report without a known state.");
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("currentState"), currentState is { } s ? (int)s : null, BarrierOperatorCc.CurrentStateMetadata);
        yield return new ValueUpdate(Value("position"), position, BarrierOperatorCc.PositionMetadata);
    }

    internal static BarrierOperatorReport Parse(CcFrame frame, CcContext context)
    {
        var b = frame.Reader().ReadByte();
        int? position = b <= 99 ? b : b == 0xFF ? 100 : null;
        BarrierState? state = b == (byte)BarrierState.Closed || b >= (byte)BarrierState.Closing ? (BarrierState)b
            : b is > 0 and <= 99 ? BarrierState.Stopped
            : null;
        return new BarrierOperatorReport(position, state);
    }
}

/// <summary>Asks for the supported signaling subsystems.</summary>
public sealed class BarrierOperatorSignalingCapabilitiesGet : CcGet<BarrierOperatorSignalingCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.SignalingCapabilitiesGet;
}

/// <summary>The supported signaling subsystems.</summary>
/// <param name="supportedSubsystemTypes">The subsystems.</param>
public sealed class BarrierOperatorSignalingCapabilitiesReport(IReadOnlyList<SubsystemType> supportedSubsystemTypes) : CommandClass
{
    /// <summary>The subsystems.</summary>
    public IReadOnlyList<SubsystemType> SupportedSubsystemTypes => supportedSubsystemTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.SignalingCapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var values = supportedSubsystemTypes.Select(t => (int)t).ToList();
        writer.Bytes(BitMask.Encode(values, values.Count == 0 ? 1 : values.Max(), 1));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedSubsystemTypes"), Sg1.Ints(supportedSubsystemTypes));
    }

    internal static BarrierOperatorSignalingCapabilitiesReport Parse(CcFrame frame, CcContext context) =>
        new([.. BitMask.Parse(frame.Payload.Span, 1).Select(v => (SubsystemType)v)]);
}

/// <summary>Turns a signaling subsystem on or off.</summary>
/// <param name="subsystemType">The subsystem.</param>
/// <param name="subsystemState">On or off.</param>
public sealed class BarrierOperatorEventSignalingSet(SubsystemType subsystemType, SubsystemState subsystemState) : CommandClass
{
    /// <summary>The subsystem.</summary>
    public SubsystemType SubsystemType => subsystemType;

    /// <summary>On or off.</summary>
    public SubsystemState SubsystemState => subsystemState;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.EventSignalingSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)subsystemType).Byte((byte)subsystemState);

    internal static BarrierOperatorEventSignalingSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new BarrierOperatorEventSignalingSet(BarrierOperatorParsing.Type(r.ReadByte()), BarrierOperatorParsing.State(r.ReadByte()));
    }
}

/// <summary>Asks for the state of a signaling subsystem.</summary>
/// <param name="subsystemType">The subsystem.</param>
public sealed class BarrierOperatorEventSignalingGet(SubsystemType subsystemType) : CcGet<BarrierOperatorEventSignalingReport>
{
    /// <summary>The subsystem.</summary>
    public SubsystemType SubsystemType => subsystemType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.EventSignalingGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)subsystemType);

    internal static BarrierOperatorEventSignalingGet Parse(CcFrame frame, CcContext context) =>
        new(BarrierOperatorParsing.Type(frame.Reader().ReadByte()));
}

/// <summary>The state of a signaling subsystem.</summary>
/// <param name="subsystemType">The subsystem.</param>
/// <param name="subsystemState">On or off.</param>
public sealed class BarrierOperatorEventSignalingReport(SubsystemType subsystemType, SubsystemState subsystemState) : CommandClass
{
    /// <summary>The subsystem.</summary>
    public SubsystemType SubsystemType => subsystemType;

    /// <summary>On or off.</summary>
    public SubsystemState SubsystemState => subsystemState;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BarrierOperator;

    /// <inheritdoc/>
    public override byte Command => BarrierOperatorCc.EventSignalingReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)subsystemType).Byte((byte)subsystemState);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("signalingState", Cch.Key((int)subsystemType)), (int)subsystemState,
            BarrierOperatorCc.SignalingStateMetadata(subsystemType));
    }

    internal static BarrierOperatorEventSignalingReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new BarrierOperatorEventSignalingReport(BarrierOperatorParsing.Type(r.ReadByte()), BarrierOperatorParsing.State(r.ReadByte()));
    }
}

internal static class BarrierOperatorParsing
{
    // zwave-js parseEnumValue: unknown members are invalid payloads.
    public static SubsystemType Type(byte b) =>
        Enum.IsDefined((SubsystemType)b) ? (SubsystemType)b : throw new ArgumentException($"Unknown subsystem type {b}.");

    public static SubsystemState State(byte b) =>
        Enum.IsDefined((SubsystemState)b) ? (SubsystemState)b : throw new ArgumentException($"Unknown subsystem state {b}.");
}
