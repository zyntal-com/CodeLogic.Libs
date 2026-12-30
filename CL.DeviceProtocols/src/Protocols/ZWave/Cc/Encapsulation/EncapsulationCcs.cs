using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;

// Ported from zwave-js cc/src/cc/SupervisionCC.ts (v2), MultiChannelCC.ts (v4), CRC16CC.ts (v1), MultiCommandCC.ts (v1),
// TransportServiceCC.ts (v2).

/// <summary>Report matching through encapsulation layers.</summary>
public static class Encapsulations
{
    /// <summary>
    /// Whether <paramref name="received"/> answers <paramref name="inner"/>, sent inside <paramref name="outer"/>. The answer
    /// may come wrapped the same way (zwave-js "checkEncapsulated") or already unwrapped by the driver.
    /// </summary>
    public static bool IsExpectedReport(CommandClass outer, CommandClass inner, CommandClass received)
    {
        if (received.GetType() == outer.GetType() && received is IEncapsulatingCc { Encapsulated: { } receivedInner })
            return inner.IsExpectedReport(receivedInner);
        return inner.IsExpectedReport(received);
    }

    /// <summary>The innermost command (Multi Command is not unwrapped).</summary>
    public static CommandClass Innermost(CommandClass cc)
    {
        while (cc is IEncapsulatingCc { Encapsulated: { } inner }) cc = inner;
        return cc;
    }
}

// ── Supervision (0x6C) ───────────────────────────────────────────────────────

/// <summary>Supervision status.</summary>
public enum SupervisionStatus : byte
{
    /// <summary>The command is not supported.</summary>
    NoSupport = 0x00,
    /// <summary>Still working; more reports follow.</summary>
    Working = 0x01,
    /// <summary>Failed.</summary>
    Fail = 0x02,
    /// <summary>Done.</summary>
    Success = 0xFF,
}

/// <summary>Supervision CC (0x6C).</summary>
public static class SupervisionCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x01;
    /// <summary>Report.</summary>
    public const byte Report = 0x02;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Supervision, 2, new Dictionary<byte, CcParser>
    {
        [Get] = SupervisionGet.Parse,
        [Report] = SupervisionReport.Parse,
    }) { NeverSecure = false };
}

/// <summary>Carries a command and asks for a report of its outcome.</summary>
/// <param name="sessionId">Session ID (0–63).</param>
/// <param name="encapsulated">The command.</param>
/// <param name="requestStatusUpdates">Ask for Working updates.</param>
public sealed class SupervisionGet(byte sessionId, CommandClass encapsulated, bool requestStatusUpdates = true) : CcGet<SupervisionReport>, IEncapsulatingCc
{
    /// <summary>Session ID.</summary>
    public byte SessionId => sessionId;

    /// <summary>Ask for Working updates.</summary>
    public bool RequestStatusUpdates => requestStatusUpdates;

    /// <inheritdoc/>
    public CommandClass? Encapsulated => encapsulated;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Supervision;

    /// <inheritdoc/>
    public override byte Command => SupervisionCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        encapsulated.NodeId = NodeId;
        var inner = encapsulated.Serialize(context);
        writer.Byte((byte)((requestStatusUpdates ? 0x80 : 0) | (sessionId & 0x3F))).Byte((byte)inner.Length).Bytes(inner);
    }

    /// <inheritdoc/>
    protected override bool Matches(SupervisionReport report) => report.SessionId == sessionId;

    internal static SupervisionGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var b = r.ReadByte();
        r.ReadByte();
        // Like zwave-js: the command is the rest of the frame; a wrong length byte does not matter.
        if (!r.HasMore) throw new PayloadTooShortException(3, 2);
        var inner = CcRegistry.Parse(frame.Payload[2..], frame.NodeId, context, frame.EndpointIndex, frame.FrameType);
        inner.Encapsulation |= EncapsulationFlags.Supervision;
        return new SupervisionGet((byte)(b & 0x3F), inner, (b & 0x80) != 0);
    }
}

/// <summary>Outcome of a supervised command.</summary>
/// <param name="sessionId">Session ID.</param>
/// <param name="status">Status.</param>
/// <param name="duration">Remaining time while Working.</param>
/// <param name="moreUpdatesFollow">More reports follow.</param>
/// <param name="requestWakeUpOnDemand">The node wants to be kept awake (v2).</param>
public sealed class SupervisionReport(byte sessionId, SupervisionStatus status, Duration? duration = null, bool moreUpdatesFollow = false,
    bool requestWakeUpOnDemand = false) : CommandClass
{
    /// <summary>Session ID.</summary>
    public byte SessionId => sessionId;
    /// <summary>Status.</summary>
    public SupervisionStatus Status => status;
    /// <summary>Remaining time.</summary>
    public Duration? RemainingDuration => duration;
    /// <summary>More reports follow.</summary>
    public bool MoreUpdatesFollow => moreUpdatesFollow;
    /// <summary>The node asks to be kept awake.</summary>
    public bool RequestWakeUpOnDemand => requestWakeUpOnDemand;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Supervision;

    /// <inheritdoc/>
    public override byte Command => SupervisionCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((moreUpdatesFollow ? 0x80 : 0) | (requestWakeUpOnDemand ? 0x40 : 0) | (sessionId & 0x3F)))
            .Byte((byte)status).Byte((duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.FromTime(TimeSpan.Zero)).Encode());

    internal static SupervisionReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var b = r.ReadByte();
        var status = (SupervisionStatus)r.ReadByte();
        var d = r.ReadByte();
        return new SupervisionReport((byte)(b & 0x3F), status,
            status == SupervisionStatus.Working ? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(d) : null, (b & 0x80) != 0, (b & 0x40) != 0);
    }
}

