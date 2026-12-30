using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Transport;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Sending to several nodes at once (zwave-js VirtualNode.ts, VirtualEndpoint.ts, MultiCCAPIWrapper.ts and
// secureMessageGeneratorS2Multicast in MessageGenerators.ts).
public sealed partial class ZWaveDriver
{
    // The multicast group each node was last followed up for, and the groups a node says it cannot decrypt.
    private readonly ConcurrentDictionary<ushort, byte> _lastFollowUp = new();
    private readonly ConcurrentDictionary<(ushort Node, byte Group), byte> _multicastOutOfSync = new();

    /// <summary>One node of a group with the command built for it.</summary>
    private sealed class GroupTarget(ZWaveNode node)
    {
        public ZWaveNode Node => node;
        public CommandClass? Command { get; set; }
        public GroupSendStatus Status { get; set; } = GroupSendStatus.Failed;
        public Error? Error { get; set; }

        /// <summary>Whether it was part of a multicast or broadcast, not addressed alone.</summary>
        public bool Grouped { get; set; }

        public void Set(GroupSendStatus status, Error? error = null)
        {
            Status = status;
            Error = error;
        }
    }

    /// <summary>Several nodes to control together.</summary>
    /// <param name="nodeIds">Nodes of the network, without the controller itself.</param>
    public Result<VirtualNode> GetMulticastGroup(IEnumerable<ushort> nodeIds)
    {
        List<ZWaveNode> nodes = [];
        foreach (var id in nodeIds.Distinct())
        {
            if (id == Context.OwnNodeId) continue;
            if (!_nodes.TryGetValue(id, out var node)) return Error.NotFound(DeviceProtocolsErrors.Invalid, $"Node {id} is not in the network.");
            nodes.Add(node);
        }
        return nodes.Count == 0
            ? Error.Validation(DeviceProtocolsErrors.Invalid, "A group needs at least one node besides the controller.")
            : new VirtualNode(nodes, everyNode: false);
    }

    /// <summary>All nodes of the network, to control together.</summary>
    /// <param name="longRange">Null for every node; true for only the Long Range nodes, false for only the others.</param>
    public VirtualNode GetBroadcastGroup(bool? longRange = null) =>
        new(_nodes.Values.Where(n => n.Id != Context.OwnNodeId && (longRange is null || n.IsLongRange == longRange)), everyNode: true);

    /// <summary>
    /// Sets a value on every node of a group that has it. Nodes that cannot be reached by one frame together (other
    /// security, other parameter size, Long Range) get their own frames.
    /// </summary>
    /// <param name="group">The nodes.</param>
    /// <param name="id">The value, e.g. the target value of Binary Switch; Basic reaches all kinds of devices.</param>
    /// <param name="value">The new value.</param>
    /// <param name="options">Options, e.g. the transition duration.</param>
    /// <param name="cancellationToken">Stops sending.</param>
    /// <returns>What happened per node. A failure when it could not be sent to any node.</returns>
    public async Task<Result<GroupSendResult>> SetGroupValueAsync(VirtualNode group, ValueId id, object? value, ValueSetOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (group.Nodes.All(n => n.DefinitionOf(id.CommandClass)?.SetValue is null)) return Error.Validation(DeviceProtocolsErrors.Invalid, $"{id.CommandClass} has no writeable values.");
        var targets = group.Nodes.Select(n => new GroupTarget(n)).ToList();
        // Devices can have their own definition of the class.
        CommandClass? Build(ZWaveNode node) => node.DefinitionOf(id.CommandClass)?.SetValue?.Invoke(id, value, (options ?? ValueSetOptions.None) with { StoredValues = node.Values });

        var sent = await SendToTargetsAsync(group, targets, id.CommandClass, id.Endpoint, Build,
            new SendCommandOptions { UseSupervision = true }, cancellationToken).ConfigureAwait(false);
        foreach (var t in targets.Where(t => t.Command is not null))
        {
            var definition = t.Node.DefinitionOf(id.CommandClass)!;
            switch (t.Status)
            {
                case GroupSendStatus.Confirmed or GroupSendStatus.Sent:
                    AfterSet(t.Node, definition, t.Command!, id, value, t.Status == GroupSendStatus.Confirmed, options, t.Grouped ? group : null);
                    break;
                case GroupSendStatus.Working:
                    // The node reports where it is when it gets there.
                    StoreValue(t.Node, new ValueUpdate(id, value), ValueSource.Set);
                    break;
                case GroupSendStatus.Failed when t.Error?.Code == ZWaveErrors.SupervisionFailed && definition.CurrentValueFor?.Invoke(id) is { } unknown:
                    ScheduleVerification(t.Node, unknown, null, TimeSpan.Zero);
                    break;
            }
        }
        return sent;
    }

    /// <summary>Sends a command to every node of a group that supports its command class. Commands that ask for a report are refused.</summary>
    /// <param name="group">The nodes.</param>
    /// <param name="create">Creates the command for a node (called once per node); null leaves the node out.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="options">Options.</param>
    /// <param name="cancellationToken">Stops sending.</param>
    /// <returns>What happened per node. A failure when it could not be sent to any node.</returns>
    public Task<Result<GroupSendResult>> SendToGroupAsync(VirtualNode group, Func<ZWaveNode, CommandClass?> create, byte endpoint = 0,
        SendCommandOptions? options = null, CancellationToken cancellationToken = default) =>
        SendToTargetsAsync(group, [.. group.Nodes.Select(n => new GroupTarget(n))], null, endpoint, create,
            options ?? new SendCommandOptions { UseSupervision = true }, cancellationToken);

    private async Task<Result<GroupSendResult>> SendToTargetsAsync(VirtualNode group, List<GroupTarget> targets, CommandClasses? commandClass, byte endpoint,
        Func<ZWaveNode, CommandClass?> build, SendCommandOptions options, CancellationToken ct)
    {
        List<GroupTarget> ready = [];
        foreach (var t in targets)
        {
            try
            {
                if (commandClass is { } known && !CanReceive(t.Node, known, endpoint))
                {
                    t.Set(GroupSendStatus.NotSupported);
                    continue;
                }
                var command = build(t.Node);
                if (command is null)
                {
                    t.Set(GroupSendStatus.NotSupported, Error.Validation(DeviceProtocolsErrors.Invalid, $"Node {t.Node.Id} cannot take this value."));
                    continue;
                }
                if (command.ExpectsReport) return Error.Validation(DeviceProtocolsErrors.Invalid, $"{command.GetType().Name} asks for a report; a group cannot answer.");
                if (!VirtualNode.CanBeGrouped(command.Cc)) return Error.Validation(DeviceProtocolsErrors.Invalid, $"{command.Cc} works with one node at a time.");
                if (!CanReceive(t.Node, command.Cc, endpoint))
                {
                    t.Set(GroupSendStatus.NotSupported);
                    continue;
                }
                command.NodeId = t.Node.Id;
                command.EndpointIndex = endpoint;
                t.Command = command;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidCastException or FormatException or OverflowException)
            {
                t.Set(GroupSendStatus.NotSupported, Error.Validation(DeviceProtocolsErrors.Invalid, $"Invalid value for node {t.Node.Id}: {ex.Message}"));
                continue;
            }
            if (t.Node.IsSleeping && t.Node.Status != NodeStatus.Awake)
            {
                t.Set(GroupSendStatus.Asleep, Error.Unavailable(DeviceProtocolsErrors.Timeout, $"Node {t.Node.Id} sleeps."));
                t.Command = null;
                continue;
            }
            ready.Add(t);
        }

        foreach (var t in ready) BeginActivity(t.Node);
        try
        {
            // One frame can only reach nodes with the same security that expect the same bytes.
            var parts = ready.GroupBy(t => (t.Node.IsLongRange, Class: ChooseGroupClass(t.Node, t.Command!)))
                .SelectMany(byClass => SplitByBytes([.. byClass]).Select(p => (byClass.Key.IsLongRange, byClass.Key.Class, p.Targets, p.Payload, p.Context)))
                .ToList();
            foreach (var part in parts)
            {
                ct.ThrowIfCancellationRequested();
                // A broadcast is heard by every node, so it must be the only frame for this kind of node.
                var broadcast = group.IsBroadcast && parts.Count(p => p.IsLongRange == part.IsLongRange) == 1;
                var destination = !broadcast ? (ushort?)null : part.IsLongRange ? NodeIds.BroadcastLongRange : NodeIds.Broadcast;
                // zwave-js has no multicast for Long Range nodes either (its node bit mask ends at 232).
                var together = part.Payload is not null && part.Targets.Count > 1 && part.Class is { } c && (c == SecurityClass.None || c.IsS2())
                    && (!part.IsLongRange || broadcast);
                if (!together || !await MulticastAsync(part.Targets, part.Payload!, part.Context!, part.Class!.Value, destination, options, ct).ConfigureAwait(false))
                    await SendOneByOneAsync(part.Targets, options, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Sending to the group was cancelled.");
        }
        finally
        {
            foreach (var t in ready) EndActivity(t.Node);
        }

        var result = new GroupSendResult([.. targets.Select(t => new GroupNodeResult(t.Node.Id, t.Status, t.Error))]);
        if (result.Nodes.Any(n => n.Status is GroupSendStatus.Confirmed or GroupSendStatus.Working or GroupSendStatus.Sent)) return result;
        return targets.Select(t => t.Error).FirstOrDefault(e => e is not null)
            ?? Error.Validation(DeviceProtocolsErrors.NotSupported, "No node of the group supports this command class.");
    }

    // Basic is understood by every device, although it is not listed as supported.
    private static bool CanReceive(ZWaveNode node, CommandClasses cc, byte endpoint) =>
        cc == CommandClasses.Basic ? endpoint == 0 || node.EndpointIndexes.Contains(endpoint) : node.Supports(cc, endpoint);

    /// <summary>
    /// The class to encrypt with. Unlike a frame to one node, a multicast to S2 nodes is always encrypted; null when the
    /// node must be addressed alone.
    /// </summary>
    private SecurityClass? ChooseGroupClass(ZWaveNode node, CommandClass command)
    {
        var highest = node.HighestSecurityClass;
        if (highest is { } c && c.IsS2() && Context.SecurityManager2For(node.Id)?.HasKeysFor(c) == true) return c;
        return highest == SecurityClass.None && ChooseSecurityClass(node, command) == SecurityClass.None ? SecurityClass.None : null;
    }

    /// <summary>
    /// Puts nodes together that get the same bytes. The commands are written with the lowest version of the group, which
    /// all of them understand.
    /// </summary>
    private List<(List<GroupTarget> Targets, CommandClass? Payload, CcContext? Context)> SplitByBytes(List<GroupTarget> targets)
    {
        if (targets.Count == 1) return [(targets, null, null)];
        var context = new CcContext
        {
            HomeId = Context.HomeId,
            OwnNodeId = Context.OwnNodeId,
            NodeIdType = Context.NodeIdType,
            SecurityManager2 = Context.SecurityManager2,
            SecurityManagerLongRange = Context.SecurityManagerLongRange,
            SecurityManagerS0 = Context.SecurityManagerS0,
            GetHighestSecurityClass = Context.GetHighestSecurityClass,
            HasSecurityClass = Context.HasSecurityClass,
            GetDefinition = Context.GetDefinition,
            GetSupportedVersion = (_, endpoint, cc) => targets.Select(t => t.Node.GetVersion(cc, endpoint)).Where(v => v > 0).DefaultIfEmpty((byte)0).Min(),
        };
        var parts = new List<(List<GroupTarget>, CommandClass?, CcContext?)>();
        foreach (var part in targets.GroupBy(t => Encode(t, context)))
        {
            if (part.Key is null) parts.AddRange(part.Select(t => (new List<GroupTarget> { t }, (CommandClass?)null, (CcContext?)null)));
            else parts.Add(([.. part], WithEndpoint(part.First()), context));
        }
        return parts;
    }

    private static string? Encode(GroupTarget target, CcContext context)
    {
        try { return Convert.ToHexString(WithEndpoint(target).Serialize(context)); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException) { return null; } // the single frame says why
    }

    private static CommandClass WithEndpoint(GroupTarget target)
    {
        var command = target.Command!;
        if (command.EndpointIndex == 0) return command;
        CommandClass wrapped = target.Node.GetVersion(CommandClasses.MultiChannel) == 1
            ? new MultiChannelEncapsulationV1(command, command.EndpointIndex)
            : new MultiChannelEncapsulation(command, command.EndpointIndex);
        wrapped.NodeId = target.Node.Id;
        return wrapped;
    }

    private async Task SendOneByOneAsync(List<GroupTarget> targets, SendCommandOptions options, CancellationToken ct)
    {
        // Each waits for its own turn, so nodes that take their time do not hold up the others.
        await Task.WhenAll(targets.Select(async t =>
            Apply(t, await SendCommandAsync(t.Command!, options, ct).ConfigureAwait(false)))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    private static void Apply(GroupTarget target, Result<CommandClass?> result)
    {
        if (result.IsFailure) target.Set(GroupSendStatus.Failed, result.Error);
        else if (result.Value is SupervisionReport { Status: SupervisionStatus.Working }) target.Set(GroupSendStatus.Working);
        else if (result.Value is SupervisionReport) target.Set(GroupSendStatus.Confirmed);
        else if (result.Value is Cc.Management.ApplicationRejectedRequest or Cc.Management.ApplicationBusy)
            target.Set(GroupSendStatus.Failed, Error.Conflict(DeviceProtocolsErrors.NotSupported, $"Node {target.Node.Id} did not accept the command."));
        else target.Set(GroupSendStatus.Sent);
    }

    /// <summary>
    /// Sends one frame to several nodes. With S2, every node then gets the command again in a frame of its own: that tells
    /// whether it arrived and keeps the nodes able to decrypt the next multicast. Nodes ignore the second one when they
    /// have done the first.
    /// </summary>
    /// <returns>False when nothing was sent because one frame cannot carry it.</returns>
    private async Task<bool> MulticastAsync(List<GroupTarget> targets, CommandClass payload, CcContext context, SecurityClass securityClass,
        ushort? broadcast, SendCommandOptions options, CancellationToken ct)
    {
        var bridge = !Host.Context.Supports(FunctionType.SendDataMulticast);
        if (broadcast is null && bridge && !Host.Context.Supports(FunctionType.SendDataMulticastBridge)) return false;

        ushort[] ids = [.. targets.Select(t => t.Node.Id)];
        using var slot = await _gate.AcquireAsync(options.Priority, ct).ConfigureAwait(false);
        var secure = securityClass != SecurityClass.None;
        var manager = secure ? Context.SecurityManager2For(ids[0]) : null;
        byte groupId = 0;
        var frame = payload;
        if (manager is not null)
        {
            groupId = manager.CreateMulticastGroup(ids, securityClass);
            // Nodes that said after their last follow-up that they lost track.
            foreach (var t in targets) await SyncMulticastAsync(t.Node, manager, groupId, securityClass, options, ct).ConfigureAwait(false);
            frame = new Security2MessageEncapsulation(payload, securityClass, [Security2Extension.Mgrp(groupId)])
            {
                FrameType = broadcast is null ? Serial.Api.Application.FrameType.Multicast : Serial.Api.Application.FrameType.Broadcast,
            };
        }
        frame.NodeId = ids[0];

        byte[] bytes;
        try
        {
            bytes = frame.Serialize(context);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        {
            _log.Debug($"Z-Wave: {payload.GetType().Name} cannot be sent as a multicast: {ex.Message}");
            return false;
        }
        // With the ACK option the controller sends copies to every node after the multicast. That makes a plain multicast
        // reliable, but S2 nodes take a copy for the follow-up and cannot decrypt it; they get real follow-ups from here.
        var transmit = manager is null ? options.TransmitOptions : options.TransmitOptions & ~(TransmitOptions.Ack | TransmitOptions.AutoRoute | TransmitOptions.Explore);
        if (Fit(bytes.Length, ids[0], transmit, multicast: broadcast is null) is not { } fitting) return false; // there is no Transport Service for groups
        transmit = fitting;

        TraceCommand(TraceDirection.Out, payload);
        SendDataRequestBase request = broadcast is { } everyone ? new SendDataRequest(everyone, bytes, transmit)
            : bridge ? new SendDataMulticastBridgeRequest(Context.OwnNodeId, ids, bytes, transmit)
            : new SendDataMulticastRequest(ids, bytes, transmit);
        var sent = await Host.SendAsync(request, ct).ConfigureAwait(false);
        if (sent.IsFailure)
        {
            if (sent.Error!.Code == DeviceProtocolsErrors.Cancelled) throw new OperationCanceledException(ct);
            _log.Debug($"Z-Wave: the multicast to nodes {string.Join(", ", ids)} failed: {sent.Error.Message}");
            // Some node did not acknowledge, but not which one: ask each of them.
            if (manager is null) return false;
        }
        foreach (var t in targets)
        {
            t.Grouped = true;
            if (sent.IsSuccess) t.Set(GroupSendStatus.Sent);
            else t.Set(GroupSendStatus.Failed, sent.Error);
        }
        if (manager is null) return true;

        // A follow-up moves the nodes' multicast state one step on, too. Doing it now means that a node that gets the
        // state after its follow-up has the one of the next multicast.
        manager.TryIncrementMpan(groupId);
        foreach (var t in targets)
        {
            var followUp = options with
            {
                SecurityClass = securityClass,
                MulticastGroupId = groupId,
                MaxSendAttempts = t.Node.Status == NodeStatus.Dead ? 1 : options.MaxSendAttempts,
            };
            Apply(t, await SendCoreAsync(t.Command!, followUp, ct).ConfigureAwait(false));
            ct.ThrowIfCancellationRequested();
            await SyncMulticastAsync(t.Node, manager, groupId, securityClass, options, ct).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>
    /// The transmit options with which a frame fits, or null when it is too long (zwave-js <c>getMaxPayloadLength</c>). An
    /// explorer frame carries the least, so exploring is given up first.
    /// </summary>
    private TransmitOptions? Fit(int length, ushort nodeId, TransmitOptions options, bool multicast)
    {
        if (NodeIds.IsLongRange(nodeId) && Identity?.MaxLongRangePayloadSize is { } longRange) return length <= longRange ? options : null;
        var max = Identity?.MaxPayloadSize ?? 46;
        if (multicast) max -= NodeIds.NodeMaskBytes; // the frame carries a bit mask of the nodes
        int Limit(TransmitOptions o) => multicast && !o.HasFlag(TransmitOptions.Ack) ? max + 8
            : o.HasFlag(TransmitOptions.Explore) ? max : o.HasFlag(TransmitOptions.AutoRoute) ? max + 2 : max + 8;
        if (length <= Limit(options)) return options;
        options &= ~TransmitOptions.Explore;
        return length <= Limit(options) ? options : null;
    }

    /// <summary>Remembers that a node cannot decrypt the group of its last follow-up: a MOS flag in its answer.</summary>
    private void NoteMulticastSync(ZWaveNode node, CommandClass received)
    {
        if (received is Security2NonceReport { Mos: true } or Security2MessageEncapsulation { HasMosExtension: true }
            && _lastFollowUp.TryGetValue(node.Id, out var last))
            _multicastOutOfSync[(node.Id, last)] = 0;
    }

    /// <summary>Sends the group's multicast state to a node that asked for it.</summary>
    private async Task SyncMulticastAsync(ZWaveNode node, SecurityManager2 manager, byte groupId, SecurityClass securityClass, SendCommandOptions options, CancellationToken ct)
    {
        if (!_multicastOutOfSync.TryRemove((node.Id, groupId), out _) || manager.GetInnerMpanState(groupId) is not { } state) return;
        // One attempt, and not through the explorer: some nodes do not accept it otherwise.
        var once = options with { TransmitOptions = TransmitOptions.Ack | TransmitOptions.AutoRoute, MaxSendAttempts = 1 };
        var ready = manager.GetSpanState(node.Id) is SpanState.None or SpanState.LocalEi
            ? await RequestS2NonceAsync(node, once, ct).ConfigureAwait(false)
            : Result.Success();
        if (ready.IsSuccess)
            ready = await SendFrameAsync(node, new Security2MessageEncapsulation(null, securityClass, [Security2Extension.Mpan(groupId, state)]), once, ct).ConfigureAwait(false);
        if (ready.IsFailure) _multicastOutOfSync[(node.Id, groupId)] = 0; // again before the next multicast
    }
}
