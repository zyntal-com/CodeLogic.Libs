using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

// Ported from zwave-js cc/src/cc/MultiChannelAssociationCC.ts (implemented version 5).
//
// Multi-segment reports (reportsToFollow > 0): the driver hands GetAsync only the first segment; segments can be
// combined with MultiChannelAssociationReport.Merge (zwave-js mergePartialCCs).

/// <summary>
/// An endpoint destination of a Multi Channel Association: one endpoint, or (when <see cref="EndpointMask"/> is set)
/// endpoints 1–7 as a bit mask (zwave-js <c>EndpointAddress</c>).
/// </summary>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">The endpoint (0 is the root device); ignored when <see cref="EndpointMask"/> is set.</param>
public sealed record EndpointAddress(byte NodeId, byte Endpoint)
{
    /// <summary>Endpoints 1–7 sent as a bit mask, or null for the single <see cref="Endpoint"/>.</summary>
    public IReadOnlyList<byte>? EndpointMask { get; init; }

    /// <summary>A bit-mask destination: several endpoints (1–7) of one node.</summary>
    public static EndpointAddress Mask(byte nodeId, IReadOnlyList<byte> endpoints) => new(nodeId, 0) { EndpointMask = endpoints };

    /// <summary>The single endpoints this destination stands for.</summary>
    public IEnumerable<byte> Endpoints => EndpointMask ?? [Endpoint];

    /// <inheritdoc/>
    public override string ToString() =>
        EndpointMask is { } m ? $"{NodeId}:[{string.Join(", ", m)}]" : $"{NodeId}:{Endpoint}";
}