// ── Multi Channel (0x60) ─────────────────────────────────────────────────────

/// <summary>Multi Channel CC (0x60): endpoints.</summary>
public static class MultiChannelCc
{
    /// <summary>GetV1 (Multi Instance).</summary>
    public const byte GetV1 = 0x04;
    /// <summary>ReportV1.</summary>
    public const byte ReportV1 = 0x05;
    /// <summary>CommandEncapsulationV1.</summary>
    public const byte CommandEncapsulationV1 = 0x06;
    /// <summary>EndPointGet.</summary>
    public const byte EndPointGet = 0x07;
    /// <summary>EndPointReport.</summary>
    public const byte EndPointReport = 0x08;
    /// <summary>CapabilityGet.</summary>
    public const byte CapabilityGet = 0x09;
    /// <summary>CapabilityReport.</summary>
    public const byte CapabilityReport = 0x0A;
    /// <summary>EndPointFind.</summary>
    public const byte EndPointFind = 0x0B;
    /// <summary>EndPointFindReport.</summary>
    public const byte EndPointFindReport = 0x0C;
    /// <summary>CommandEncapsulation.</summary>
    public const byte CommandEncapsulation = 0x0D;
    /// <summary>AggregatedMembersGet.</summary>
    public const byte AggregatedMembersGet = 0x0E;
    /// <summary>AggregatedMembersReport.</summary>
    public const byte AggregatedMembersReport = 0x0F;

