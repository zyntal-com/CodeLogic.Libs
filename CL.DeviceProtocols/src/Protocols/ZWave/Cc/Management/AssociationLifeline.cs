using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

/// <summary>
/// Assigns the controller to the lifeline association group of a node or endpoint, by spec defaults only.
/// </summary>
/// <remarks>
/// Ported from zwave-js cc/src/lib/utils.ts (<c>getLifelineGroupIds</c>, <c>configureLifelineAssociations</c>), without
/// device config: group 1 is the lifeline when the node supports Z-Wave Plus Info, or when AGI reports the "General:
/// Lifeline" profile for group 1. Not ported: lifeline groups and the node/multi channel strategy from device config
/// files.
/// </remarks>
public static class AssociationLifeline
{
    /// <summary>
    /// The lifeline groups: those of the node's device handler, and by spec defaults group 1 when the node supports
    /// Z-Wave Plus Info (zwave-js <c>getLifelineGroupIds</c>).
    /// </summary>
    public static IReadOnlyList<int> LifelineGroupIds(ICcInterviewContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        // Z-Wave Plus is a property of the node: endpoints may leave the CC out (zwave-js asks the root device).
        IReadOnlyList<int> standard = ctx.Supports(CommandClasses.ZWavePlusInfo)
            || (ctx.EndpointIndex > 0 && ctx.CcContext.GetSupportedVersion(ctx.NodeId, 0, CommandClasses.ZWavePlusInfo) > 0) ? [1] : [];
        return ctx.Device?.LifelineGroups is { Count: > 0 } known ? [.. known.Union(standard).Order()] : standard;
    }

