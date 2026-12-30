using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/ProtectionCC.ts (implemented version 2).

/// <summary>Local protection states.</summary>
public enum LocalProtectionState : byte
{
    /// <summary>Not protected.</summary>
    Unprotected = 0,
    /// <summary>Operable only with a special sequence.</summary>
    ProtectedBySequence = 1,
    /// <summary>No local operation possible.</summary>
    NoOperationPossible = 2,
}

/// <summary>RF protection states.</summary>
public enum RfProtectionState : byte
{
    /// <summary>Not protected.</summary>
    Unprotected = 0,
    /// <summary>The node does not react to RF control, but answers.</summary>
    NoControl = 1,
    /// <summary>The node does not react to RF control and does not answer.</summary>
    NoResponse = 2,
}

/// <summary>Units of a <see cref="ProtectionTimeout"/>.</summary>
public enum ProtectionTimeoutUnit : byte
{
    /// <summary>No timeout (0).</summary>
    None,
    /// <summary>Seconds.</summary>
    Seconds,
    /// <summary>Minutes.</summary>
    Minutes,
    /// <summary>No timeout: the protection stays until changed.</summary>
    Infinite,
}

/// <summary>An RF protection timeout.</summary>
/// <remarks>Ported from zwave-js <c>Timeout</c> (core/src/values/Timeout.ts), including its encoding.</remarks>
public readonly record struct ProtectionTimeout
{
    /// <summary>Creates a timeout; a value of 0 means <see cref="ProtectionTimeoutUnit.None"/>.</summary>
    /// <param name="value">The amount (clamped to 0–60 for seconds and 0–191 for minutes).</param>
    /// <param name="unit">The unit.</param>
    public ProtectionTimeout(int value, ProtectionTimeoutUnit unit)
    {
        if (value == 0 && unit != ProtectionTimeoutUnit.Infinite) unit = ProtectionTimeoutUnit.None;
        if (unit is ProtectionTimeoutUnit.None or ProtectionTimeoutUnit.Infinite) value = 0;
        Unit = unit;
        Value = Math.Clamp(value, 0, unit == ProtectionTimeoutUnit.Seconds ? 60 : 191);
    }

    /// <summary>The amount.</summary>
    public int Value { get; }

    /// <summary>The unit.</summary>
    public ProtectionTimeoutUnit Unit { get; }

    /// <summary>No timeout.</summary>
    public static ProtectionTimeout None => new(0, ProtectionTimeoutUnit.None);

    /// <summary>Infinite timeout.</summary>
    public static ProtectionTimeout Infinite => new(0, ProtectionTimeoutUnit.Infinite);

    /// <summary>
    /// Decodes a timeout byte: 0x00 none, 0x01–0x3C seconds (1–60), 0x41–0xFE minutes (2–191), 0xFF infinite.
    /// </summary>
    /// <exception cref="ArgumentException">A reserved value (0x3D–0x40).</exception>
    public static ProtectionTimeout Parse(byte b) => b switch
    {
        0x00 => None,
        <= 0x3C => new ProtectionTimeout(b, ProtectionTimeoutUnit.Seconds),
        <= 0x40 => throw new ArgumentException($"Reserved Protection timeout value {Group1Helpers.Hex(b)}"),
        0xFF => Infinite,
        _ => new ProtectionTimeout(b - 0x3F, ProtectionTimeoutUnit.Minutes),
    };

    /// <summary>Encodes for a Set command. Minutes start at 2, so 1 minute is sent as 60 seconds.</summary>
    public byte Encode() => Unit switch
    {
        ProtectionTimeoutUnit.Infinite => 0xFF,
        ProtectionTimeoutUnit.None => 0x00,
        ProtectionTimeoutUnit.Minutes => Value < 2 ? (byte)0x3C : (byte)(0x3F + Value),
        _ => (byte)Value,
    };

    /// <inheritdoc/>
    public override string ToString() => Unit switch
    {
        ProtectionTimeoutUnit.Seconds => $"{Value}s",
        ProtectionTimeoutUnit.Minutes => $"{Value}min",
        _ => Unit.ToString().ToLowerInvariant(),
    };
}