    /// <summary>"endpointIndizes" (root): the endpoints that exist.</summary>
    public static ValueId EndpointIndizes { get; } = new(CommandClasses.MultiChannel, 0, "endpointIndizes");
    /// <summary>"endpointCCs" on an endpoint: its supported CCs.</summary>
    public static ValueId EndpointCcs(byte endpoint) => new(CommandClasses.MultiChannel, endpoint, "endpointCCs");
    /// <summary>"endpointDeviceClass" on an endpoint.</summary>
    public static ValueId EndpointDeviceClass(byte endpoint) => new(CommandClasses.MultiChannel, endpoint, "endpointDeviceClass");
    /// <summary>"aggregatedEndpointMembers" on an aggregated endpoint.</summary>
    public static ValueId AggregatedEndpointMembers(byte endpoint) => new(CommandClasses.MultiChannel, endpoint, "aggregatedEndpointMembers");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.MultiChannel, 4, new Dictionary<byte, CcParser>
    {
        // Version 1 will not be extended, so the lengths are exact.
        [GetV1] = (f, _) => f.Payload.Length == 1
            ? new MultiChannelGetV1((CommandClasses)f.Payload.Span[0])
            : throw new ArgumentException("Invalid length of a Multi Instance Get."),
        [ReportV1] = (f, _) => f.Payload.Length == 2
            ? new MultiChannelReportV1((CommandClasses)f.Payload.Span[0], f.Payload.Span[1])
            : throw new ArgumentException("Invalid length of a Multi Instance Report."),
        [CommandEncapsulationV1] = MultiChannelEncapsulationV1.Parse,
        [EndPointGet] = (_, _) => new MultiChannelEndPointGet(),
        [EndPointReport] = MultiChannelEndPointReport.Parse,
        [CapabilityGet] = (f, _) => new MultiChannelCapabilityGet((byte)(f.Reader().ReadByte() & 0x7F)),
        [CapabilityReport] = MultiChannelCapabilityReport.Parse,
        [EndPointFind] = (f, _) => { var r = f.Reader(); return new MultiChannelEndPointFind(r.ReadByte(), r.ReadByte()); },
        [EndPointFindReport] = MultiChannelEndPointFindReport.Parse,
        [CommandEncapsulation] = MultiChannelEncapsulation.Parse,
        [AggregatedMembersGet] = (f, _) => new MultiChannelAggregatedMembersGet((byte)(f.Reader().ReadByte() & 0x7F)),
        [AggregatedMembersReport] = MultiChannelAggregatedMembersReport.Parse,
    })
    {
        Interviewer = new MultiChannelInterviewer(),
    };

    /// <summary>
    /// Whether endpoints look unnecessary: all have different device classes and at most one is a switch
    /// (zwave-js <c>areEndpointsUnnecessary</c>).
    /// </summary>
    public static bool AreEndpointsUnnecessary(IReadOnlyList<byte> endpoints, Func<byte, (byte Generic, byte Specific)?> deviceClassOf)
    {
        var classes = endpoints.Select(deviceClassOf).Where(c => c is not null).Select(c => c!.Value).ToList();
        if (classes.Select(c => c.Generic * 256 + c.Specific).Distinct().Count() != endpoints.Count) return false;
        return classes.Count(c => c.Generic is 0x10 or 0x11 or 0x12 or 0x13) <= 1;
    }

    private sealed class MultiChannelInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.EndpointIndex != 0) return Result.Success();
            var quirks = ctx.CcContext.GetQuirks(ctx.NodeId);
            if (quirks.RemovedEndpoints?.IsAll == true)
            {
                ctx.Log("the endpoints of this device are not used");
                ctx.SetValue(EndpointIndizes, Array.Empty<byte>());
                return Result.Success();
            }
            if (ctx.Version == 1) return await InterviewV1Async(ctx, ct).ConfigureAwait(false);

            ctx.Log("querying device endpoint information...");
            var multi = await ctx.GetAsync(new MultiChannelEndPointGet(), ct).ConfigureAwait(false);
            if (multi.IsFailure)
            {
                ctx.Log("Querying device endpoint information timed out, aborting interview...");
                return multi.Error!;
            }
            var info = multi.Value!;
            List<byte> all = [];
            void AddSequential()
            {
                for (var i = 1; i <= info.IndividualCount + (info.AggregatedCount ?? 0); i++) all.Add((byte)i);
            }

            // End Point Find exists since version 3; before that the endpoints are sequential.
            if (ctx.Version >= 3)
            {
                var found = await ctx.GetAsync(new MultiChannelEndPointFind(0xFF, 0xFF), ct).ConfigureAwait(false);
                if (found.IsSuccess) all.AddRange(found.Value!.FoundEndpoints);
            }
            if (all.Count == 0) AddSequential();
            all.RemoveAll(ep => quirks.RemovedEndpoints?.Contains(ep) == true);

            var queried = false;
            foreach (var ep in all.ToList())
            {
                if (ep > info.IndividualCount && ctx.Version >= 4)
                    await ctx.GetAsync(new MultiChannelAggregatedMembersGet(ep), ct).ConfigureAwait(false);

                if (info.IdenticalCapabilities && queried)
                {
                    ctx.SetValue(EndpointDeviceClass(ep), ctx.GetValue(EndpointDeviceClass(all[0])));
                    ctx.SetValue(EndpointCcs(ep), ctx.GetValue(EndpointCcs(all[0])));
                    continue;
                }
                var caps = await ctx.GetAsync(new MultiChannelCapabilityGet(ep), ct).ConfigureAwait(false);
                if (caps.IsFailure)
                {
                    ctx.Log($"Querying endpoint #{ep} capabilities timed out, aborting interview...");
                    return caps.Error!;
                }
                queried = true;
            }

            if (!info.IdenticalCapabilities && AreEndpointsUnnecessary(all, ep => ctx.GetValue(EndpointDeviceClass(ep)) is DeviceClass dc ? (dc.Generic, dc.Specific) : null))
            {
                ctx.Log("Endpoints seem unnecessary b/c they have different device classes, ignoring all but those the device handler keeps...");
                all.RemoveAll(ep => quirks.KeptEndpoints?.Contains(ep) != true);
            }
            ctx.SetValue(EndpointIndizes, all.ToArray());
            return Result.Success();
        }

        private static async Task<Result> InterviewV1Async(ICcInterviewContext ctx, CancellationToken ct)
        {
            Dictionary<CommandClasses, byte> counts = [];
            foreach (var cc in ctx.SupportedCommandClasses)
            {
                // The CCs zwave-js never interviews on endpoints (skipEndpointInterview).
                if (cc is CommandClasses.MultiChannel or CommandClasses.CentralScene or CommandClasses.FirmwareUpdateMetaData
                    or CommandClasses.NodeNamingAndLocation) continue;
                var resp = await ctx.GetAsync(new MultiChannelGetV1(cc), ct).ConfigureAwait(false);
                if (resp.IsSuccess) counts[cc] = resp.Value!.EndpointCount;
            }
            var n = counts.Count == 0 ? 0 : counts.Values.Max();
            // Only individual endpoints, and as every CC was asked separately, they can all differ.
            foreach (var update in new MultiChannelEndPointReport(false, false, (byte)n, 0).GetValues())
            {
                if (update.Metadata is not null) ctx.SetMetadata(update.Id, update.Metadata);
                ctx.SetValue(update.Id, update.Value);
            }
            List<byte> all = [];
            for (var ep = 1; ep <= n; ep++)
            {
                if (ctx.CcContext.GetQuirks(ctx.NodeId).RemovedEndpoints?.Contains((byte)ep) == true) continue;
                ctx.SetValue(EndpointCcs((byte)ep), counts.Where(kv => kv.Value >= ep).Select(kv => kv.Key).ToArray());
                all.Add((byte)ep);
            }
            ctx.SetValue(EndpointIndizes, all.ToArray());
            return Result.Success();
        }
    }
}