    /// <summary>
    /// Checks and assigns the lifeline associations of the endpoint being interviewed, using the values stored by the
    /// Association and Multi Channel Association interviews. Stores <see cref="AssociationCc.HasLifeline"/>.
    /// </summary>
    public static async Task<Result> ConfigureAsync(ICcInterviewContext ctx, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var ct = cancellationToken;
        var ownNodeId = (byte)ctx.CcContext.OwnNodeId;
        var ep = ctx.EndpointIndex;

        // Multi Channel associations only when the node supports Multi Channel (zwave-js #1109).
        var nodeSupportsMultiChannel = ep > 0 || ctx.Supports(CommandClasses.MultiChannel);
        var assocSupported = ctx.Supports(CommandClasses.Association);
        var mcSupported = ctx.Supports(CommandClasses.MultiChannelAssociation);
        var mcGroupCount = mcSupported ? MultiChannelAssociationCc.GroupCountCached(ctx.GetValue, ep) : 0;
        var mcVersion = ctx.VersionOf(CommandClasses.MultiChannelAssociation);

        List<int> lifelineGroups = [.. LifelineGroupIds(ctx)];
        if (lifelineGroups.Count == 0 && ctx.Supports(CommandClasses.AssociationGroupInformation))
        {
            // Last resort: the "General: Lifeline" AGI profile; the lifeline MUST be group 1.
            var info = await ctx.GetAsync(new AssociationGroupInfoInfoGet(1, refreshCache: true), ct).ConfigureAwait(false);
            if (info.IsSuccess && info.Value!.Groups.Count > 0 && info.Value.Groups[0].Profile == AssociationGroupInfoProfiles.GeneralLifeline)
                lifelineGroups.Add(1);
        }

        if (lifelineGroups.Count == 0)
        {
            ctx.Log("No information about Lifeline associations, cannot assign ourselves!");
            ctx.SetValue(AssociationCc.HasLifeline(ep), false);
            return Result.Success();
        }

        ctx.Log($"Checking/assigning lifeline groups: {string.Join(", ", lifelineGroups)} (supports classic associations: "
            + $"{assocSupported}, supports multi channel associations: {mcSupported})");

        foreach (var group in lifelineGroups)
        {
            var groupSupportsMultiChannel = group <= mcGroupCount;
            var mustUseNodeAssociation = !groupSupportsMultiChannel || !nodeSupportsMultiChannel || ctx.Device?.UsesNodeAssociation(group) == true;
            var mustUseMultiChannelAssociation = !mustUseNodeAssociation && ep == 0 && ctx.Device?.UsesEndpointAssociation(group) == true;
            if (!mustUseNodeAssociation && !mustUseMultiChannelAssociation && ep == 0)
            {
                // A multi channel device whose endpoints don't support associations needs an endpoint association on the root.
                var others = ctx.EndpointIndexes.Where(e => e != 0).ToList();
                if (others.Count > 0 && others.All(e => !EndpointSupportsAssociation(ctx, e)))
                    mustUseMultiChannelAssociation = true;
            }

            ctx.Log($"Configuring lifeline group #{group}: group supports multi channel: {groupSupportsMultiChannel}, "
                + $"must use node association: {mustUseNodeAssociation}, must use endpoint association: {mustUseMultiChannelAssociation}");

            // Associations left over by other controller software (our node with an endpoint other than 0) break reporting.
            var invalid = McDestinations(ctx, group)
                .Where(d => d.NodeId == ownNodeId && d.Endpoint is { } e && e != 0)
                .Select(d => new EndpointAddress(d.NodeId, d.Endpoint!.Value))
                .ToList();
            if (invalid.Count > 0 && mcSupported && groupSupportsMultiChannel)
            {
                ctx.Log($"Found invalid lifeline associations in group #{group}, removing them...");
                await ctx.SendAsync(new MultiChannelAssociationRemove(group, endpoints: invalid), ct).ConfigureAwait(false);
                await ctx.GetAsync(new MultiChannelAssociationGet(group), ct).ConfigureAwait(false);
            }

            var hasLifeline = false;

            // First try: a node association.
            if (!mustUseMultiChannelAssociation)
            {
                if (IsAssignedAsNodeAssociation(ctx, group, groupSupportsMultiChannel, ownNodeId))
                {
                    hasLifeline = true;
                    ctx.Log($"Lifeline group #{group} is already assigned with a node association");
                }
                else if (assocSupported && AssociationCc.MaxNodesCached(ctx.GetValue, group, ep) > 0)
                {
                    ctx.Log($"Assigning lifeline group #{group} with a node association via Association CC...");
                    if (IsAssignedAsEndpointAssociation(ctx, group, ownNodeId) && mcSupported)
                    {
                        await ctx.SendAsync(new MultiChannelAssociationRemove(group, endpoints: [new EndpointAddress(ownNodeId, 0)]), ct)
                            .ConfigureAwait(false);
                        await ctx.GetAsync(new MultiChannelAssociationGet(group), ct).ConfigureAwait(false);
                    }
                    await ctx.SendAsync(new AssociationSet(group, [ownNodeId]), ct).ConfigureAwait(false);
                    // Don't trust that it worked.
                    var report = await ctx.GetAsync(new AssociationGet(group), ct).ConfigureAwait(false);
                    hasLifeline = report.IsSuccess && report.Value!.NodeIds.Contains(ownNodeId);
                    ctx.Log(hasLifeline
                        ? $"Lifeline group #{group} was assigned with a node association via Association CC"
                        : $"Assigning lifeline group #{group} with a node association via Association CC did not work");
                }

                // Second try: a node association through Multi Channel Association CC.
                if (!hasLifeline && mcSupported && MultiChannelAssociationCc.MaxNodesCached(ctx.GetValue, group, ep) > 0)
                {
                    ctx.Log($"Assigning lifeline group #{group} with a node association via Multi Channel Association CC...");
                    if (IsAssignedAsEndpointAssociation(ctx, group, ownNodeId))
                        await ctx.SendAsync(new MultiChannelAssociationRemove(group, endpoints: [new EndpointAddress(ownNodeId, 0)]), ct)
                            .ConfigureAwait(false);
                    await ctx.SendAsync(new MultiChannelAssociationSet(group, nodeIds: [ownNodeId]), ct).ConfigureAwait(false);
                    var report = await ctx.GetAsync(new MultiChannelAssociationGet(group), ct).ConfigureAwait(false);
                    hasLifeline = report.IsSuccess && report.Value!.NodeIds.Contains(ownNodeId);
                    ctx.Log(hasLifeline
                        ? $"Lifeline group #{group} was assigned with a node association via Multi Channel Association CC"
                        : $"Assigning lifeline group #{group} with a node association via Multi Channel Association CC did not work");
                }
            }

            // Third try: an endpoint association to our root endpoint (Multi Channel Association V3+).
            if (!hasLifeline && !mustUseNodeAssociation)
            {
                if (IsAssignedAsEndpointAssociation(ctx, group, ownNodeId))
                {
                    hasLifeline = true;
                    ctx.Log($"Lifeline group #{group} is already assigned with an endpoint association");
                }
                else if (mcSupported && mcVersion >= 3 && MultiChannelAssociationCc.MaxNodesCached(ctx.GetValue, group, ep) > 0)
                {
                    ctx.Log($"Assigning lifeline group #{group} with a multi channel association...");
                    if (IsAssignedAsNodeAssociation(ctx, group, groupSupportsMultiChannel, ownNodeId))
                    {
                        // Some devices don't share node associations between the two CCs correctly: remove from both.
                        await ctx.SendAsync(new MultiChannelAssociationRemove(group, nodeIds: [ownNodeId]), ct).ConfigureAwait(false);
                        if (assocSupported)
                        {
                            await ctx.SendAsync(new AssociationRemove(group, [ownNodeId]), ct).ConfigureAwait(false);
                            await ctx.GetAsync(new AssociationGet(group), ct).ConfigureAwait(false);
                        }
                    }
                    await ctx.SendAsync(new MultiChannelAssociationSet(group, endpoints: [new EndpointAddress(ownNodeId, 0)]), ct)
                        .ConfigureAwait(false);
                    var report = await ctx.GetAsync(new MultiChannelAssociationGet(group), ct).ConfigureAwait(false);
                    hasLifeline = report.IsSuccess
                        && report.Value!.Endpoints.Any(a => a.NodeId == ownNodeId && a.EndpointMask is null && a.Endpoint == 0);
                    ctx.Log(hasLifeline
                        ? $"Lifeline group #{group} was assigned with a multi channel association"
                        : $"Assigning lifeline group #{group} with a multi channel association did not work");
                }
            }

            // Last try, for real Z-Wave Plus lifelines: an endpoint association on the root device. Endpoints are interviewed
            // after the root, so this replaces what was set up there.
            // Not when the root must have a plain node association: that one would be taken away here.
            if (!hasLifeline && group == 1 && ctx.Root is { } root && root.Supports(CommandClasses.ZWavePlusInfo)
                && nodeSupportsMultiChannel && root.Device?.UsesNodeAssociation(group) != true)
                hasLifeline = await AssignOnRootAsync(root, group, ownNodeId, ct).ConfigureAwait(false);

            if (!hasLifeline) ctx.Log($"All attempts to assign lifeline group #{group} failed, skipping...");
        }

        // Remember that the association assignment was done.
        ctx.SetValue(AssociationCc.HasLifeline(ep), true);
        return Result.Success();
    }

