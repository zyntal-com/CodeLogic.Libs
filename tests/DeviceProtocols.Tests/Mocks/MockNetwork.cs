using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>
/// Simulated nodes behind a <see cref="FakeController"/>: SendData frames are delivered to the node, which decodes them
/// with our own CC layer and its own security managers, and answers through ApplicationCommand requests. Modelled on
/// zwave-js <c>packages/testing</c> (MockController / MockNode).
/// </summary>
internal sealed partial class MockNetwork
{
    public const ushort ControllerId = 1;
    public const uint HomeId = 0xC0FFEE01;

    private readonly Dictionary<ushort, MockNode> _nodes = [];

    public MockNetwork(FakeController controller)
    {
        Controller = controller;
        controller.OnRequest = HandleAsync;
    }

    public FakeController Controller { get; }

    /// <summary>The node that joins at the next inclusion (null: nobody presses a button).</summary>
    public MockNode? Joining { get; set; }

    /// <summary>The node that leaves at the next exclusion (null: nobody presses a button).</summary>
    public MockNode? Leaving { get; set; }

    /// <summary>Node IDs the controller removes when asked to remove a failed node.</summary>
    public HashSet<ushort> FailedNodes { get; } = [];

    public MockNode Add(MockNode node)
    {
        _nodes[node.Id] = node;
        node.Network = this;
        return node;
    }

    /// <summary>Sends a command frame from a node to the controller.</summary>
    public void SendToController(ushort from, byte[] ccBytes, byte status = 0) =>
        Controller.SendRequest(FunctionType.ApplicationCommand, [status, (byte)from, (byte)ccBytes.Length, .. ccBytes]);

    private readonly Lock _order = new();

    // The fake controller handles every frame in a task of its own; on the air one frame comes after the other.
    private Task HandleAsync(SerialMessage msg, FakeController c)
    {
        lock (_order) return HandleInOrderAsync(msg, c);
    }

    private Task HandleInOrderAsync(SerialMessage msg, FakeController c)
    {
        if (msg.Function == FunctionType.GetNodeProtocolInfo)
        {
            var id = msg.Payload.Span[0];
            if (_nodes.TryGetValue(id, out var n))
            {
                var dc = n.DeviceClass;
                c.SendResponse(FunctionType.GetNodeProtocolInfo, [.. n.Protocol.Encode(), dc.Basic, dc.Generic, dc.Specific]);
            }
            else
            {
                c.SendResponse(FunctionType.GetNodeProtocolInfo, 0, 0, 0, 0, 0, 0);
            }
            return Task.CompletedTask;
        }
        if (msg.Function == FunctionType.RequestNodeInfo)
        {
            var id = msg.Payload.Span[0];
            c.SendResponse(FunctionType.RequestNodeInfo, 0x01);
            if (_nodes.TryGetValue(id, out var n) && (!n.IsSleeping || n.Awake))
            {
                var dc = n.DeviceClass;
                byte[] info = [dc.Basic, dc.Generic, dc.Specific, .. n.Nif.Select(x => (byte)x)];
                c.SendRequest(FunctionType.ApplicationUpdateRequest, [0x84, id, (byte)info.Length, .. info]);
            }
            else
            {
                c.SendRequest(FunctionType.ApplicationUpdateRequest, [0x81, 0x00]);
            }
            return Task.CompletedTask;
        }
        if (msg.Function == FunctionType.AddNodeToNetwork)
        {
            HandleAddNode(msg.Payload.Span, c);
            return Task.CompletedTask;
        }
        if (msg.Function == FunctionType.RemoveNodeFromNetwork)
        {
            HandleRemoveNode(msg.Payload.Span, c);
            return Task.CompletedTask;
        }
        if (msg.Function == FunctionType.RemoveFailedNode)
        {
            var failed = msg.Payload.Span[0];
            var cb = msg.Payload.Span[1];
            c.SendResponse(FunctionType.RemoveFailedNode, 0x00);
            var removed = FailedNodes.Remove(failed);
            if (removed) _nodes.Remove(failed);
            c.SendRequest(FunctionType.RemoveFailedNode, cb, (byte)(removed ? 0x01 : 0x02));
            return Task.CompletedTask;
        }
        if (HandleNetworkManagement(msg, c))
        {
            return Task.CompletedTask;
        }
        if (msg.Function is FunctionType.SendDataMulticast or FunctionType.SendDataMulticastBridge)
        {
            var m = msg.Payload.Span;
            if (msg.Function == FunctionType.SendDataMulticastBridge) m = m[1..];
            var ids = m.Slice(1, m[0]).ToArray();
            m = m[(1 + ids.Length)..];
            HandleGroupFrame(msg.Function, m.Slice(1, m[0]).ToArray(), m[m[0] + 2], ids, FrameType.Multicast, (m[m[0] + 1] & 0x01) != 0, c);
            return Task.CompletedTask;
        }
        if (msg.Function != FunctionType.SendData)
        {
            return Task.CompletedTask;
        }
        var p = msg.Payload.Span;
        var nodeId = p[0];
        var len = p[1];
        var bytes = p.Slice(2, len).ToArray();
        var callbackId = p[2 + len + 1];
        if (nodeId == 0xFF)
        {
            HandleGroupFrame(FunctionType.SendData, bytes, callbackId, [.. _nodes.Keys.Select(k => (byte)k)], FrameType.Broadcast, false, c);
            return Task.CompletedTask;
        }
        c.SendResponse(FunctionType.SendData, 0x01);
        if (!_nodes.TryGetValue(nodeId, out var node) || !node.Acks || (node.IsSleeping && !node.Awake))
        {
            c.SendRequest(FunctionType.SendData, callbackId, 0x01); // NoAck
            return Task.CompletedTask;
        }
        // The host sends the next command as soon as it has the callback; the node still handles this one first.
        lock (node.Delivery)
        {
            // It has taken the command in before the host hears of it, so that a test can look at the node right after a call. Its answers come after the callback.
            var answers = node.ReceiveAndHold(bytes);
            if (node.Route is { } route) c.SendRequest(FunctionType.SendData, [callbackId, 0x00, .. route.ToTxReport()]);
            else c.SendRequest(FunctionType.SendData, callbackId, 0x00);
            if (answers.Count > 0 && node.AnswerDelay > TimeSpan.Zero) Thread.Sleep(node.AnswerDelay);
            foreach (var answer in answers) SendToController(nodeId, answer);
        }
        return Task.CompletedTask;
    }