/// <summary>Carries a command from/to an endpoint.</summary>
/// <param name="encapsulated">The command.</param>
/// <param name="destination">Destination endpoint (or the endpoint the command is for).</param>
/// <param name="destinationMask">Destination endpoints 1–7 as a bit mask (instead of <paramref name="destination"/>).</param>
public sealed class MultiChannelEncapsulation(CommandClass encapsulated, byte destination, IReadOnlyList<byte>? destinationMask = null)
    : CommandClass, IEncapsulatingCc
{
    /// <inheritdoc/>
    public CommandClass? Encapsulated => encapsulated;

    /// <summary>The endpoint it was sent from (incoming); our own commands come from the root device (0).</summary>
    public byte Source { get; init; }

    /// <summary>Destination endpoint.</summary>
    public byte Destination => destination;

    /// <summary>Destination endpoints as a mask, when used.</summary>
    public IReadOnlyList<byte>? DestinationMask => destinationMask;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.CommandEncapsulation;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        encapsulated.NodeId = NodeId;
        var dest = destinationMask is { Count: > 0 } m
            ? (byte)(BitMask.Encode(m.Select(e => (int)e), 7)[0] | 0x80)
            : (byte)(destination & 0x7F);
        // A device that mixes the two fields up answers from the endpoint that is given as ours.
        var source = destinationMask is null && context.GetQuirks(NodeId).SwapsEndpoints ? destination : Source;
        writer.Byte((byte)(source & 0x7F)).Byte(dest).Bytes(encapsulated.Serialize(context));
    }

    /// <summary>
    /// Whether the encapsulated command waits for a report. A command to several endpoints (bit mask) never does: SDS13783
    /// forbids answering it.
    /// </summary>
    public override bool ExpectsReport => destinationMask is null && encapsulated.ExpectsReport;

    /// <summary>
    /// Whether <paramref name="received"/> is the answer, from the endpoint this was sent to. Either version of the
    /// encapsulation is accepted, and so is a report the driver already unwrapped.
    /// </summary>
    public override bool IsExpectedReport(CommandClass received) => destinationMask is null && received switch
    {
        MultiChannelEncapsulation e => e.Source == destination && e.Encapsulated is { } inner && encapsulated.IsExpectedReport(inner),
        MultiChannelEncapsulationV1 e => e.Instance == destination && e.Encapsulated is { } inner && encapsulated.IsExpectedReport(inner),
        _ => received.EndpointIndex == destination && encapsulated.IsExpectedReport(received),
    };

    internal static MultiChannelEncapsulation Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var source = (byte)(r.ReadByte() & 0x7F);
        var d = r.ReadByte();
        if (context.GetQuirks(frame.NodeId).SwapsEndpoints) (source, d) = ((byte)(d & 0x7F), 0);
        var inner = CcRegistry.Parse(frame.Payload[2..], frame.NodeId, context, source, frame.FrameType);
        List<byte>? mask = (d & 0x80) != 0 ? [.. BitMask.Parse([(byte)(d & 0x7F)]).Select(x => (byte)x)] : null;
        return new MultiChannelEncapsulation(inner, (byte)(d & 0x7F), mask) { Source = source };
    }
}

/// <summary>V1 (Multi Instance) encapsulation: instance number + command.</summary>
/// <param name="encapsulated">The command.</param>
/// <param name="instance">Instance (endpoint).</param>
public sealed class MultiChannelEncapsulationV1(CommandClass encapsulated, byte instance) : CommandClass, IEncapsulatingCc
{
    /// <inheritdoc/>
    public CommandClass? Encapsulated => encapsulated;

    /// <summary>Instance.</summary>
    public byte Instance => instance;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.CommandEncapsulationV1;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        encapsulated.NodeId = NodeId;
        writer.Byte(instance).Bytes(encapsulated.Serialize(context));
    }

    /// <inheritdoc/>
    public override bool ExpectsReport => encapsulated.ExpectsReport;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) => received switch
    {
        MultiChannelEncapsulationV1 e => e.Instance == instance && e.Encapsulated is { } inner && encapsulated.IsExpectedReport(inner),
        MultiChannelEncapsulation => false,
        _ => received.EndpointIndex == instance && encapsulated.IsExpectedReport(received),
    };

    internal static MultiChannelEncapsulationV1 Parse(CcFrame frame, CcContext context)
    {
        var instance = frame.Reader().ReadByte();
        // Some devices send the version 1 command in the version 2 format: a destination of 0 follows the source.
        // As a version 1 frame that would be an encapsulated No Operation, which makes no sense.
        var start = frame.Payload.Length >= 2 && frame.Payload.Span[1] == 0 ? 2 : 1;
        var inner = CcRegistry.Parse(frame.Payload[start..], frame.NodeId, context, instance, frame.FrameType);
        return new MultiChannelEncapsulationV1(inner, instance);
    }
}

/// <summary>Asks for the number of endpoints.</summary>
public sealed class MultiChannelEndPointGet : CcGet<MultiChannelEndPointReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.EndPointGet;
}

/// <summary>The number of endpoints.</summary>
/// <param name="isDynamic">The count can change.</param>
/// <param name="identicalCapabilities">All endpoints have the same capabilities.</param>
/// <param name="individualCount">Individual endpoints.</param>
/// <param name="aggregatedCount">Aggregated endpoints (v4).</param>
public sealed class MultiChannelEndPointReport(bool isDynamic, bool identicalCapabilities, byte individualCount, byte? aggregatedCount) : CommandClass
{
    /// <summary>The count can change.</summary>
    public bool IsDynamic => isDynamic;
    /// <summary>All endpoints are identical.</summary>
    public bool IdenticalCapabilities => identicalCapabilities;
    /// <summary>Individual endpoints.</summary>
    public byte IndividualCount => individualCount;
    /// <summary>Aggregated endpoints.</summary>
    public byte? AggregatedCount => aggregatedCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.EndPointReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)((isDynamic ? 0x80 : 0) | (identicalCapabilities ? 0x40 : 0))).Byte((byte)(individualCount & 0x7F))
            .Byte((byte)((aggregatedCount ?? 0) & 0x7F));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var hidden = new ValueMetadata { Readable = false };
        yield return new ValueUpdate(new(Cc, 0, "endpointCountIsDynamic"), isDynamic, hidden);
        yield return new ValueUpdate(new(Cc, 0, "endpointsHaveIdenticalCapabilities"), identicalCapabilities, hidden);
        yield return new ValueUpdate(new(Cc, 0, "individualEndpointCount"), (int)individualCount, hidden);
        yield return new ValueUpdate(new(Cc, 0, "aggregatedEndpointCount"), (int)(aggregatedCount ?? 0), hidden);
    }

    internal static MultiChannelEndPointReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var b = r.ReadByte();
        var individual = (byte)(r.ReadByte() & 0x7F);
        byte? aggregated = r.TryReadByte() is { } a ? (byte)(a & 0x7F) : null;
        return new MultiChannelEndPointReport((b & 0x80) != 0, (b & 0x40) != 0, individual, aggregated);
    }
}