/// <summary>Protection CC (0x75): local and RF protection of a device.</summary>
public static class ProtectionCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x04;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x05;
    /// <summary>Exclusive Control Set.</summary>
    public const byte ExclusiveControlSet = 0x06;
    /// <summary>Exclusive Control Get.</summary>
    public const byte ExclusiveControlGet = 0x07;
    /// <summary>Exclusive Control Report.</summary>
    public const byte ExclusiveControlReport = 0x08;
    /// <summary>Timeout Set.</summary>
    public const byte TimeoutSet = 0x09;
    /// <summary>Timeout Get.</summary>
    public const byte TimeoutGet = 0x0A;
    /// <summary>Timeout Report.</summary>
    public const byte TimeoutReport = 0x0B;

    /// <summary>The highest node ID with exclusive control (zwave-js <c>MAX_NODES</c>).</summary>
    public const int MaxNodes = 232;

    /// <summary>"local".</summary>
    public static ValueId LocalProtectionStateValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "local");
    /// <summary>"rf".</summary>
    public static ValueId RfProtectionStateValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "rf");
    /// <summary>"exclusiveControlNodeId".</summary>
    public static ValueId ExclusiveControlNodeIdValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "exclusiveControlNodeId");
    /// <summary>"timeout".</summary>
    public static ValueId TimeoutValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "timeout");
    /// <summary>"supportsExclusiveControl" (internal).</summary>
    public static ValueId SupportsExclusiveControlValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "supportsExclusiveControl");
    /// <summary>"supportsTimeout" (internal).</summary>
    public static ValueId SupportsTimeoutValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "supportsTimeout");
    /// <summary>"supportedLocalStates" (internal).</summary>
    public static ValueId SupportedLocalStatesValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "supportedLocalStates");
    /// <summary>"supportedRFStates" (internal).</summary>
    public static ValueId SupportedRfStatesValue(byte endpoint = 0) => new(CommandClasses.Protection, endpoint, "supportedRFStates");

    private static readonly Dictionary<long, string> AllLocalStates = new()
    {
        [0] = nameof(LocalProtectionState.Unprotected),
        [1] = nameof(LocalProtectionState.ProtectedBySequence),
        [2] = nameof(LocalProtectionState.NoOperationPossible),
    };

    private static readonly Dictionary<long, string> AllRfStates = new()
    {
        [0] = nameof(RfProtectionState.Unprotected),
        [1] = nameof(RfProtectionState.NoControl),
        [2] = nameof(RfProtectionState.NoResponse),
    };

    /// <summary>Metadata of "local", optionally limited to the supported states.</summary>
    public static ValueMetadata LocalStateMetadata(IEnumerable<int>? supported = null) =>
        ValueMetadata.Number("Local protection state") with { States = FilterStates(AllLocalStates, supported) };

    /// <summary>Metadata of "rf", optionally limited to the supported states.</summary>
    public static ValueMetadata RfStateMetadata(IEnumerable<int>? supported = null) =>
        ValueMetadata.Number("RF protection state") with { States = FilterStates(AllRfStates, supported) };

    private static Dictionary<long, string> FilterStates(Dictionary<long, string> all, IEnumerable<int>? supported)
    {
        if (supported is null) return all;
        var ret = new Dictionary<long, string>();
        foreach (var s in supported)
            if (all.TryGetValue(s, out var label)) ret[s] = label;
        return ret;
    }

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Protection, 2, new Dictionary<byte, CcParser>
    {
        [Set] = ProtectionSet.Parse,
        [Get] = (_, _) => new ProtectionGet(),
        [Report] = ProtectionReport.Parse,
        [SupportedGet] = (_, _) => new ProtectionSupportedGet(),
        [SupportedReport] = ProtectionSupportedReport.Parse,
        [ExclusiveControlSet] = ProtectionExclusiveControlSet.Parse,
        [ExclusiveControlGet] = (_, _) => new ProtectionExclusiveControlGet(),
        [ExclusiveControlReport] = ProtectionExclusiveControlReport.Parse,
        [TimeoutSet] = ProtectionTimeoutSet.Parse,
        [TimeoutGet] = (_, _) => new ProtectionTimeoutGet(),
        [TimeoutReport] = ProtectionTimeoutReport.Parse,
    })
    {
        Interviewer = new Interview(),
        // Both halves are set together: the other one keeps its stored state (Unprotected when it is not known).
        SetValue = (id, value, options) => id.Property switch
        {
            "local" => new ProtectionSet((LocalProtectionState)Group1Helpers.ToByte(value),
                options.Stored(RfProtectionStateValue(id.Endpoint)) is { } rf ? (RfProtectionState)Group1Helpers.ToByte(rf) : null),
            "rf" => new ProtectionSet(
                options.Stored(LocalProtectionStateValue(id.Endpoint)) is { } local ? (LocalProtectionState)Group1Helpers.ToByte(local) : LocalProtectionState.Unprotected,
                (RfProtectionState)Group1Helpers.ToByte(value)),
            "exclusiveControlNodeId" => new ProtectionExclusiveControlSet(Group1Helpers.ToByte(value)),
            _ => null,
        },
        PollValue = id => id.Property switch
        {
            "local" or "rf" => new ProtectionGet(),
            "exclusiveControlNodeId" => new ProtectionExclusiveControlGet(),
            _ => null,
        },
    };

    private sealed class Interview : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.Version >= 2)
            {
                ctx.Log("querying protection capabilities...");
                var resp = await ctx.GetAsync(new ProtectionSupportedGet(), ct).ConfigureAwait(false);
                if (resp.IsSuccess)
                {
                    var r = resp.Value!;
                    ctx.Log($"received protection capabilities: exclusive control: {r.SupportsExclusiveControl}, timeout: {r.SupportsTimeout}, " +
                        $"local states: {string.Join(", ", r.SupportedLocalStates)}, RF states: {string.Join(", ", r.SupportedRfStates)}");
                    // zwave-js ProtectionCCSupportedReport.persistValues: limit the state metadata to the supported states.
                    ctx.SetMetadata(LocalProtectionStateValue(ctx.EndpointIndex), LocalStateMetadata(r.SupportedLocalStates.Select(s => (int)s)));
                    ctx.SetMetadata(RfProtectionStateValue(ctx.EndpointIndex), RfStateMetadata(r.SupportedRfStates.Select(s => (int)s)));
                }
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var supportsExclusiveControl = ctx.GetValue(SupportsExclusiveControlValue(ctx.EndpointIndex)) is true;
            var supportsTimeout = ctx.GetValue(SupportsTimeoutValue(ctx.EndpointIndex)) is true;

            ctx.Log("querying protection status...");
            var status = await ctx.GetAsync(new ProtectionGet(), ct).ConfigureAwait(false);
            if (status.IsSuccess)
                ctx.Log($"received protection status: local: {status.Value!.Local}{(status.Value.Rf is { } rf ? $", rf: {rf}" : "")}");

            if (supportsTimeout)
            {
                ctx.Log("querying protection timeout...");
                var timeout = await ctx.GetAsync(new ProtectionTimeoutGet(), ct).ConfigureAwait(false);
                if (timeout.IsSuccess) ctx.Log($"received timeout: {timeout.Value!.Timeout}");
            }

            if (supportsExclusiveControl)
            {
                ctx.Log("querying exclusive control node...");
                var node = await ctx.GetAsync(new ProtectionExclusiveControlGet(), ct).ConfigureAwait(false);
                if (node.IsSuccess)
                {
                    var id = node.Value!.ExclusiveControlNodeId;
                    ctx.Log($"{(id != 0 ? $"node {id}" : "no node")} has exclusive control");
                }
            }
            return Result.Success();
        }
    }
}