    /// <summary>Every multicast and broadcast: how it was sent and which nodes it was for.</summary>
    public RecordedList<(FunctionType Function, FrameType Type, byte[] Nodes, byte[] Bytes)> GroupFrames { get; } = [];

    private void HandleGroupFrame(FunctionType function, byte[] bytes, byte callbackId, byte[] ids, FrameType type, bool ack, FakeController c)
    {
        lock (GroupFrames) GroupFrames.Add((function, type, ids, bytes));
        c.SendResponse(function, 0x01);
        // The controller only knows about missing nodes when it sends them copies: the ACK option, never in a broadcast.
        var missed = ack && type == FrameType.Multicast && ids.Any(i => !_nodes.TryGetValue(i, out var n) || !n.Acks);
        c.SendRequest(function, callbackId, (byte)(missed ? 0x01 : 0x00));
        foreach (var id in ids)
            if (_nodes.TryGetValue(id, out var node) && !(node.IsSleeping && !node.Awake) && !node.MissesMulticast) node.Receive(bytes, type);
    }

    private byte _addCallback;

    private void HandleAddNode(ReadOnlySpan<byte> p, FakeController c)
    {
        var mode = p[0] & 0x0F;
        var cb = p[1];
        if (mode == 0x05)
        {
            // Stop: Done for the node that just joined.
            if (cb != 0) c.SendRequest(FunctionType.AddNodeToNetwork, cb, 0x06, 0x00, 0x00);
            return;
        }
        _addCallback = cb;
        c.SendRequest(FunctionType.AddNodeToNetwork, cb, 0x01, 0x00, 0x00); // Ready
        if (Joining is not { } node) return;
        Joining = null;
        Add(node);
        var dc = node.DeviceClass;
        var info = new NodeUpdatePayload(node.Id, dc, new CommandClassList(node.Nif, [])).Encode(NodeIdType.Short);
        c.SendRequest(FunctionType.AddNodeToNetwork, _addCallback, 0x02, 0x00, 0x00); // NodeFound
        c.SendRequest(FunctionType.AddNodeToNetwork, [_addCallback, (byte)(node.Protocol.NodeType == NodeType.Controller ? 0x04 : 0x03), .. info]);
        c.SendRequest(FunctionType.AddNodeToNetwork, _addCallback, 0x05, (byte)node.Id, 0x00); // ProtocolDone
    }