/// <summary>Multi Channel Association CC (0x8E): association groups with node and endpoint destinations.</summary>
public static class MultiChannelAssociationCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Remove.</summary>
    public const byte Remove = 0x04;
    /// <summary>Supported Groupings Get.</summary>
    public const byte SupportedGroupingsGet = 0x05;
    /// <summary>Supported Groupings Report.</summary>
    public const byte SupportedGroupingsReport = 0x06;

    /// <summary>The byte that separates node destinations from endpoint destinations.</summary>
    public const byte Marker = 0x00;

    /// <summary>"groupCount" (internal).</summary>
    public static ValueId GroupCount(byte endpoint = 0) => new(CommandClasses.MultiChannelAssociation, endpoint, "groupCount");
    /// <summary>"maxNodes" of a group (internal).</summary>
    public static ValueId MaxNodes(int groupId, byte endpoint = 0) => new(CommandClasses.MultiChannelAssociation, endpoint, "maxNodes", Cch.Key(groupId));
    /// <summary>"nodeIds" of a group (internal).</summary>
    public static ValueId NodeIds(int groupId, byte endpoint = 0) => new(CommandClasses.MultiChannelAssociation, endpoint, "nodeIds", Cch.Key(groupId));
    /// <summary>"endpoints" of a group (internal): a list of <see cref="EndpointAddress"/>.</summary>
    public static ValueId Endpoints(int groupId, byte endpoint = 0) => new(CommandClasses.MultiChannelAssociation, endpoint, "endpoints", Cch.Key(groupId));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.MultiChannelAssociation, 5, new Dictionary<byte, CcParser>
    {
        [Set] = MultiChannelAssociationSet.Parse,
        [Get] = (f, _) => new MultiChannelAssociationGet(f.Reader().ReadByte()),
        [Report] = MultiChannelAssociationReport.Parse,
        [Remove] = MultiChannelAssociationRemove.Parse,
        [SupportedGroupingsGet] = (_, _) => new MultiChannelAssociationSupportedGroupingsGet(),
        [SupportedGroupingsReport] = (f, _) => new MultiChannelAssociationSupportedGroupingsReport(f.Reader().ReadByte()),
    })
    {
        Interviewer = new MultiChannelAssociationInterviewer(),
    };

    /// <summary>The number of groups stored by the interview; 0 when unknown.</summary>
    public static int GroupCountCached(Func<ValueId, object?> storedValue, byte endpoint = 0) =>
        storedValue(GroupCount(endpoint)) is { } v ? Cch.ToInt(v) : 0;

    /// <summary>The maximum number of destinations of a group; 0 when unknown.</summary>
    public static int MaxNodesCached(Func<ValueId, object?> storedValue, int groupId, byte endpoint = 0) =>
        storedValue(MaxNodes(groupId, endpoint)) is { } v ? Cch.ToInt(v) : 0;

    /// <summary>
    /// The destinations of every group 1..group count, as (node, endpoint) pairs with a null endpoint for node
    /// destinations; bit masks are expanded and duplicates removed (zwave-js <c>getAllDestinationsCached</c>).
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<(byte NodeId, byte? Endpoint)>> AllDestinationsCached(
        Func<ValueId, object?> storedValue, byte endpoint = 0)
    {
        var ret = new Dictionary<int, IReadOnlyList<(byte, byte?)>>();
        var count = GroupCountCached(storedValue, endpoint);
        for (var g = 1; g <= count; g++)
        {
            List<(byte NodeId, byte? Endpoint)> destinations = [];
            foreach (var n in Group1Helpers.IntList(storedValue(NodeIds(g, endpoint))) ?? []) destinations.Add(((byte)n, null));
            if (storedValue(Endpoints(g, endpoint)) is IEnumerable<EndpointAddress> eps)
                foreach (var ep in eps)
                    foreach (var e in ep.Endpoints) destinations.Add((ep.NodeId, e));
            ret[g] = [.. destinations.Distinct()];
        }
        return ret;
    }

    /// <summary>Writes node destinations, then the marker and endpoint destinations when there are any.</summary>
    internal static void WriteDestinations(PayloadWriter writer, IReadOnlyList<byte> nodeIds, IReadOnlyList<EndpointAddress> endpoints)
    {
        writer.Bytes([.. nodeIds]);
        if (endpoints.Count == 0) return;
        writer.Byte(Marker);
        foreach (var ep in endpoints)
        {
            var destination = ep.EndpointMask is { } mask
                ? (byte)(BitMask.Encode(mask.Select(e => (int)e), 7)[0] | 0b1000_0000)
                : (byte)(ep.Endpoint & 0b0111_1111);
            writer.Byte(ep.NodeId).Byte(destination);
        }
    }

    /// <summary>Reads node destinations up to the marker, then (node, endpoint) pairs.</summary>
    internal static (byte[] NodeIds, EndpointAddress[] Endpoints) ReadDestinations(ReadOnlySpan<byte> data)
    {
        var marker = data.IndexOf(Marker);
        var nodeIds = (marker < 0 ? data : data[..marker]).ToArray();
        List<EndpointAddress> endpoints = [];
        if (marker >= 0)
        {
            for (var i = marker + 1; i + 1 < data.Length; i += 2)
            {
                var nodeId = data[i];
                var destination = (byte)(data[i + 1] & 0b0111_1111);
                endpoints.Add((data[i + 1] & 0b1000_0000) != 0
                    ? EndpointAddress.Mask(nodeId, [.. BitMask.Parse([destination]).Select(e => (byte)e)])
                    : new EndpointAddress(nodeId, destination));
            }
        }
        return (nodeIds, [.. endpoints]);
    }

    private sealed class MultiChannelAssociationInterviewer : ICcInterviewer
    {
        // zwave-js: after Z-Wave Plus Info, Multi Channel (endpoints for the lifeline) and Association (which defers to this CC).
        public IReadOnlyList<CommandClasses> DependsOn { get; } =
            [CommandClasses.ZWavePlusInfo, CommandClasses.MultiChannel, CommandClasses.Association];

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            ctx.Log("querying number of multi channel association groups...");
            var groupCount = await ctx.GetAsync(new MultiChannelAssociationSupportedGroupingsGet(), ct).ConfigureAwait(false);
            if (groupCount.IsFailure)
            {
                ctx.Log("Querying multi channel association groups timed out, skipping interview...");
                return groupCount.Ok();
            }
            ctx.Log($"supports {groupCount.Value!.GroupCount} multi channel association groups");

            var refresh = await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
            if (refresh.IsFailure) return refresh;

            return await AssociationLifeline.ConfigureAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var mcGroupCount = GroupCountCached(ctx.GetValue, ctx.EndpointIndex);
            // Some devices report more association groups than multi channel association groups.
            var assocGroupCount = AssociationCc.GroupCountCached(ctx.GetValue, ctx.EndpointIndex);
            if (assocGroupCount == 0) assocGroupCount = mcGroupCount;

            for (var groupId = 1; groupId <= mcGroupCount; groupId++)
            {
                ctx.Log($"querying multi channel association group #{groupId}...");
                var group = await ctx.GetAsync(new MultiChannelAssociationGet(groupId), ct).ConfigureAwait(false);
                if (group.IsFailure) continue;
                var g = group.Value!;
                ctx.Log($"received information for multi channel association group #{groupId}: maximum # of nodes: {g.MaxNodes}, "
                    + $"currently assigned nodes: {string.Join(", ", g.NodeIds)}, currently assigned endpoints: {string.Join(", ", g.Endpoints)}");
            }

            if (ctx.Supports(CommandClasses.Association) && assocGroupCount > mcGroupCount)
            {
                ctx.Log("querying additional non-multi-channel association groups...");
                for (var groupId = mcGroupCount + 1; groupId <= assocGroupCount; groupId++)
                {
                    ctx.Log($"querying association group #{groupId}...");
                    var group = await ctx.GetAsync(new AssociationGet(groupId), ct).ConfigureAwait(false);
                    if (group.IsFailure) continue;
                    ctx.Log($"received information for association group #{groupId}: maximum # of nodes: {group.Value!.MaxNodes}, "
                        + $"currently assigned nodes: {string.Join(", ", group.Value.NodeIds)}");
                }
            }
            return Result.Success();
        }
    }
}