    /// <summary>
    /// Makes sure the controller is in the first group of the node that sends a command, when AGI says which one that is
    /// and it is not the lifeline (zwave-js <c>assignLifelineIssueingCommand</c>).
    /// </summary>
    public static async Task AssignGroupSendingAsync(ICcInterviewContext ctx, CommandClasses cc, byte command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var root = ctx.Root ?? ctx;
        if (!root.Supports(CommandClasses.AssociationGroupInformation)) return;
        if (AssociationGroupInfoCc.FindGroupsForIssuedCommand(root, cc, command) is not [var group, ..]) return;
        var own = (byte)root.CcContext.OwnNodeId;
        if (McDestinations(root, group).Any(d => d.NodeId == own)
            || (AssociationCc.AllDestinationsCached(root.GetValue).TryGetValue(group, out var nodes) && nodes.Contains(own))) return;

        root.Log($"Joining association group #{group} to receive {cc} commands...");
        if (root.Supports(CommandClasses.Association) && AssociationCc.MaxNodesCached(root.GetValue, group) > 0)
        {
            await root.SendAsync(new AssociationSet(group, [own]), cancellationToken).ConfigureAwait(false);
            await root.GetAsync(new AssociationGet(group), cancellationToken).ConfigureAwait(false);
        }
        else if (root.Supports(CommandClasses.MultiChannelAssociation) && MultiChannelAssociationCc.MaxNodesCached(root.GetValue, group) > 0)
        {
            await root.SendAsync(new MultiChannelAssociationSet(group, nodeIds: [own]), cancellationToken).ConfigureAwait(false);
            await root.GetAsync(new MultiChannelAssociationGet(group), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> AssignOnRootAsync(ICcInterviewContext root, int group, byte ownNodeId, CancellationToken ct)
    {
        if (IsAssignedAsEndpointAssociation(root, group, ownNodeId)) return true;
        if (!root.Supports(CommandClasses.MultiChannelAssociation)) return false;
        root.Log($"Assigning lifeline group #{group} with a multi channel association on the root device...");
        if (IsAssignedAsNodeAssociation(root, group, true, ownNodeId))
        {
            // A node association may be in the way, in either of the two command classes.
            await root.SendAsync(new MultiChannelAssociationRemove(group, nodeIds: [ownNodeId]), ct).ConfigureAwait(false);
            if (root.Supports(CommandClasses.Association))
            {
                await root.SendAsync(new AssociationRemove(group, [ownNodeId]), ct).ConfigureAwait(false);
                await root.GetAsync(new AssociationGet(group), ct).ConfigureAwait(false);
            }
        }
        await root.SendAsync(new MultiChannelAssociationSet(group, endpoints: [new EndpointAddress(ownNodeId, 0)]), ct).ConfigureAwait(false);
        var report = await root.GetAsync(new MultiChannelAssociationGet(group), ct).ConfigureAwait(false);
        return report.IsSuccess && report.Value!.Endpoints.Any(a => a.NodeId == ownNodeId && a.EndpointMask is null && a.Endpoint == 0);
    }

    private static IReadOnlyList<(byte NodeId, byte? Endpoint)> McDestinations(ICcInterviewContext ctx, int group) =>
        ctx.Supports(CommandClasses.MultiChannelAssociation)
        && MultiChannelAssociationCc.AllDestinationsCached(ctx.GetValue, ctx.EndpointIndex).TryGetValue(group, out var d) ? d : [];

    private static bool IsAssignedAsNodeAssociation(ICcInterviewContext ctx, int group, bool groupSupportsMultiChannel, byte ownNodeId)
    {
        var ep = ctx.EndpointIndex;
        // Groups that share their associations with the root report 0 max nodes; they don't count.
        if (groupSupportsMultiChannel && ctx.Supports(CommandClasses.MultiChannelAssociation)
            && MultiChannelAssociationCc.MaxNodesCached(ctx.GetValue, group, ep) > 0
            && McDestinations(ctx, group).Any(d => d.NodeId == ownNodeId && d.Endpoint is null))
            return true;
        return ctx.Supports(CommandClasses.Association)
            && AssociationCc.MaxNodesCached(ctx.GetValue, group, ep) > 0
            && AssociationCc.AllDestinationsCached(ctx.GetValue, ep).TryGetValue(group, out var nodes)
            && nodes.Contains(ownNodeId);
    }

    private static bool IsAssignedAsEndpointAssociation(ICcInterviewContext ctx, int group, byte ownNodeId) =>
        ctx.Supports(CommandClasses.MultiChannelAssociation)
        && MultiChannelAssociationCc.MaxNodesCached(ctx.GetValue, group, ctx.EndpointIndex) > 0
        && McDestinations(ctx, group).Any(d => d.NodeId == ownNodeId && d.Endpoint == 0);

    private static bool EndpointSupportsAssociation(ICcInterviewContext ctx, byte endpoint) =>
        ctx.GetValue(MultiChannelCc.EndpointCcs(endpoint)) is IEnumerable<CommandClasses> ccs
        && ccs.Any(c => c is CommandClasses.Association or CommandClasses.MultiChannelAssociation);
}