    private void HandleRemoveNode(ReadOnlySpan<byte> p, FakeController c)
    {
        var mode = p[0] & 0x0F;
        var cb = p[1];
        if (mode == 0x05)
        {
            if (cb != 0) c.SendRequest(FunctionType.RemoveNodeFromNetwork, cb, 0x06, 0x00, 0x00);
            return;
        }
        c.SendRequest(FunctionType.RemoveNodeFromNetwork, cb, 0x01, 0x00, 0x00); // Ready
        if (Leaving is not { } node) return;
        Leaving = null;
        _nodes.Remove(node.Id);
        c.SendRequest(FunctionType.RemoveNodeFromNetwork, cb, 0x02, 0x00, 0x00); // NodeFound
        c.SendRequest(FunctionType.RemoveNodeFromNetwork, cb, 0x03, (byte)node.Id, 0x00); // RemovingEndNode
        c.SendRequest(FunctionType.RemoveNodeFromNetwork, cb, 0x06, (byte)node.Id, 0x00); // Done
    }
}

/// <summary>A simulated node.</summary>
internal sealed class MockNode
{
    private readonly Queue<CommandClass> _pendingS0 = new();

    public MockNode(ushort id, IReadOnlyDictionary<SecurityClass, byte[]>? keys = null, SecurityClass? granted = null)
    {
        Id = id;
        Granted = granted;
        Context = new CcContext
        {
            HomeId = MockNetwork.HomeId,
            OwnNodeId = id,
            GetSupportedVersion = (_, _, cc) => CcRegistry.ImplementedVersion(cc),
            GetHighestSecurityClass = _ => Granted,
            HasSecurityClass = (_, c) => Granted is null ? false : c == Granted,
        };
        if (keys is not null)
        {
            var m = new SecurityManager2();
            foreach (var (c, k) in keys.Where(k => SecurityClasses.IsS2(k.Key))) m.SetKey(c, k);
            Context.SecurityManager2 = m;
            if (keys.TryGetValue(SecurityClass.S0Legacy, out var s0)) Context.SecurityManagerS0 = new SecurityManagerS0(s0, id, TimeSpan.FromSeconds(10));
        }
    }

    public ushort Id { get; }
    public SecurityClass? Granted { get; set; }

    /// <summary>Sets up empty security managers for a node that joins and receives its keys during the test.</summary>
    public void PrepareForBootstrapping()
    {
        Context.SecurityManager2 ??= new SecurityManager2();
        Context.SecurityManagerS0 ??= new SecurityManagerS0(new byte[16], Id, TimeSpan.FromSeconds(10));
    }

    private readonly Queue<(CommandClass Cc, SecurityClass? Class)> _pendingS2 = new();

    /// <summary>Sends an S2 frame after a fresh nonce exchange (as a joining node does between key changes).</summary>
    public void SendS2(CommandClass cc, SecurityClass? securityClass = null)
    {
        lock (_pendingS2) _pendingS2.Enqueue((cc, securityClass));
        Context.SecurityManager2!.DeleteNonce(MockNetwork.ControllerId);
        Send(new Security2NonceGet());
    }

    /// <summary>Protocol info the controller reports (default: listening, routing, 40k).</summary>
    public NodeProtocolInfo Protocol { get; set; } = new() { IsListening = true, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true, NodeType = NodeType.EndNode };

    /// <summary>Device class (default: binary switch).</summary>
    public DeviceClass DeviceClass { get; set; } = new(0x04, 0x10, 0x01);

    /// <summary>CCs in the node information frame.</summary>
    public List<CommandClasses> Nif { get; set; } = [];

    /// <summary>Battery node that is neither listening nor FLiRS.</summary>
    public bool IsSleeping => !Protocol.IsListening && Protocol.FrequentListening == FrequentListening.No;

    /// <summary>A sleeping node accepts frames only while awake.</summary>
    public bool Awake { get; set; }