/// <summary>Asks for an endpoint's device class and CCs.</summary>
/// <param name="requestedEndpoint">The endpoint.</param>
public sealed class MultiChannelCapabilityGet(byte requestedEndpoint) : CcGet<MultiChannelCapabilityReport>
{
    /// <summary>The endpoint.</summary>
    public byte RequestedEndpoint => requestedEndpoint;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.CapabilityGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(requestedEndpoint & 0x7F));

    /// <inheritdoc/>
    protected override bool Matches(MultiChannelCapabilityReport report) => report.ReportedEndpoint == requestedEndpoint;
}

/// <summary>An endpoint's device class and CCs.</summary>
/// <param name="reportedEndpoint">The endpoint.</param>
/// <param name="isDynamic">Dynamic endpoint.</param>
/// <param name="wasRemoved">A dynamic endpoint that was removed.</param>
/// <param name="deviceClass">Generic/specific class (basic is 0).</param>
/// <param name="commandClasses">Supported and controlled CCs.</param>
public sealed class MultiChannelCapabilityReport(byte reportedEndpoint, bool isDynamic, bool wasRemoved, DeviceClass deviceClass, CommandClassList commandClasses)
    : CommandClass
{
    /// <summary>The endpoint.</summary>
    public byte ReportedEndpoint => reportedEndpoint;
    /// <summary>Dynamic endpoint.</summary>
    public bool IsDynamic => isDynamic;
    /// <summary>Removed.</summary>
    public bool WasRemoved => wasRemoved;
    /// <summary>Device class.</summary>
    public DeviceClass DeviceClass => deviceClass;
    /// <summary>CCs.</summary>
    public CommandClassList CommandClasses => commandClasses;

    /// <inheritdoc/>
    public override global::CL.DeviceProtocols.Protocols.ZWave.Core.CommandClasses Cc => global::CL.DeviceProtocols.Protocols.ZWave.Core.CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.CapabilityReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((isDynamic ? 0x80 : 0) | (reportedEndpoint & 0x7F))).Byte(deviceClass.Generic).Byte(deviceClass.Specific).Bytes(commandClasses.Encode());

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var hidden = new ValueMetadata { Readable = false };
        if (wasRemoved)
        {
            yield return new ValueUpdate(MultiChannelCc.EndpointDeviceClass(reportedEndpoint), null, hidden);
            yield return new ValueUpdate(MultiChannelCc.EndpointCcs(reportedEndpoint), null, hidden);
            yield break;
        }
        yield return new ValueUpdate(MultiChannelCc.EndpointDeviceClass(reportedEndpoint), deviceClass, hidden);
        yield return new ValueUpdate(MultiChannelCc.EndpointCcs(reportedEndpoint), commandClasses.Supported.ToArray(), hidden);
    }

    internal static MultiChannelCapabilityReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var b = r.ReadByte();
        var generic = r.ReadByte();
        var specific = r.ReadByte();
        var ccs = CommandClassList.Parse(r.ReadRest());
        var isDynamic = (b & 0x80) != 0;
        // A dynamic endpoint with the generic class "Non-Interoperable" (0xFF) and no specific class was removed.
        var removed = isDynamic && generic == 0xFF && specific == 0;
        return new MultiChannelCapabilityReport((byte)(b & 0x7F), isDynamic, removed, new DeviceClass(0, generic, specific), ccs);
    }
}

/// <summary>Finds endpoints by device class (0xFF = any).</summary>
/// <param name="genericClass">Generic class.</param>
/// <param name="specificClass">Specific class.</param>
public sealed class MultiChannelEndPointFind(byte genericClass, byte specificClass) : CcGet<MultiChannelEndPointFindReport>
{
    /// <summary>Generic class.</summary>
    public byte GenericClass => genericClass;
    /// <summary>Specific class.</summary>
    public byte SpecificClass => specificClass;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.EndPointFind;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(genericClass).Byte(specificClass);
}

/// <summary>Found endpoints. Several reports may follow each other; the driver merges them.</summary>
/// <param name="reportsToFollow">Reports still to come.</param>
/// <param name="genericClass">Generic class.</param>
/// <param name="specificClass">Specific class.</param>
/// <param name="foundEndpoints">Endpoints.</param>
public sealed class MultiChannelEndPointFindReport(byte reportsToFollow, byte genericClass, byte specificClass, IReadOnlyList<byte> foundEndpoints) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => 0;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => Merge([.. segments.Cast<MultiChannelEndPointFindReport>()]);

    /// <summary>Reports still to come.</summary>
    public byte ReportsToFollow => reportsToFollow;
    /// <summary>Generic class.</summary>
    public byte GenericClass => genericClass;
    /// <summary>Specific class.</summary>
    public byte SpecificClass => specificClass;
    /// <summary>Endpoints.</summary>
    public IReadOnlyList<byte> FoundEndpoints => foundEndpoints;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.EndPointFindReport;

    /// <summary>Combines the segments of a report (all segments, in order) into one (zwave-js <c>mergePartialCCs</c>).</summary>
    /// <param name="segments">The segments.</param>
    public static MultiChannelEndPointFindReport Merge(IReadOnlyList<MultiChannelEndPointFindReport> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        if (segments.Count == 0) throw new ArgumentException("At least one segment is required.", nameof(segments));
        var last = segments[^1];
        return last.AddressedLike(new MultiChannelEndPointFindReport(0, last.GenericClass, last.SpecificClass,
            [.. segments.SelectMany(s => s.FoundEndpoints)]));
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(reportsToFollow).Byte(genericClass).Byte(specificClass).Bytes([.. foundEndpoints.Select(e => (byte)(e & 0x7F))]);

    internal static MultiChannelEndPointFindReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var follow = r.ReadByte();
        var generic = r.ReadByte();
        var specific = r.ReadByte();
        // Some devices omit the list; 0 entries are invalid.
        var eps = r.ReadRest().ToArray().Select(b => (byte)(b & 0x7F)).Where(e => e != 0).ToList();
        return new MultiChannelEndPointFindReport(follow, generic, specific, eps);
    }
}