/// <summary>Sets the protection states.</summary>
/// <param name="local">Local protection.</param>
/// <param name="rf">RF protection (version 2; Unprotected when not given).</param>
public sealed class ProtectionSet(LocalProtectionState local, RfProtectionState? rf = null) : CommandClass
{
    /// <summary>Local protection.</summary>
    public LocalProtectionState Local => local;

    /// <summary>RF protection.</summary>
    public RfProtectionState? Rf => rf;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)((byte)local & 0x0F));
        if (!context.LeavesOut(this, 2)) writer.Byte((byte)((byte)(rf ?? RfProtectionState.Unprotected) & 0x0F));
    }

    internal static ProtectionSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var local = (LocalProtectionState)(r.ReadByte() & 0x0F);
        return new ProtectionSet(local, r.TryReadByte() is { } rf ? (RfProtectionState)(rf & 0x0F) : null);
    }
}

/// <summary>Asks for the protection states.</summary>
public sealed class ProtectionGet : CcGet<ProtectionReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.Get;
}

/// <summary>The protection states.</summary>
/// <param name="local">Local protection.</param>
/// <param name="rf">RF protection (version 2).</param>
public sealed class ProtectionReport(LocalProtectionState local, RfProtectionState? rf = null) : CommandClass
{
    /// <summary>Local protection.</summary>
    public LocalProtectionState Local => local;

