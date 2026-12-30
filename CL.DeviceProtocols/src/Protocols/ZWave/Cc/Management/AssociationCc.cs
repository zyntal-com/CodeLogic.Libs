using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

// Ported from zwave-js cc/src/cc/AssociationCC.ts (implemented version 4).
//
// Not ported: the device-config fallback of getMaxNodesCached (hidden association groups defined in config files).
// Multi-segment reports (reportsToFollow > 0) are merged by the driver (IPartialReport).

/// <summary>Association CC (0x85): which nodes a node sends commands to, per association group.</summary>
public static class AssociationCc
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
    /// <summary>Specific Group Get (version 2).</summary>
    public const byte SpecificGroupGet = 0x0B;
    /// <summary>Specific Group Report (version 2).</summary>
    public const byte SpecificGroupReport = 0x0C;

    /// <summary>The highest classic node ID that can be a destination (zwave-js <c>MAX_NODES</c>).</summary>
    public const int MaxNodeId = 232;

    /// <summary>"hasLifeline" (internal): whether the lifeline association was configured.</summary>
    public static ValueId HasLifeline(byte endpoint = 0) => new(CommandClasses.Association, endpoint, "hasLifeline");
    /// <summary>"groupCount" (internal).</summary>
    public static ValueId GroupCount(byte endpoint = 0) => new(CommandClasses.Association, endpoint, "groupCount");
    /// <summary>"maxNodes" of a group (internal).</summary>
    public static ValueId MaxNodes(int groupId, byte endpoint = 0) => new(CommandClasses.Association, endpoint, "maxNodes", Cch.Key(groupId));
    /// <summary>"nodeIds" of a group (internal).</summary>
    public static ValueId NodeIds(int groupId, byte endpoint = 0) => new(CommandClasses.Association, endpoint, "nodeIds", Cch.Key(groupId));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Association, 4, new Dictionary<byte, CcParser>
    {
        [Set] = AssociationSet.Parse,
        [Get] = AssociationGet.Parse,
        [Report] = AssociationReport.Parse,
        [Remove] = AssociationRemove.Parse,
        [SupportedGroupingsGet] = (_, _) => new AssociationSupportedGroupingsGet(),
        [SupportedGroupingsReport] = (f, _) => new AssociationSupportedGroupingsReport(f.Reader().ReadByte()),
        [SpecificGroupGet] = (_, _) => new AssociationSpecificGroupGet(),
        [SpecificGroupReport] = (f, _) => new AssociationSpecificGroupReport(f.Reader().ReadByte()),
    })
    {
        Interviewer = new AssociationInterviewer(),
    };

    /// <summary>The number of groups stored by the interview (zwave-js <c>getGroupCountCached</c>); 0 when unknown.</summary>
    public static int GroupCountCached(Func<ValueId, object?> storedValue, byte endpoint = 0) =>
        storedValue(GroupCount(endpoint)) is { } v ? Cch.ToInt(v) : 0;

    /// <summary>The maximum number of destinations of a group (zwave-js <c>getMaxNodesCached</c>, without device config); 0 when unknown.</summary>
    public static int MaxNodesCached(Func<ValueId, object?> storedValue, int groupId, byte endpoint = 0) =>
        storedValue(MaxNodes(groupId, endpoint)) is { } v ? Cch.ToInt(v) : 0;

    /// <summary>The destinations of every group 1..group count, without duplicates (zwave-js <c>getAllDestinationsCached</c>).</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<int>> AllDestinationsCached(Func<ValueId, object?> storedValue, byte endpoint = 0)
    {
        var ret = new Dictionary<int, IReadOnlyList<int>>();
        var count = GroupCountCached(storedValue, endpoint);
        for (var g = 1; g <= count; g++)
            ret[g] = [.. (Group1Helpers.IntList(storedValue(NodeIds(g, endpoint))) ?? []).Distinct()];
        return ret;
    }

    internal static void ValidateGroupId(int groupId)
    {
        if (groupId < 1) throw new ArgumentException("The group id must be positive!", nameof(groupId));
    }

    internal static void ValidateNodeIds(IEnumerable<byte> nodeIds)
    {
        if (nodeIds.Any(n => n is < 1 or > MaxNodeId))
            throw new ArgumentException($"All node IDs must be between 1 and {MaxNodeId}!", nameof(nodeIds));
    }

    private sealed class AssociationInterviewer : ICcInterviewer
    {
        // zwave-js: interviewed after Z-Wave Plus Info and Multi Channel (endpoint information for the lifeline).
        public IReadOnlyList<CommandClasses> DependsOn { get; } = [CommandClasses.ZWavePlusInfo, CommandClasses.MultiChannel];

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            // Even with Multi Channel Association, the number of normal groups is needed: some devices report more.
            ctx.Log("querying number of association groups...");
            var groupCount = await ctx.GetAsync(new AssociationSupportedGroupingsGet(), ct).ConfigureAwait(false);
            if (groupCount.IsFailure)
            {
                ctx.Log("Querying association groups timed out, skipping interview...");
                return groupCount.Ok();
            }
            ctx.Log($"supports {groupCount.Value!.GroupCount} association groups");

            var refresh = await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
            if (refresh.IsFailure) return refresh;

            if (ctx.Supports(CommandClasses.MultiChannelAssociation))
            {
                ctx.Log("delaying configuration of lifeline associations until after Multi Channel Association interview...");
                return Result.Success();
            }
            return await AssociationLifeline.ConfigureAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var count = GroupCountCached(ctx.GetValue, ctx.EndpointIndex);
            for (var groupId = 1; groupId <= count; groupId++)
            {
                ctx.Log($"querying association group #{groupId}...");
                var group = await ctx.GetAsync(new AssociationGet(groupId), ct).ConfigureAwait(false);
                if (group.IsSuccess)
                    ctx.Log($"received information for association group #{groupId}: maximum # of nodes: {group.Value!.MaxNodes}, "
                        + $"currently assigned nodes: {string.Join(", ", group.Value.NodeIds)}");
            }
            return Result.Success();
        }
    }
}