/// <summary>Asks for the members of an aggregated endpoint.</summary>
/// <param name="requestedEndpoint">The aggregated endpoint.</param>
public sealed class MultiChannelAggregatedMembersGet(byte requestedEndpoint) : CcGet<MultiChannelAggregatedMembersReport>
{
    /// <summary>The aggregated endpoint.</summary>
    public byte RequestedEndpoint => requestedEndpoint;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.AggregatedMembersGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(requestedEndpoint & 0x7F));

    /// <inheritdoc/>
    protected override bool Matches(MultiChannelAggregatedMembersReport report) => report.AggregatedEndpoint == requestedEndpoint;
}

/// <summary>Members of an aggregated endpoint.</summary>
/// <param name="aggregatedEndpoint">The aggregated endpoint.</param>
/// <param name="members">Its members.</param>
public sealed class MultiChannelAggregatedMembersReport(byte aggregatedEndpoint, IReadOnlyList<byte> members) : CommandClass
{
    /// <summary>The aggregated endpoint.</summary>
    public byte AggregatedEndpoint => aggregatedEndpoint;
    /// <summary>Members.</summary>
    public IReadOnlyList<byte> Members => members;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.AggregatedMembersReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        // At least one mask byte, also without members.
        var mask = BitMask.Encode(members.Select(m => (int)m), members.Count == 0 ? 1 : members.Max());
        writer.Byte((byte)(aggregatedEndpoint & 0x7F)).Byte((byte)mask.Length).Bytes(mask);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(MultiChannelCc.AggregatedEndpointMembers(aggregatedEndpoint), members.ToArray(), new ValueMetadata { Readable = false });
    }

    internal static MultiChannelAggregatedMembersReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var ep = (byte)(r.ReadByte() & 0x7F);
        var len = r.ReadByte();
        return new MultiChannelAggregatedMembersReport(ep, [.. BitMask.Parse(r.ReadBytes(len)).Select(x => (byte)x)]);
    }
}

/// <summary>Asks how many instances of a CC exist (v1).</summary>
/// <param name="requestedCc">The CC.</param>
public sealed class MultiChannelGetV1(CommandClasses requestedCc) : CcGet<MultiChannelReportV1>
{
    /// <summary>The CC.</summary>
    public CommandClasses RequestedCc => requestedCc;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.GetV1;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)requestedCc);

    /// <inheritdoc/>
    protected override bool Matches(MultiChannelReportV1 report) => report.RequestedCc == requestedCc;
}

/// <summary>How many instances of a CC exist (v1).</summary>
/// <param name="requestedCc">The CC.</param>
/// <param name="endpointCount">Instances.</param>
public sealed class MultiChannelReportV1(CommandClasses requestedCc, byte endpointCount) : CommandClass
{
    /// <summary>The CC.</summary>
    public CommandClasses RequestedCc => requestedCc;
    /// <summary>Instances.</summary>
    public byte EndpointCount => endpointCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannel;

    /// <inheritdoc/>
    public override byte Command => MultiChannelCc.ReportV1;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)requestedCc).Byte(endpointCount);
}

// ── CRC-16 Encapsulation (0x56) ──────────────────────────────────────────────

/// <summary>CRC-16 Encapsulation CC (0x56).</summary>
public static class Crc16Cc
{
    /// <summary>CommandEncapsulation.</summary>
    public const byte CommandEncapsulation = 0x01;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.CRC16Encapsulation, 1,
        new Dictionary<byte, CcParser> { [CommandEncapsulation] = Crc16Encapsulation.Parse }) { NeverSecure = true };
}

/// <summary>A command with a CRC-16 checksum.</summary>
/// <param name="encapsulated">The command.</param>
public sealed class Crc16Encapsulation(CommandClass encapsulated) : CommandClass, IEncapsulatingCc
{
    /// <inheritdoc/>
    public CommandClass? Encapsulated => encapsulated;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.CRC16Encapsulation;

    /// <inheritdoc/>
    public override byte Command => Crc16Cc.CommandEncapsulation;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        encapsulated.NodeId = NodeId;
        encapsulated.EndpointIndex = EndpointIndex;
        var inner = encapsulated.Serialize(context);
        var crc = Crc16.Compute(inner, Crc16.Compute([0x56, 0x01]));
        writer.Bytes(inner).UInt16(crc);
    }

    /// <inheritdoc/>
    public override bool ExpectsReport => encapsulated.ExpectsReport;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) => Encapsulations.IsExpectedReport(this, encapsulated, received);

    internal static Crc16Encapsulation Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        var data = frame.Payload[..^2];
        var expected = Crc16.Compute(data.Span, Crc16.Compute([0x56, 0x01]));
        var actual = (ushort)((p[^2] << 8) | p[^1]);
        if (expected != actual) throw new ArgumentException("CRC-16 mismatch.");
        var inner = CcRegistry.Parse(data, frame.NodeId, context, frame.EndpointIndex, frame.FrameType);
        inner.Encapsulation |= EncapsulationFlags.Crc16;
        return new Crc16Encapsulation(inner);
    }
}

