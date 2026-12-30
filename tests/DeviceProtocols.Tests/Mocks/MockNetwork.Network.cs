using CL.DeviceProtocols.Protocols.ZWave.Serial;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>
/// Network maintenance functions of the mock controller: neighbor updates, routing info, return and priority routes,
/// SUC, failed-node checks and replacement, hard reset and learn mode. Node IDs are 8 bits wide.
/// </summary>
internal sealed partial class MockNetwork
{
    /// <summary>Neighbors per node, as GetRoutingInfo reports them.</summary>
    public Dictionary<ushort, ushort[]> Neighbors { get; } = [];

    /// <summary>Every route command (function and payload) the controller received.</summary>
    public RecordedList<(FunctionType Function, byte[] Payload)> RouteRequests { get; } = [];

    /// <summary>Priority routes the controller holds (set with SetPriorityRoute).</summary>
    public Dictionary<ushort, (byte[] Repeaters, byte Speed)> PriorityRoutes { get; } = [];

    /// <summary>The node that joins when the controller replaces a failed node (null: nobody presses a button).</summary>
    public MockNode? Replacement { get; set; }

    /// <summary>The node ID this controller gets when it joins another network in learn mode (null: nobody includes it).</summary>
    public ushort? JoinAs { get; set; }

    /// <summary>How many hard resets the controller did.</summary>
    public int HardResets { get; private set; }

    private bool Reachable(ushort id) => _nodes.TryGetValue(id, out var n) && n.Acks && (!n.IsSleeping || n.Awake);

    private bool HandleNetworkManagement(SerialMessage msg, FakeController c)
    {
        var p = msg.Payload.Span;
        switch (msg.Function)
        {
            case FunctionType.RequestNodeNeighborUpdate:
            {
                var cb = p[1];
                if (Reachable(p[0]))
                {
                    c.SendRequest(FunctionType.RequestNodeNeighborUpdate, cb, 0x21); // UpdateStarted
                    c.SendRequest(FunctionType.RequestNodeNeighborUpdate, cb, 0x22); // UpdateDone
                }
                else
                {
                    c.SendRequest(FunctionType.RequestNodeNeighborUpdate, cb, 0x23); // UpdateFailed
                }
                return true;
            }
            case FunctionType.GetRoutingInfo:
            {
                var mask = new byte[29];
                foreach (var n in Neighbors.GetValueOrDefault(p[0], [])) mask[(n - 1) / 8] |= (byte)(1 << ((n - 1) % 8));
                c.SendResponse(FunctionType.GetRoutingInfo, mask);
                return true;
            }
            case FunctionType.AssignReturnRoute or FunctionType.DeleteReturnRoute or FunctionType.AssignSucReturnRoute
                or FunctionType.DeleteSucReturnRoute or FunctionType.AssignPriorityReturnRoute or FunctionType.AssignPrioritySucReturnRoute:
            {
                lock (RouteRequests) RouteRequests.Add((msg.Function, p.ToArray()));
                c.SendResponse(msg.Function, 0x01);
                c.SendRequest(msg.Function, p[^1], (byte)(Reachable(p[0]) ? 0x00 : 0x01)); // Ok / NoAck
                return true;
            }
            case FunctionType.SetPriorityRoute:
            {
                if (p.Length > 1) PriorityRoutes[p[0]] = (p.Slice(1, 4).ToArray(), p[5]);
                else PriorityRoutes.Remove(p[0]);
                c.SendResponse(FunctionType.SetPriorityRoute, p[0], 0x01);
                return true;
            }
            case FunctionType.GetPriorityRoute:
            {
                if (PriorityRoutes.TryGetValue(p[0], out var route)) c.SendResponse(FunctionType.GetPriorityRoute, [p[0], 0x10, .. route.Repeaters, route.Speed]);
                else c.SendResponse(FunctionType.GetPriorityRoute, p[0], 0x00);
                return true;
            }
            case FunctionType.SetSucNodeId:
            {
                c.SendResponse(FunctionType.SetSucNodeId, 0x01);
                if (p[0] != ControllerId) c.SendRequest(FunctionType.SetSucNodeId, p[4], (byte)(Reachable(p[0]) ? 0x05 : 0x06));
                return true;
            }
            case FunctionType.GetControllerId:
                c.SendResponse(FunctionType.GetControllerId, 0xC0, 0xFF, 0xEE, 0x01, (byte)(JoinAs ?? ControllerId));
                return true;
            case FunctionType.IsFailedNode:
                c.SendResponse(FunctionType.IsFailedNode, (byte)(FailedNodes.Contains(p[0]) ? 0x01 : 0x00));
                return true;
            case FunctionType.HardReset:
                HardResets++;
                _nodes.Clear();
                FailedNodes.Clear();
                c.SendRequest(FunctionType.HardReset, p[0]);
                return true;
            case FunctionType.SetLearnMode:
            {
                var intent = p[0];
                var cb = p[1];
                c.SendResponse(FunctionType.SetLearnMode, 0x01);
                if (intent == 0x00)
                {
                    // The legacy stop: real firmware answers with a "failed" callback.
                    c.SendRequest(FunctionType.SetLearnMode, cb, 0x07, 0x00, 0x00);
                }
                else if (intent == 0x81 && JoinAs is { } id)
                {
                    c.SendRequest(FunctionType.SetLearnMode, cb, 0x01, 0xEF, 0x00); // Started
                    c.SendRequest(FunctionType.SetLearnMode, cb, 0x06, (byte)id, 0x00); // Completed
                }
                return true;
            }
            case FunctionType.ReplaceFailedNode:
            {
                var failed = p[0];
                var cb = p[1];
                if (!FailedNodes.Contains(failed))
                {
                    c.SendResponse(FunctionType.ReplaceFailedNode, 0x08); // NodeNotFound
                    return true;
                }
                c.SendResponse(FunctionType.ReplaceFailedNode, 0x00);
                c.SendRequest(FunctionType.ReplaceFailedNode, cb, 0x03); // FailedNodeReplace
                if (Replacement is not { } node) return true;
                Replacement = null;
                FailedNodes.Remove(failed);
                Add(node);
                c.SendRequest(FunctionType.ReplaceFailedNode, cb, 0x04); // FailedNodeReplaceDone
                return true;
            }
            default:
                return false;
        }
    }
}