/// <summary>Adds nodes to an association group.</summary>
public sealed class AssociationSet : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="groupId">The group (1 or higher).</param>
    /// <param name="nodeIds">The nodes to add (1–232).</param>
    public AssociationSet(int groupId, IReadOnlyList<byte> nodeIds)
    {
        AssociationCc.ValidateGroupId(groupId);
        AssociationCc.ValidateNodeIds(nodeIds);
        GroupId = groupId;
        NodeIds = nodeIds;
    }

    /// <summary>The group.</summary>
    public int GroupId { get; }

    /// <summary>The nodes to add.</summary>
    public IReadOnlyList<byte> NodeIds { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)GroupId).Bytes([.. NodeIds]);

    internal static AssociationSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        return new AssociationSet(p[0], p[1..].ToArray());
    }
}

/// <summary>Removes nodes from one or all association groups.</summary>
/// <param name="groupId">The group; null (sent as 0) removes from all groups (version 2).</param>
/// <param name="nodeIds">The nodes; null or empty removes all nodes. Invalid node IDs are allowed (zwave-js GH#3606).</param>
public sealed class AssociationRemove(int? groupId = null, IReadOnlyList<byte>? nodeIds = null) : CommandClass
{
    /// <summary>The group, or null for all groups.</summary>
    public int? GroupId => groupId;

    /// <summary>The nodes, or null for all nodes.</summary>
    public IReadOnlyList<byte>? NodeIds => nodeIds;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.Remove;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(groupId ?? 0)).Bytes([.. nodeIds ?? []]);

    internal static AssociationRemove Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, p.Length);
        return new AssociationRemove(p[0] != 0 ? p[0] : null, p[1..].ToArray());
    }
}

/// <summary>Asks for the destinations of an association group.</summary>
public sealed class AssociationGet : CcGet<AssociationReport>
{
    /// <summary>Creates the command.</summary>
    /// <param name="groupId">The group (1 or higher).</param>
    public AssociationGet(int groupId)
    {
        AssociationCc.ValidateGroupId(groupId);
        GroupId = groupId;
    }

    /// <summary>The group.</summary>
    public int GroupId { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)GroupId);

    /// <inheritdoc/>
    protected override bool Matches(AssociationReport report) => report.GroupId == GroupId;

    internal static AssociationGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The destinations of an association group, possibly split over several reports (<see cref="ReportsToFollow"/>).</summary>
/// <param name="groupId">The group.</param>
/// <param name="maxNodes">How many destinations the group supports.</param>
/// <param name="nodeIds">The destinations.</param>
/// <param name="reportsToFollow">Reports still to come.</param>
public sealed class AssociationReport(int groupId, int maxNodes, IReadOnlyList<byte> nodeIds, byte reportsToFollow = 0) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => groupId;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => Merge([.. segments.Cast<AssociationReport>()]);

    /// <summary>The group.</summary>
    public int GroupId => groupId;

    /// <summary>How many destinations the group supports.</summary>
    public int MaxNodes => maxNodes;

    /// <summary>The destinations.</summary>
    public IReadOnlyList<byte> NodeIds => nodeIds;

    /// <summary>Reports still to come.</summary>
    public byte ReportsToFollow => reportsToFollow;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.Report;

    /// <summary>Combines the segments of one report, in order (zwave-js <c>mergePartialCCs</c>): the node lists are concatenated.</summary>
    public static AssociationReport Merge(IReadOnlyList<AssociationReport> segments)
    {
        if (segments.Count == 0) throw new ArgumentException("At least one segment is required.", nameof(segments));
        var last = segments[^1];
        return last.AddressedLike(new AssociationReport(last.GroupId, last.MaxNodes, [.. segments.SelectMany(s => s.NodeIds)]));
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)groupId).Byte((byte)maxNodes).Byte(reportsToFollow).Bytes([.. nodeIds]);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(AssociationCc.MaxNodes(groupId, EndpointIndex), maxNodes);
        yield return new ValueUpdate(AssociationCc.NodeIds(groupId, EndpointIndex), (IReadOnlyList<int>)[.. nodeIds.Select(n => (int)n)]);
    }

    internal static AssociationReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        return new AssociationReport(p[0], p[1], p[3..].ToArray(), p[2]);
    }
}

/// <summary>Asks for the number of association groups.</summary>
public sealed class AssociationSupportedGroupingsGet : CcGet<AssociationSupportedGroupingsReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.SupportedGroupingsGet;
}

/// <summary>The number of association groups (consecutive, starting at 1).</summary>
/// <param name="groupCount">The number of groups.</param>
public sealed class AssociationSupportedGroupingsReport(int groupCount) : CommandClass
{
    /// <summary>The number of groups.</summary>
    public int GroupCount => groupCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.SupportedGroupingsReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)groupCount);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(AssociationCc.GroupCount(EndpointIndex), groupCount);
    }
}

/// <summary>Asks for the group of the most recently detected button press (version 2).</summary>
public sealed class AssociationSpecificGroupGet : CcGet<AssociationSpecificGroupReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.SpecificGroupGet;
}

/// <summary>The group of the most recently detected button press (version 2).</summary>
/// <param name="group">The group (0: none).</param>
public sealed class AssociationSpecificGroupReport(int group) : CommandClass
{
    /// <summary>The group.</summary>
    public int Group => group;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Association;

    /// <inheritdoc/>
    public override byte Command => AssociationCc.SpecificGroupReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)group);
}