/// <summary>Adds node and/or endpoint destinations to an association group.</summary>
public sealed class MultiChannelAssociationSet : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="groupId">The group (1 or higher).</param>
    /// <param name="nodeIds">Node destinations (1–232).</param>
    /// <param name="endpoints">Endpoint destinations.</param>
    public MultiChannelAssociationSet(int groupId, IReadOnlyList<byte>? nodeIds = null, IReadOnlyList<EndpointAddress>? endpoints = null)
    {
        AssociationCc.ValidateGroupId(groupId);
        NodeIds = nodeIds ?? [];
        AssociationCc.ValidateNodeIds(NodeIds);
        GroupId = groupId;
        Endpoints = endpoints ?? [];
    }

    /// <summary>The group.</summary>
    public int GroupId { get; }

    /// <summary>Node destinations.</summary>
    public IReadOnlyList<byte> NodeIds { get; }

    /// <summary>Endpoint destinations.</summary>
    public IReadOnlyList<EndpointAddress> Endpoints { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannelAssociation;

    /// <inheritdoc/>
    public override byte Command => MultiChannelAssociationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)GroupId);
        MultiChannelAssociationCc.WriteDestinations(writer, NodeIds, Endpoints);
    }

    internal static MultiChannelAssociationSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, p.Length);
        var (nodeIds, endpoints) = MultiChannelAssociationCc.ReadDestinations(p[1..]);
        return new MultiChannelAssociationSet(p[0], nodeIds, endpoints);
    }
}

/// <summary>Removes destinations from one or all association groups.</summary>
/// <param name="groupId">The group; null (sent as 0) removes from all groups (version 2).</param>
/// <param name="nodeIds">Node destinations to remove. With no nodes and no endpoints, all destinations are removed.</param>
/// <param name="endpoints">Endpoint destinations to remove.</param>
public sealed class MultiChannelAssociationRemove(int? groupId = null, IReadOnlyList<byte>? nodeIds = null,
    IReadOnlyList<EndpointAddress>? endpoints = null) : CommandClass
{
    /// <summary>The group, or null for all groups.</summary>
    public int? GroupId => groupId;

    /// <summary>Node destinations to remove.</summary>
    public IReadOnlyList<byte>? NodeIds => nodeIds;

    /// <summary>Endpoint destinations to remove.</summary>
    public IReadOnlyList<EndpointAddress>? Endpoints => endpoints;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannelAssociation;

    /// <inheritdoc/>
    public override byte Command => MultiChannelAssociationCc.Remove;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)(groupId ?? 0));
        MultiChannelAssociationCc.WriteDestinations(writer, nodeIds ?? [], endpoints ?? []);
    }

    internal static MultiChannelAssociationRemove Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, p.Length);
        var (nodeIds, endpoints) = MultiChannelAssociationCc.ReadDestinations(p[1..]);
        return new MultiChannelAssociationRemove(p[0] != 0 ? p[0] : null, nodeIds, endpoints);
    }
}