// ── Multi Command (0x8F) ─────────────────────────────────────────────────────

/// <summary>Multi Command CC (0x8F).</summary>
public static class MultiCommandCc
{
    /// <summary>CommandEncapsulation.</summary>
    public const byte CommandEncapsulation = 0x01;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.MultiCommand, 1,
        new Dictionary<byte, CcParser> { [CommandEncapsulation] = MultiCommandEncapsulation.Parse });
}

/// <summary>Several commands in one frame.</summary>
/// <param name="commands">The commands.</param>
public sealed class MultiCommandEncapsulation(IReadOnlyList<CommandClass> commands) : CommandClass, IMultiEncapsulatingCc
{
    /// <inheritdoc/>
    public IReadOnlyList<CommandClass> EncapsulatedCommands => commands;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiCommand;

    /// <inheritdoc/>
    public override byte Command => MultiCommandCc.CommandEncapsulation;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)commands.Count);
        foreach (var c in commands)
        {
            c.NodeId = NodeId;
            c.EndpointIndex = EndpointIndex; // Multi Command goes inside Multi Channel
            var bytes = c.Serialize(context);
            writer.Byte((byte)bytes.Length).Bytes(bytes);
        }
    }

    internal static MultiCommandEncapsulation Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var n = r.ReadByte();
        List<CommandClass> list = [];
        for (var i = 0; i < n; i++)
        {
            var len = r.ReadByte();
            var start = r.Position;
            r.ReadBytes(len);
            list.Add(CcRegistry.Parse(frame.Payload.Slice(start, len), frame.NodeId, context, frame.EndpointIndex, frame.FrameType));
        }
        return new MultiCommandEncapsulation(list);
    }
}

// ── Transport Service (0x55) ─────────────────────────────────────────────────

/// <summary>Transport Service CC (0x55): splits datagrams larger than one frame.</summary>
public static class TransportServiceCc
{
    /// <summary>FirstSegment (upper 5 bits).</summary>
    public const byte FirstSegment = 0xC0;
    /// <summary>SegmentComplete.</summary>
    public const byte SegmentComplete = 0xE8;
    /// <summary>SegmentRequest.</summary>
    public const byte SegmentRequest = 0xC8;
    /// <summary>SegmentWait.</summary>
    public const byte SegmentWait = 0xF0;
    /// <summary>SubsequentSegment.</summary>
    public const byte SubsequentSegment = 0xE0;

    /// <summary>Largest datagram part per segment.</summary>
    public const int MaxSegmentSize = 39;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.TransportService, 2, new Dictionary<byte, CcParser>
    {
        [FirstSegment] = TransportServiceFirstSegment.Parse,
        [SubsequentSegment] = TransportServiceSubsequentSegment.Parse,
        [SegmentRequest] = (f, _) =>
        {
            var p = f.Payload.Span;
            if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
            return new TransportServiceSegmentRequest((byte)(p[1] >> 4), (ushort)(((p[1] & 0x07) << 8) | p[2]));
        },
        [SegmentComplete] = (f, _) =>
        {
            var p = f.Payload.Span;
            if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
            return new TransportServiceSegmentComplete((byte)(p[1] >> 4));
        },
        [SegmentWait] = (f, _) =>
        {
            var p = f.Payload.Span;
            if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
            return new TransportServiceSegmentWait(p[1]);
        },
    }) { NeverSecure = true };

    /// <summary>Splits a datagram into segments (first + subsequent).</summary>
    public static IReadOnlyList<CommandClass> Segment(byte[] datagram, byte sessionId)
    {
        List<CommandClass> segments = [];
        for (var offset = 0; offset < datagram.Length; offset += MaxSegmentSize)
        {
            var part = datagram.AsSpan(offset, Math.Min(MaxSegmentSize, datagram.Length - offset)).ToArray();
            segments.Add(offset == 0
                ? new TransportServiceFirstSegment((ushort)datagram.Length, sessionId, part)
                : new TransportServiceSubsequentSegment((ushort)datagram.Length, (ushort)offset, sessionId, part));
        }
        return segments;
    }

    internal static void CheckCrc(byte command, ReadOnlySpan<byte> payload)
    {
        // The CRC covers CC ID, the full command byte (with the 3 payload bits) and the payload up to the checksum.
        var crc = Crc16.Compute(payload[1..^2], Crc16.Compute([0x55, (byte)(command | payload[0])]));
        if (crc != (ushort)((payload[^2] << 8) | payload[^1])) throw new ArgumentException("Transport Service CRC mismatch.");
    }

    internal static byte[] WithCrc(byte command, List<byte> body)
    {
        var crc = Crc16.Compute(body.ToArray(), Crc16.Compute([0x55, command]));
        body.Add((byte)(crc >> 8));
        body.Add((byte)crc);
        return [0x55, command, .. body];
    }
}

/// <summary>The first segment of a datagram.</summary>
/// <param name="datagramSize">Total size.</param>
/// <param name="sessionId">Session (0–15).</param>
/// <param name="partialDatagram">This segment's part.</param>
/// <param name="headerExtension">Optional header extension.</param>
public sealed class TransportServiceFirstSegment(ushort datagramSize, byte sessionId, byte[] partialDatagram, byte[]? headerExtension = null) : CommandClass
{
    /// <summary>Total size.</summary>
    public ushort DatagramSize => datagramSize;
    /// <summary>Session.</summary>
    public byte SessionId => sessionId;
    /// <summary>This part.</summary>
    public byte[] PartialDatagram => partialDatagram;
    /// <summary>The header extension, when there is one.</summary>
    public byte[]? HeaderExtension => headerExtension;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TransportService;