    /// <summary>Wakes the node: it sends a Wake Up Notification and stays awake until No More Information.</summary>
    public void WakeUp()
    {
        Awake = true;
        Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Management.WakeUpNotification());
    }
    public CcContext Context { get; }
    public MockNetwork Network { get; set; } = null!;

    /// <summary>The route the controller reports for frames to this node; null sends no transmit report.</summary>
    public MockRoute? Route { get; set; }

    /// <summary>Whether the node ACKs frames.</summary>
    public bool Acks { get; set; } = true;

    /// <summary>How long it takes to answer after it acknowledged a command.</summary>
    public TimeSpan AnswerDelay { get; set; }

    /// <summary>Whether the node answers anything at all.</summary>
    public bool Silent { get; set; }

    /// <summary>Answers a received (innermost) command; return the replies.</summary>
    public Func<CommandClass, IEnumerable<CommandClass>> Handler { get; set; } = _ => [];

    /// <summary>How the node answers supervised commands.</summary>
    public SupervisionStatus SupervisionAnswer { get; set; } = SupervisionStatus.Success;

    /// <summary>Whether its answer to a supervised command says that more reports follow.</summary>
    public bool MoreUpdates { get; set; }

    /// <summary>The session of the last supervised command.</summary>
    public byte LastSupervisionSession { get; private set; }

    /// <summary>Everything the node decoded (innermost commands).</summary>
    public RecordedList<CommandClass> Received { get; } = [];

    /// <summary>Held while a frame is delivered, so the node handles them one after the other.</summary>
    public Lock Delivery { get; } = new();

    /// <summary>Raw frames received.</summary>
    public RecordedList<byte[]> Frames { get; } = [];

    /// <summary>Whether the node does not hear multicasts and broadcasts.</summary>
    public bool MissesMulticast { get; set; }

    /// <summary>Commands decoded from a multicast or broadcast.</summary>
    public RecordedList<CommandClass> ReceivedInGroup { get; } = [];

    /// <summary>How often the controller sent this node the state of a multicast group.</summary>
    public int MulticastStates { get; private set; }

    public void Receive(byte[] bytes, FrameType frameType = FrameType.Singlecast)
    {
        lock (Frames) Frames.Add(bytes);
        if (Silent) return;
        var cc = CcRegistry.Parse(bytes, MockNetwork.ControllerId, Context, 0, frameType);
        if (frameType != FrameType.Singlecast)
        {
            var inGroup = cc;
            while (inGroup is IEncapsulatingCc { Encapsulated: { } next }) inGroup = next;
            if (inGroup is UnknownCommand) return; // a node says so after its follow-up
            lock (ReceivedInGroup) ReceivedInGroup.Add(inGroup);
            foreach (var reply in Handler(inGroup)) Reply(reply, 0, SecurityClass.None);
            return;
        }
        // A follow-up of a multicast this node could not decrypt.
        var outOfSync = cc is Security2MessageEncapsulation { MulticastGroupId: { } group }
            && Context.SecurityManager2!.GetPeerMpanState(MockNetwork.ControllerId, group) != MpanState.Mpan;
        if (cc is Security2MessageEncapsulation s2 && s2.Extensions.Any(e => e.Type == Security2ExtensionType.Mpan)) MulticastStates++;
        if (cc is Security2MessageEncapsulation { Encapsulated: null }) return;
        switch (cc)
        {
            case UnknownCommand { Error: Security2DecodeException e } when e.Error is Security2DecodeError.NoSpan or Security2DecodeError.CannotDecode:
                Send(new Security2NonceReport(true, false, Context.SecurityManager2!.GenerateNonce(MockNetwork.ControllerId)));
                return;
            case Security2NonceGet:
                Send(new Security2NonceReport(true, false, Context.SecurityManager2!.GenerateNonce(MockNetwork.ControllerId)));
                return;
            case Security2NonceReport:
                (CommandClass Cc, SecurityClass? Class) next;
                lock (_pendingS2)
                {
                    if (!_pendingS2.TryDequeue(out next)) return;
                }
                next.Cc.NodeId = MockNetwork.ControllerId;
                Send(new Security2MessageEncapsulation(next.Cc, next.Class));
                return;
            case SecurityNonceGet:
                Send(new SecurityNonceReport(Context.SecurityManagerS0!.GenerateNonce(MockNetwork.ControllerId)!));
                return;
            case SecurityNonceReport nr:
                // The controller's nonce for our pending S0 reply.
                if (_pendingS0.TryDequeue(out var pending)) Send(new SecurityCommandEncapsulation(pending, nr.Nonce));
                return;
        }

        // Unwrap and remember how it came, to answer the same way.
        var security = cc is Security2MessageEncapsulation ? SecurityClass.S2Unauthenticated : cc is SecurityCommandEncapsulation ? SecurityClass.S0Legacy : SecurityClass.None;
        SupervisionGet? supervision = null;
        byte endpoint = 0;
        var current = cc;
        while (current is IEncapsulatingCc { Encapsulated: { } inner })
        {
            if (current is SupervisionGet sg) LastSupervisionSession = (supervision = sg).SessionId;
            if (current is MultiChannelEncapsulation mc) endpoint = mc.Destination;
            current = inner;
        }
        lock (Received) Received.Add(current);
        if (current is CL.DeviceProtocols.Protocols.ZWave.Cc.Management.WakeUpNoMoreInformation) Awake = false;

        var replies = Handler(current).ToList();
        if (supervision is not null) replies.Add(new SupervisionReport(supervision.SessionId, SupervisionAnswer, moreUpdatesFollow: MoreUpdates));
        if (outOfSync && supervision is null) Send(new Security2NonceReport(false, true));
        foreach (var reply in replies) Reply(reply, endpoint, security, outOfSync);
    }

    /// <summary>Sends a command to the controller the way the node received its last one.</summary>
    public void Reply(CommandClass reply, byte endpoint, SecurityClass security, bool outOfSync = false)
    {
        reply.NodeId = MockNetwork.ControllerId;
        if (endpoint > 0)
        {
            var inner = reply.Serialize(Context);
            reply = new RawCommand([0x60, 0x0D, endpoint, 0x00, .. inner]);
        }
        switch (security)
        {
            case SecurityClass.S0Legacy:
                // S0 replies need the controller's nonce first.
                _pendingS0.Enqueue(reply);
                Send(new SecurityNonceGet());
                break;
            case SecurityClass.None:
                Send(reply);
                break;
            default:
                Send(new Security2MessageEncapsulation(reply, extensions: outOfSync ? [Security2Extension.Mos()] : null));
                break;
        }
    }

    public void Send(CommandClass cc)
    {
        cc.NodeId = MockNetwork.ControllerId;
        var bytes = cc.Serialize(Context);
        if (_held.Value is { } held) held.Add(bytes);
        else Network.SendToController(Id, bytes);
    }

    // Only what is sent while a command is handled is held back, not what a test sends at the same time.
    private readonly ThreadLocal<List<byte[]>?> _held = new();

    /// <summary>Handles a command, and gives back what the node answers instead of sending it.</summary>
    public IReadOnlyList<byte[]> ReceiveAndHold(byte[] bytes)
    {
        List<byte[]> held = [];
        _held.Value = held;
        try { Receive(bytes); }
        finally { _held.Value = null; }
        return held;
    }

    /// <summary>Pre-serialized command bytes.</summary>
    private sealed class RawCommand(byte[] bytes) : CommandClass
    {
        public override CommandClasses Cc => (CommandClasses)bytes[0];
        public override byte Command => bytes[1];
        public override byte[] Serialize(CcContext context) => bytes;
    }
}