/// <summary>Asks for the destinations of an association group.</summary>
public sealed class MultiChannelAssociationGet : CcGet<MultiChannelAssociationReport>
{
    /// <summary>Creates the command.</summary>
    /// <param name="groupId">The group (1 or higher).</param>
    public MultiChannelAssociationGet(int groupId)
    {
        AssociationCc.ValidateGroupId(groupId);
        GroupId = groupId;
    }

    /// <summary>The group.</summary>
    public int GroupId { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannelAssociation;

    /// <inheritdoc/>
    public override byte Command => MultiChannelAssociationCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)GroupId);

    /// <inheritdoc/>
    protected override bool Matches(MultiChannelAssociationReport report) => report.GroupId == GroupId;
}

/// <summary>The destinations of an association group, possibly split over several reports (<see cref="ReportsToFollow"/>).</summary>
/// <param name="groupId">The group.</param>
/// <param name="maxNodes">How many destinations the group supports.</param>
/// <param name="nodeIds">Node destinations.</param>
/// <param name="endpoints">Endpoint destinations.</param>
/// <param name="reportsToFollow">Reports still to come.</param>
public sealed class MultiChannelAssociationReport(int groupId, int maxNodes, IReadOnlyList<byte> nodeIds,
    IReadOnlyList<EndpointAddress> endpoints, byte reportsToFollow = 0) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => groupId;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => Merge([.. segments.Cast<MultiChannelAssociationReport>()]);

    /// <summary>The group.</summary>
    public int GroupId => groupId;

    /// <summary>How many destinations the group supports.</summary>
    public int MaxNodes => maxNodes;

    /// <summary>Node destinations.</summary>
    public IReadOnlyList<byte> NodeIds => nodeIds;

    /// <summary>Endpoint destinations.</summary>
    public IReadOnlyList<EndpointAddress> Endpoints => endpoints;

    /// <summary>Reports still to come.</summary>
    public byte ReportsToFollow => reportsToFollow;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannelAssociation;

    /// <inheritdoc/>
    public override byte Command => MultiChannelAssociationCc.Report;

    /// <summary>Combines the segments of one report, in order (zwave-js <c>mergePartialCCs</c>): the lists are concatenated.</summary>
    public static MultiChannelAssociationReport Merge(IReadOnlyList<MultiChannelAssociationReport> segments)
    {
        if (segments.Count == 0) throw new ArgumentException("At least one segment is required.", nameof(segments));
        var last = segments[^1];
        return last.AddressedLike(new MultiChannelAssociationReport(last.GroupId, last.MaxNodes,
            [.. segments.SelectMany(s => s.NodeIds)], [.. segments.SelectMany(s => s.Endpoints)]));
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)groupId).Byte((byte)maxNodes).Byte(reportsToFollow);
        MultiChannelAssociationCc.WriteDestinations(writer, nodeIds, endpoints);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(MultiChannelAssociationCc.MaxNodes(groupId, EndpointIndex), maxNodes);
        yield return new ValueUpdate(MultiChannelAssociationCc.NodeIds(groupId, EndpointIndex), (IReadOnlyList<int>)[.. nodeIds.Select(n => (int)n)]);
        yield return new ValueUpdate(MultiChannelAssociationCc.Endpoints(groupId, EndpointIndex), endpoints);
    }

    internal static MultiChannelAssociationReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        var (nodeIds, endpoints) = MultiChannelAssociationCc.ReadDestinations(p[3..]);
        return new MultiChannelAssociationReport(p[0], p[1], nodeIds, endpoints, p[2]);
    }
}

/// <summary>Asks for the number of multi channel association groups.</summary>
public sealed class MultiChannelAssociationSupportedGroupingsGet : CcGet<MultiChannelAssociationSupportedGroupingsReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannelAssociation;

    /// <inheritdoc/>
    public override byte Command => MultiChannelAssociationCc.SupportedGroupingsGet;
}

/// <summary>The number of multi channel association groups (consecutive, starting at 1).</summary>
/// <param name="groupCount">The number of groups.</param>
public sealed class MultiChannelAssociationSupportedGroupingsReport(int groupCount) : CommandClass
{
    /// <summary>The number of groups.</summary>
    public int GroupCount => groupCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultiChannelAssociation;

    /// <inheritdoc/>
    public override byte Command => MultiChannelAssociationCc.SupportedGroupingsReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)groupCount);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(MultiChannelAssociationCc.GroupCount(EndpointIndex), groupCount);
    }
}
