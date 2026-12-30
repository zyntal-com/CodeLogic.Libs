using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Nodes that another controller adds or removes. As the network's SIS we secure them on its behalf (zwave-js
// ProxyInclusionMachine.ts, Controller.ts handleInclusionControllerCCInitiate... and proxyBootstrap).
public sealed partial class ZWaveDriver
{
    // The other controller has 10 s to ask us to secure the node it added; then it is interviewed as it is.
    private static readonly TimeSpan InitiateTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProxyS0Timeout = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<ushort, CancellationTokenSource> _addedByOthers = new();

    /// <summary>Another controller added a node.</summary>
    private void OnNodeAddedByOther(ApplicationUpdateNodeInfo update)
    {
        var id = update.Node.NodeId;
        // Also sent for nodes we have already, and while we add a node ourselves.
        if (id == 0 || _nodes.ContainsKey(id) || _networkLock.CurrentCount == 0 || _cts is not { } cts) return;
        var node = GetOrAddNode(id);
        NodeInterview.ApplyNodeInfo(node, update.Node);
        _log.Info($"Z-Wave: node {id} was added by another controller");
        var wait = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        _addedByOthers[id] = wait;
        var token = wait.Token;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(InitiateTimeout, Host.Time, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (!_addedByOthers.TryRemove(new KeyValuePair<ushort, CancellationTokenSource>(id, wait))) return;
            Raise(() => NodeAdded?.Invoke(new InclusionResult(node, false, null)), nameof(NodeAdded));
            await InterviewInBackgroundAsync(id).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    /// <summary>Another controller removed a node.</summary>
    private void OnNodeRemovedByOther(ushort nodeId)
    {
        if (_networkLock.CurrentCount == 0 || nodeId == Context.OwnNodeId || !_nodes.ContainsKey(nodeId)) return;
        if (_addedByOthers.TryRemove(nodeId, out var wait)) wait.Cancel();
        _log.Info($"Z-Wave: node {nodeId} was removed by another controller");
        ForgetNode(nodeId);
        RemoveFromAssociationsInBackground(nodeId);
    }

    /// <summary>Another controller asks us to secure a node it added or replaced.</summary>
    private SupervisionStatus HandleInclusionInitiate(ZWaveNode sender, InclusionControllerInitiate initiate)
    {
        if (initiate.Step is not (InclusionControllerStep.ProxyInclusion or InclusionControllerStep.ProxyInclusionReplace)) return SupervisionStatus.NoSupport;

        SupervisionStatus Reject(string reason)
        {
            _log.Warning($"Z-Wave: ignoring the inclusion request of node {sender.Id} for node {initiate.IncludedNodeId}: {reason}");
            return SupervisionStatus.Fail;
        }

        if (sender.Protocol?.NodeType != NodeType.Controller || sender.Id == Context.OwnNodeId) return Reject("it is not another controller");
        // Only accepted with the sender's highest class: this also proves the sender, whose node ID can be forged.
        if (sender.HighestSecurityClass is not { } granted || (initiate.SecurityClass ?? SecurityClass.None) != granted)
            return Reject("it did not come with the sender's highest security class");
        ushort id = initiate.IncludedNodeId;
        if (id is < 1 or > AssociationCc.MaxNodeId || id == Context.OwnNodeId || id == sender.Id) return Reject("the node ID is not valid");
        var replace = initiate.Step == InclusionControllerStep.ProxyInclusionReplace;
        if (!replace && _nodes.ContainsKey(id) && !_addedByOthers.ContainsKey(id)) return Reject("the node is part of the network already");
        if (_cts is not { } cts || !_networkLock.Wait(0)) return Reject("another network operation is running");

        if (_addedByOthers.TryRemove(id, out var wait)) wait.Cancel();
        _ = Task.Run(() => RunProxyInclusionAsync(sender, id, initiate.Step, cts.Token), CancellationToken.None);
        return SupervisionStatus.Success;
    }

    // Holds the network lock, taken by the caller.
    private async Task RunProxyInclusionAsync(ZWaveNode sender, ushort id, InclusionControllerStep step, CancellationToken ct)
    {
        try
        {
            ZWaveNode node;
            try
            {
                if (step == InclusionControllerStep.ProxyInclusionReplace && _nodes.ContainsKey(id)) ForgetNode(id);
                node = GetOrAddNode(id);
                _log.Info($"Z-Wave: securing node {id} for the controller with node ID {sender.Id}");
                var nif = await Host.SendAsync(new RequestNodeInfoRequest(id), ct).ConfigureAwait(false);
                if (nif.IsSuccess && nif.Value is ApplicationUpdateNodeInfo info) NodeInterview.ApplyNodeInfo(node, info.Node);
                SetStatus(node, NodeStatus.Alive); // a sleeping node is marked as such by its interview

                var failure = await ProxyBootstrapAsync(sender, node, ct).ConfigureAwait(false);
                Raise(() => NodeAdded?.Invoke(new InclusionResult(node, failure is not null, failure)), nameof(NodeAdded));
            }
            finally
            {
                _networkLock.Release();
            }

            var interview = await InterviewNodeAsync(id, ct).ConfigureAwait(false);
            if (interview.IsFailure)
            {
                _log.Warning($"Z-Wave: interview of new node {id} failed: {interview.Error!.Message}");
                return;
            }
            await SendCommandAsync(new InclusionControllerComplete(step, InclusionControllerStatus.Ok) { NodeId = sender.Id }, null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Z-Wave: securing node {id} for node {sender.Id} failed", ex);
        }
    }

    private async Task<SecurityBootstrapFailure?> ProxyBootstrapAsync(ZWaveNode sender, ZWaveNode node, CancellationToken ct)
    {
        if (node.Supports(CommandClasses.Security2) || !node.Supports(CommandClasses.Security) || !RequiresSecurity(node.DeviceClass))
            return (await BootstrapSecurityAsync(node, new InclusionOptions(), isController: false, null, ct).ConfigureAwait(false)).Failure;

        // S0 is left to the controller that added the node.
        using var done = Arm((c, _) => c.NodeId == sender.Id && c is InclusionControllerComplete { Step: InclusionControllerStep.S0Inclusion });
        var asked = await SendCommandAsync(new InclusionControllerInitiate((byte)node.Id, InclusionControllerStep.S0Inclusion) { NodeId = sender.Id }, null, ct)
            .ConfigureAwait(false);
        var answer = asked.IsFailure ? asked : await done.WaitAsync(ProxyS0Timeout, ct).ConfigureAwait(false);
        var ok = answer.IsSuccess && answer.Value is InclusionControllerComplete { Status: InclusionControllerStatus.Ok };
        foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, ok && c == SecurityClass.S0Legacy);
        return ok ? null : answer.IsFailure ? SecurityBootstrapFailure.Timeout : SecurityBootstrapFailure.Unknown;
    }
}
