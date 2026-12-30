using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>Where an association group sends to.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">Its endpoint, or null for the node itself.</param>
public sealed record AssociationDestination(byte NodeId, byte? Endpoint = null);

/// <summary>An association group of a node or endpoint: the nodes it sends commands to by itself.</summary>
/// <param name="Group">The group (1 and up).</param>
/// <param name="Name">The name the device gives it, or null.</param>
/// <param name="MaxDestinations">How many destinations fit, or 0 when not known.</param>
/// <param name="Destinations">The destinations, as last reported.</param>
public sealed record NodeAssociationGroup(int Group, string? Name, int MaxDestinations, IReadOnlyList<AssociationDestination> Destinations)
{
    /// <summary>The command classes it sends; empty when the device does not tell.</summary>
    public IReadOnlyList<CommandClasses> Sends { get; init; } = [];
}

/// <summary>Whether an association is allowed (zwave-js <c>AssociationCheckResult</c>).</summary>
public enum AssociationCheck
{
    /// <summary>Allowed.</summary>
    Ok,
    /// <summary>A node cannot be associated with itself.</summary>
    SelfAssociation,
    /// <summary>The two have different security classes.</summary>
    SecurityClassMismatch,
    /// <summary>The source does not have the key of the destination.</summary>
    SecurityClassNotGranted,
    /// <summary>The destination supports none of the commands that the group sends.</summary>
    NoSupportedCommands,
    /// <summary>A Long Range node only talks to the controller.</summary>
    LongRange,
}

/// <summary>Association groups: listing, adding and removing destinations.</summary>
/// <remarks>Ported from zwave-js <c>cc/src/lib/utils.ts</c> (<c>checkAssociation</c>, <c>addAssociations</c>, <c>removeAssociations</c>).</remarks>
public sealed partial class ZWaveDriver
{
    /// <summary>Raised after the association groups of a node were changed with this driver.</summary>
    public event Action<ZWaveNode>? AssociationsChanged;

    /// <summary>The association groups of a node or endpoint as they were last read; empty when it has none.</summary>
    public IReadOnlyList<NodeAssociationGroup> GetAssociationGroups(ushort nodeId, byte endpoint = 0)
    {
        if (!_nodes.TryGetValue(nodeId, out var node)) return [];
        var plain = node.Supports(CommandClasses.Association, endpoint);
        var multi = node.Supports(CommandClasses.MultiChannelAssociation, endpoint);
        var plainCount = plain ? AssociationCc.GroupCountCached(node.GetValue, endpoint) : 0;
        var multiCount = multi ? MultiChannelAssociationCc.GroupCountCached(node.GetValue, endpoint) : 0;
        var groups = new List<NodeAssociationGroup>();
        for (var group = 1; group <= Math.Max(plainCount, multiCount); group++)
        {
            var max = group <= multiCount ? MultiChannelAssociationCc.MaxNodesCached(node.GetValue, group, endpoint) : 0;
            if (max == 0) max = AssociationCc.MaxNodesCached(node.GetValue, group, endpoint);
            var sends = node.GetValue(AssociationGroupInfoCc.IssuedCommands(group, endpoint)) as IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>>;
            groups.Add(new NodeAssociationGroup(group, node.GetValue(AssociationGroupInfoCc.GroupName(group, endpoint)) as string, max,
                DestinationsOf(node, group, endpoint)) { Sends = sends is null ? [] : [.. sends.Keys] });
        }
        return groups;
    }

    // Some devices do not share the list between the two command classes: both count.
    private static IReadOnlyList<AssociationDestination> DestinationsOf(ZWaveNode node, int group, byte endpoint)
    {
        var all = new List<AssociationDestination>();
        if (node.Supports(CommandClasses.MultiChannelAssociation, endpoint)
            && MultiChannelAssociationCc.AllDestinationsCached(node.GetValue, endpoint).TryGetValue(group, out var multi))
            all.AddRange(multi.Select(d => new AssociationDestination(d.NodeId, d.Endpoint)));
        if (node.Supports(CommandClasses.Association, endpoint)
            && AssociationCc.AllDestinationsCached(node.GetValue, endpoint).TryGetValue(group, out var plain))
            all.AddRange(plain.Select(id => new AssociationDestination((byte)id)));
        return [.. all.Distinct().OrderBy(d => d.NodeId).ThenBy(d => d.Endpoint)];
    }