    /// <summary>RF protection.</summary>
    public RfProtectionState? Rf => rf;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)((byte)local & 0x0F));
        if (rf is { } r) writer.Byte((byte)((byte)r & 0x0F));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <summary>The values; their metadata names only the states the node is known to support.</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        return Values();

        IEnumerable<ValueUpdate> Values()
        {
            yield return new ValueUpdate(Value("local"), (int)local,
                ProtectionCc.LocalStateMetadata(Group1Helpers.IntList(storedValue(ProtectionCc.SupportedLocalStatesValue(EndpointIndex)))));
            if (rf is { } r)
                yield return new ValueUpdate(Value("rf"), (int)r,
                    ProtectionCc.RfStateMetadata(Group1Helpers.IntList(storedValue(ProtectionCc.SupportedRfStatesValue(EndpointIndex)))));
        }
    }

    internal static ProtectionReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var local = (LocalProtectionState)(r.ReadByte() & 0x0F);
        return new ProtectionReport(local, r.TryReadByte() is { } rf ? (RfProtectionState)(rf & 0x0F) : null);
    }
}

/// <summary>Asks for the supported protection features (version 2).</summary>
public sealed class ProtectionSupportedGet : CcGet<ProtectionSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.SupportedGet;
}

/// <summary>The supported protection features.</summary>
/// <param name="supportsTimeout">Whether RF protection timeouts are supported.</param>
/// <param name="supportsExclusiveControl">Whether exclusive control is supported.</param>
/// <param name="supportedLocalStates">Supported local states.</param>
/// <param name="supportedRfStates">Supported RF states.</param>
public sealed class ProtectionSupportedReport(bool supportsTimeout, bool supportsExclusiveControl,
    IReadOnlyList<LocalProtectionState> supportedLocalStates, IReadOnlyList<RfProtectionState> supportedRfStates) : CommandClass
{
    /// <summary>Whether RF protection timeouts are supported.</summary>
    public bool SupportsTimeout => supportsTimeout;

    /// <summary>Whether exclusive control is supported.</summary>
    public bool SupportsExclusiveControl => supportsExclusiveControl;

    /// <summary>Supported local states.</summary>
    public IReadOnlyList<LocalProtectionState> SupportedLocalStates => supportedLocalStates;

    /// <summary>Supported RF states.</summary>
    public IReadOnlyList<RfProtectionState> SupportedRfStates => supportedRfStates;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer
        .Byte((byte)((supportsTimeout ? 0b01 : 0) | (supportsExclusiveControl ? 0b10 : 0)))
        .Bytes(BitMask.Encode(supportedLocalStates.Select(s => (int)s), 15, 0))
        .Bytes(BitMask.Encode(supportedRfStates.Select(s => (int)s), 15, 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportsExclusiveControl"), supportsExclusiveControl);
        yield return new ValueUpdate(Value("supportsTimeout"), supportsTimeout);
        yield return new ValueUpdate(Value("supportedLocalStates"), supportedLocalStates.Select(s => (int)s).ToArray());
        yield return new ValueUpdate(Value("supportedRFStates"), supportedRfStates.Select(s => (int)s).ToArray());
    }

    internal static ProtectionSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var flags = r.ReadByte();
        var local = BitMask.Parse(r.ReadBytes(2), 0).Select(s => (LocalProtectionState)s).ToArray();
        var rf = BitMask.Parse(r.ReadBytes(2), 0).Select(s => (RfProtectionState)s).ToArray();
        return new ProtectionSupportedReport((flags & 0b01) != 0, (flags & 0b10) != 0, local, rf);
    }
}