    /// <inheritdoc/>
    public override byte Command => (byte)(TransportServiceCc.FirstSegment | ((datagramSize >> 8) & 0x07));

    /// <inheritdoc/>
    public override byte[] Serialize(CcContext context)
    {
        var ext = headerExtension is { Length: > 0 };
        List<byte> body = [(byte)datagramSize, (byte)(((sessionId & 0x0F) << 4) | (ext ? 0x08 : 0))];
        if (ext) body.AddRange([(byte)headerExtension!.Length, .. headerExtension]);
        body.AddRange(partialDatagram);
        return TransportServiceCc.WithCrc(Command, body);
    }

    internal static TransportServiceFirstSegment Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 6) throw new PayloadTooShortException(6, p.Length);
        TransportServiceCc.CheckCrc(TransportServiceCc.FirstSegment, p);
        var size = (ushort)((p[0] << 8) | p[1]);
        var session = (byte)(p[2] >> 4);
        var offset = 3;
        byte[]? ext = null;
        if ((p[2] & 0x08) != 0)
        {
            ext = p.Slice(4, p[3]).ToArray();
            offset += 1 + p[3];
        }
        var part = p[offset..^2].ToArray();
        if (part.Length > TransportServiceCc.MaxSegmentSize) throw new ArgumentException("Segment too large.");
        return new TransportServiceFirstSegment(size, session, part, ext);
    }
}

/// <summary>A later segment of a datagram.</summary>
/// <param name="datagramSize">Total size.</param>
/// <param name="datagramOffset">Offset of this part.</param>
/// <param name="sessionId">Session.</param>
/// <param name="partialDatagram">This part.</param>
/// <param name="headerExtension">Optional header extension.</param>
public sealed class TransportServiceSubsequentSegment(ushort datagramSize, ushort datagramOffset, byte sessionId, byte[] partialDatagram,
    byte[]? headerExtension = null) : CommandClass
{
    /// <summary>Total size.</summary>
    public ushort DatagramSize => datagramSize;
    /// <summary>Offset.</summary>
    public ushort DatagramOffset => datagramOffset;
    /// <summary>Session.</summary>
    public byte SessionId => sessionId;
    /// <summary>This part.</summary>
    public byte[] PartialDatagram => partialDatagram;
    /// <summary>The header extension, when there is one.</summary>
    public byte[]? HeaderExtension => headerExtension;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TransportService;

    /// <inheritdoc/>
    public override byte Command => (byte)(TransportServiceCc.SubsequentSegment | ((datagramSize >> 8) & 0x07));

    /// <inheritdoc/>
    public override byte[] Serialize(CcContext context)
    {
        var ext = headerExtension is { Length: > 0 };
        List<byte> body =
            [(byte)datagramSize, (byte)(((sessionId & 0x0F) << 4) | (ext ? 0x08 : 0) | ((datagramOffset >> 8) & 0x07)), (byte)datagramOffset];
        if (ext) body.AddRange([(byte)headerExtension!.Length, .. headerExtension]);
        body.AddRange(partialDatagram);
        return TransportServiceCc.WithCrc(Command, body);
    }

    internal static TransportServiceSubsequentSegment Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 7) throw new PayloadTooShortException(7, p.Length);
        TransportServiceCc.CheckCrc(TransportServiceCc.SubsequentSegment, p);
        var size = (ushort)((p[0] << 8) | p[1]);
        var session = (byte)(p[2] >> 4);
        var offset = (ushort)(((p[2] & 0x07) << 8) | p[3]);
        var start = 4;
        byte[]? ext = null;
        if ((p[2] & 0x08) != 0)
        {
            ext = p.Slice(5, p[4]).ToArray();
            start += 1 + p[4];
        }
        var part = p[start..^2].ToArray();
        if (part.Length > TransportServiceCc.MaxSegmentSize) throw new ArgumentException("Segment too large.");
        return new TransportServiceSubsequentSegment(size, offset, session, part, ext);
    }
}

/// <summary>Asks the sender to resend a segment.</summary>
/// <param name="sessionId">Session.</param>
/// <param name="datagramOffset">Offset of the missing segment.</param>
public sealed class TransportServiceSegmentRequest(byte sessionId, ushort datagramOffset) : CommandClass
{
    /// <summary>Session.</summary>
    public byte SessionId => sessionId;
    /// <summary>Offset.</summary>
    public ushort DatagramOffset => datagramOffset;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TransportService;

    /// <inheritdoc/>
    public override byte Command => TransportServiceCc.SegmentRequest;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(((sessionId & 0x0F) << 4) | ((datagramOffset >> 8) & 0x07))).Byte((byte)datagramOffset);
}

/// <summary>The datagram arrived completely.</summary>
/// <param name="sessionId">Session.</param>
public sealed class TransportServiceSegmentComplete(byte sessionId) : CommandClass
{
    /// <summary>Session.</summary>
    public byte SessionId => sessionId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TransportService;

    /// <inheritdoc/>
    public override byte Command => TransportServiceCc.SegmentComplete;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)((sessionId & 0x0F) << 4));
}

/// <summary>The receiver is busy with another datagram.</summary>
/// <param name="pendingSegments">Segments it still expects.</param>
public sealed class TransportServiceSegmentWait(byte pendingSegments) : CommandClass
{
    /// <summary>Pending segments.</summary>
    public byte PendingSegments => pendingSegments;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TransportService;

    /// <inheritdoc/>
    public override byte Command => TransportServiceCc.SegmentWait;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(pendingSegments);
}