    // The nodes that any endpoint of a node is associated with.
    private IEnumerable<ushort> AssociatedNodeIds(ZWaveNode node) =>
        node.EndpointIndexes.Prepend((byte)0)
            .SelectMany(e => GetAssociationGroups(node.Id, e))
            .SelectMany(g => g.Destinations, (_, d) => (ushort)d.NodeId)
            .Distinct();

    /// <summary>Whether a destination can be added to a group. Fails when the group or one of the two does not exist.</summary>
    public Result<AssociationCheck> CheckAssociation(ushort nodeId, byte endpoint, int group, AssociationDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (FindGroup(nodeId, endpoint, group) is { IsFailure: true } missing) return missing.Error!;
        var source = _nodes[nodeId];
        if (NodeIds.IsLongRange(destination.NodeId)) return AssociationCheck.LongRange;
        if (source.IsLongRange && (group != 1 || destination.NodeId != Context.OwnNodeId)) return AssociationCheck.LongRange;
        if (destination.NodeId == Context.OwnNodeId) return AssociationCheck.Ok;
        if (!_nodes.TryGetValue(destination.NodeId, out var target))
            return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, $"Node {destination.NodeId} is not part of the network.");
        if (destination.Endpoint is { } e && e != 0 && !target.EndpointIndexes.Contains(e))
            return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, $"Node {destination.NodeId} has no endpoint {e}.");
        if (destination.NodeId == nodeId) return AssociationCheck.SelfAssociation;

        // Before Association 3 and Multi Channel Association 4 both must have the same highest class.
        var mustMatch = destination.Endpoint is null
            ? source.GetVersion(CommandClasses.Association, endpoint) < 3
            : source.GetVersion(CommandClasses.MultiChannelAssociation, endpoint) < 4;
        if (source.HighestSecurityClass is { } from && target.HighestSecurityClass is { } to)
        {
            if (mustMatch && from != to) return AssociationCheck.SecurityClassMismatch;
            if (!mustMatch && to != SecurityClass.None && source.HasSecurityClass(to) != true) return AssociationCheck.SecurityClassNotGranted;
        }

        if (!source.Supports(CommandClasses.AssociationGroupInformation, endpoint)
            || source.GetValue(AssociationGroupInfoCc.IssuedCommands(group, endpoint)) is not IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> { Count: > 0 } sends)
            return AssociationCheck.Ok;
        var targetEndpoint = destination.Endpoint ?? 0;
        if (sends.ContainsKey(CommandClasses.Basic) && NodeInterview.ActuatorCcs.Any(cc => target.Supports(cc, targetEndpoint))) return AssociationCheck.Ok;
        return sends.Keys.Any(cc => target.Supports(cc, targetEndpoint)) ? AssociationCheck.Ok : AssociationCheck.NoSupportedCommands;
    }

    private Result<NodeAssociationGroup> FindGroup(ushort nodeId, byte endpoint, int group)
    {
        if (!_nodes.ContainsKey(nodeId)) return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, $"Node {nodeId} is not part of the network.");
        return GetAssociationGroups(nodeId, endpoint).FirstOrDefault(g => g.Group == group) is { } found
            ? found
            : Error.NotFound(DeviceProtocolsErrors.Invalid, $"Node {nodeId} has no association group {group}.");
    }

    /// <summary>
    /// Lets a node send the commands of a group to more destinations, and gives it a route to each of them. A sleeping node
    /// is waited for. Nothing is sent when one of them is not allowed (<see cref="CheckAssociation"/>) or they do not fit.
    /// </summary>
    public async Task<Result> AddAssociationsAsync(ushort nodeId, byte endpoint, int group, IReadOnlyList<AssociationDestination> destinations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        var found = FindGroup(nodeId, endpoint, group);
        if (found.IsFailure) return found.Error!;
        var node = _nodes[nodeId];
        var added = destinations.Distinct().Except(found.Value!.Destinations).ToList();
        if (added.Count == 0) return Result.Success();
        foreach (var destination in added)
        {
            var check = CheckAssociation(nodeId, endpoint, group, destination);
            if (check.IsFailure) return check.Error!;
            if (check.Value != AssociationCheck.Ok)
                return Error.Validation(DeviceProtocolsErrors.Invalid, $"Node {nodeId} cannot be associated with node {destination.NodeId}: {Why(check.Value)}");
        }
        var max = found.Value.MaxDestinations;
        if (max > 0 && found.Value.Destinations.Count + added.Count > max)
            return Error.Conflict(DeviceProtocolsErrors.Refused, $"Group {group} of node {nodeId} takes {max} destinations and has {found.Value.Destinations.Count}.");

        var multi = node.Supports(CommandClasses.MultiChannelAssociation, endpoint) && group <= MultiChannelAssociationCc.GroupCountCached(node.GetValue, endpoint);
        if (!multi && added.Any(d => d.Endpoint is not null))
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"Group {group} of node {nodeId} cannot send to an endpoint.");

        var plainIds = added.Where(d => d.Endpoint is null).Select(d => d.NodeId).ToList();
        CommandClass set = multi
            ? new MultiChannelAssociationSet(group, nodeIds: plainIds,
                endpoints: [.. added.Where(d => d.Endpoint is not null).Select(d => new EndpointAddress(d.NodeId, d.Endpoint!.Value))])
            : new AssociationSet(group, plainIds);
        var sent = await SendAssociationAsync(set, nodeId, endpoint, cancellationToken).ConfigureAwait(false);
        if (sent.IsFailure) return sent;
        CommandClass get = multi ? new MultiChannelAssociationGet(group) : new AssociationGet(group);
        var read = await SendAssociationAsync(get, nodeId, endpoint, cancellationToken).ConfigureAwait(false);
        if (read.IsFailure) return read;
        Raise(() => AssociationsChanged?.Invoke(node), nameof(AssociationsChanged));
        var missing = added.Except(DestinationsOf(node, group, endpoint)).ToList();
        if (missing.Count > 0) return Error.Conflict(DeviceProtocolsErrors.Refused, $"Node {nodeId} did not take node {missing[0].NodeId} into group {group}.");

        // Without a route the node only reaches a destination that is in direct range. The controller is reached already.
        if (!node.IsLongRange)
        {
            foreach (var destination in added.Select(d => (ushort)d.NodeId).Where(id => id != Context.OwnNodeId).Distinct())
            {
                var route = await AssignReturnRoutesAsync(nodeId, destination, cancellationToken).ConfigureAwait(false);
                if (route.IsFailure)
                    _log.Warning($"Z-Wave: no return route from node {nodeId} to node {destination}: {route.Error!.Message}. Rebuilding the routes of node {nodeId} tries again.");
            }
        }
        return Result.Success();
    }

    /// <summary>Takes destinations out of a group. The controller stays in the lifeline: without it nothing is heard of the node.</summary>
    public async Task<Result> RemoveAssociationsAsync(ushort nodeId, byte endpoint, int group, IReadOnlyList<AssociationDestination> destinations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        var found = FindGroup(nodeId, endpoint, group);
        if (found.IsFailure) return found.Error!;
        var node = _nodes[nodeId];
        var removed = destinations.Distinct().Intersect(found.Value!.Destinations).ToList();
        if (removed.Count == 0) return Result.Success();
        if (group == 1 && removed.Any(d => d.NodeId == Context.OwnNodeId))
            return Error.Validation(DeviceProtocolsErrors.Invalid, $"The controller must stay in group 1 of node {nodeId}.");

        var plainIds = removed.Where(d => d.Endpoint is null).Select(d => d.NodeId).ToList();
        var endpoints = removed.Where(d => d.Endpoint is not null).Select(d => new EndpointAddress(d.NodeId, d.Endpoint!.Value)).ToList();
        // Both command classes: some devices do not share the list between them.
        if (plainIds.Count > 0 && node.Supports(CommandClasses.Association, endpoint) && group <= AssociationCc.GroupCountCached(node.GetValue, endpoint))
        {
            var r = await SendAssociationAsync(new AssociationRemove(group, plainIds), nodeId, endpoint, cancellationToken).ConfigureAwait(false);
            if (r.IsSuccess) r = await SendAssociationAsync(new AssociationGet(group), nodeId, endpoint, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) return r;
        }
        if (node.Supports(CommandClasses.MultiChannelAssociation, endpoint) && group <= MultiChannelAssociationCc.GroupCountCached(node.GetValue, endpoint))
        {
            var r = await SendAssociationAsync(new MultiChannelAssociationRemove(group, plainIds, endpoints), nodeId, endpoint, cancellationToken).ConfigureAwait(false);
            if (r.IsSuccess) r = await SendAssociationAsync(new MultiChannelAssociationGet(group), nodeId, endpoint, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) return r;
        }
        Raise(() => AssociationsChanged?.Invoke(node), nameof(AssociationsChanged));
        return removed.Intersect(DestinationsOf(node, group, endpoint)).Any()
            ? Error.Conflict(DeviceProtocolsErrors.Refused, $"Node {nodeId} did not remove the destinations from group {group}.")
            : Result.Success();
    }

    // zwave-js removeNodeFromAllAssociations: after a node left, so that no other node goes on sending to it (or to the next one with its ID).
    private async Task RemoveFromAssociationsAsync(ushort goneId, CancellationToken ct)
    {
        foreach (var node in _nodes.Values.Where(n => n.Id != Context.OwnNodeId && n.Id != goneId && n.InterviewStage == InterviewStage.Complete).ToList())
        {
            foreach (var endpoint in node.EndpointIndexes.Prepend((byte)0))
            {
                foreach (var group in GetAssociationGroups(node.Id, endpoint))
                {
                    var gone = group.Destinations.Where(d => d.NodeId == goneId).ToList();
                    if (gone.Count == 0) continue;
                    var r = await RemoveAssociationsAsync(node.Id, endpoint, group.Group, gone, ct).ConfigureAwait(false);
                    if (r.IsFailure) _log.Warning($"Z-Wave: node {goneId} is still in group {group.Group} of node {node.Id}: {r.Error!.Message}");
                }
            }
        }
    }

    // Each node on its own, as a sleeping one must not hold up the others.
    private void RemoveFromAssociationsInBackground(ushort goneId)
    {
        if (_cts is not { } cts) return;
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            try { await RemoveFromAssociationsAsync(goneId, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.Error($"Z-Wave: removing node {goneId} from the association groups failed", ex);
            }
        }, CancellationToken.None);
    }

    private async Task<Result> SendAssociationAsync(CommandClass command, ushort nodeId, byte endpoint, CancellationToken ct)
    {
        command.NodeId = nodeId;
        command.EndpointIndex = endpoint;
        var r = await SendCommandAsync(command, null, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    internal static string Why(AssociationCheck check) => check switch
    {
        AssociationCheck.SelfAssociation => "a device cannot control itself.",
        AssociationCheck.SecurityClassMismatch => "they were added with different security levels.",
        AssociationCheck.SecurityClassNotGranted => "it does not have the security key of the other.",
        AssociationCheck.NoSupportedCommands => "the other understands none of the commands of this group.",
        AssociationCheck.LongRange => "Long Range devices only talk to the controller.",
        _ => check.ToString(),
    };
}