/// <summary>Gives a node exclusive control (version 2; 0 clears it).</summary>
/// <remarks>zwave-js also declares a Protection Report as expected response; it is sent like a Set here.</remarks>
/// <param name="exclusiveControlNodeId">The node, or 0.</param>
public sealed class ProtectionExclusiveControlSet(byte exclusiveControlNodeId) : CommandClass
{
    /// <summary>The node, or 0.</summary>
    public byte ExclusiveControlNodeId => exclusiveControlNodeId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.ExclusiveControlSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(exclusiveControlNodeId);

    internal static ProtectionExclusiveControlSet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Asks which node has exclusive control.</summary>
public sealed class ProtectionExclusiveControlGet : CcGet<ProtectionExclusiveControlReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.ExclusiveControlGet;
}

/// <summary>The node with exclusive control.</summary>
/// <param name="exclusiveControlNodeId">The node, or 0.</param>
public sealed class ProtectionExclusiveControlReport(byte exclusiveControlNodeId) : CommandClass
{
    /// <summary>The node, or 0.</summary>
    public byte ExclusiveControlNodeId => exclusiveControlNodeId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.ExclusiveControlReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(exclusiveControlNodeId);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("exclusiveControlNodeId"), (int)exclusiveControlNodeId,
            ValueMetadata.Number("Node ID with exclusive control", 1, ProtectionCc.MaxNodes));
    }

    internal static ProtectionExclusiveControlReport Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Sets the RF protection timeout (version 2).</summary>
/// <remarks>zwave-js also declares a Protection Report as expected response; it is sent like a Set here.</remarks>
/// <param name="timeout">The timeout.</param>
public sealed class ProtectionTimeoutSet(ProtectionTimeout timeout) : CommandClass
{
    /// <summary>The timeout.</summary>
    public ProtectionTimeout Timeout => timeout;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.TimeoutSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(timeout.Encode());

    internal static ProtectionTimeoutSet Parse(CcFrame frame, CcContext context) => new(ProtectionTimeout.Parse(frame.Reader().ReadByte()));
}

/// <summary>Asks for the RF protection timeout.</summary>
public sealed class ProtectionTimeoutGet : CcGet<ProtectionTimeoutReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.TimeoutGet;
}

/// <summary>The RF protection timeout.</summary>
/// <param name="timeout">The timeout.</param>
public sealed class ProtectionTimeoutReport(ProtectionTimeout timeout) : CommandClass
{
    /// <summary>The timeout.</summary>
    public ProtectionTimeout Timeout => timeout;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Protection;

    /// <inheritdoc/>
    public override byte Command => ProtectionCc.TimeoutReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(timeout.Encode());

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("timeout"), timeout,
            new ValueMetadata { Kind = ValueKind.Any, Label = "RF protection timeout", Writeable = true });
    }

    internal static ProtectionTimeoutReport Parse(CcFrame frame, CcContext context) => new(ProtectionTimeout.Parse(frame.Reader().ReadByte()));
}