/// <summary>A route a mock node reports in the transmit report of a SendData callback.</summary>
/// <param name="Repeaters">Repeater node IDs (at most four).</param>
/// <param name="AckRssi">The acknowledgement's signal strength at the controller.</param>
/// <param name="RepeaterRssi">The signal strength at each repeater.</param>
/// <param name="Speed">The route speed byte (1 = 9.6k, 2 = 40k, 3 = 100k).</param>
/// <param name="TxTicks">The transmit time in 10 ms ticks.</param>
public sealed record MockRoute(byte[] Repeaters, sbyte AckRssi, sbyte[]? RepeaterRssi = null, byte Speed = 2, ushort TxTicks = 3)
{
    /// <summary>The 17-byte transmit report the serial API sends after the status byte.</summary>
    public byte[] ToTxReport()
    {
        var b = new byte[17];
        b[0] = (byte)(TxTicks >> 8);
        b[1] = (byte)TxTicks;
        b[2] = (byte)Repeaters.Length;
        b[3] = (byte)AckRssi;
        for (var i = 0; i < Math.Min(4, RepeaterRssi?.Length ?? 0); i++) b[4 + i] = (byte)RepeaterRssi![i];
        b[9] = 0; // transmit channel
        b[10] = 3; // LWR
        for (var i = 0; i < Math.Min(4, Repeaters.Length); i++) b[11 + i] = Repeaters[i];
        b[15] = Speed;
        b[16] = 1;
        return b;
    }
}
