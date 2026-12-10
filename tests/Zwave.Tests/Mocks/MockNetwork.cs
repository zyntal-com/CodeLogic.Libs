using CL.Zwave.Cc;
using CL.Zwave.Cc.Encapsulation;
using CL.Zwave.Core;
using CL.Zwave.Security;
using CL.Zwave.Serial;

namespace Zwave.Tests.Mocks;

/// <summary>
/// Simulated nodes behind a <see cref="FakeController"/>: SendData frames are delivered to the node, which decodes them
/// with our own CC layer and its own security managers, and answers through ApplicationCommand requests. Modelled on
/// zwave-js <c>packages/testing</c> (MockController / MockNode).
/// </summary>
internal sealed class MockNetwork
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

    public MockNode Add(MockNode node)
    {
        _nodes[node.Id] = node;
        node.Network = this;
        return node;
    }

    /// <summary>Sends a command frame from a node to the controller.</summary>
    public void SendToController(ushort from, byte[] ccBytes, byte status = 0) =>
        Controller.SendRequest(FunctionType.ApplicationCommand, [status, (byte)from, (byte)ccBytes.Length, .. ccBytes]);

    private Task HandleAsync(SerialMessage msg, FakeController c)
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
        if (msg.Function != FunctionType.SendData)
        {
            return Task.CompletedTask;
        }
        var p = msg.Payload.Span;
        var nodeId = p[0];
        var len = p[1];
        var bytes = p.Slice(2, len).ToArray();
        var callbackId = p[2 + len + 1];
        c.SendResponse(FunctionType.SendData, 0x01);
        if (!_nodes.TryGetValue(nodeId, out var node) || !node.Acks || (node.IsSleeping && !node.Awake))
        {
            c.SendRequest(FunctionType.SendData, callbackId, 0x01); // NoAck
            return Task.CompletedTask;
        }
        c.SendRequest(FunctionType.SendData, callbackId, 0x00);
        node.Receive(bytes);
        return Task.CompletedTask;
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
            GetHighestSecurityClass = _ => granted,
            HasSecurityClass = (_, c) => granted is null ? false : c == granted,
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
    public SecurityClass? Granted { get; }

    /// <summary>Protocol info the controller reports (default: listening, routing, 40k).</summary>
    public NodeProtocolInfo Protocol { get; set; } = new() { IsListening = true, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };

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
        Send(new CL.Zwave.Cc.Management.WakeUpNotification());
    }
    public CcContext Context { get; }
    public MockNetwork Network { get; set; } = null!;

    /// <summary>Whether the node ACKs frames.</summary>
    public bool Acks { get; set; } = true;

    /// <summary>Whether the node answers anything at all.</summary>
    public bool Silent { get; set; }

    /// <summary>Answers a received (innermost) command; return the replies.</summary>
    public Func<CommandClass, IEnumerable<CommandClass>> Handler { get; set; } = _ => [];

    /// <summary>Everything the node decoded (innermost commands).</summary>
    public List<CommandClass> Received { get; } = [];

    /// <summary>Raw frames received.</summary>
    public List<byte[]> Frames { get; } = [];

    public void Receive(byte[] bytes)
    {
        lock (Frames) Frames.Add(bytes);
        if (Silent) return;
        var cc = CcRegistry.Parse(bytes, MockNetwork.ControllerId, Context);
        switch (cc)
        {
            case UnknownCommand { Error: Security2DecodeException e } when e.Error is Security2DecodeError.NoSpan or Security2DecodeError.CannotDecode:
                Send(new Security2NonceReport(true, false, Context.SecurityManager2!.GenerateNonce(MockNetwork.ControllerId)));
                return;
            case Security2NonceGet:
                Send(new Security2NonceReport(true, false, Context.SecurityManager2!.GenerateNonce(MockNetwork.ControllerId)));
                return;
            case Security2NonceReport:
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
            if (current is SupervisionGet sg) supervision = sg;
            if (current is MultiChannelEncapsulation mc) endpoint = mc.Destination;
            current = inner;
        }
        lock (Received) Received.Add(current);
        if (current is CL.Zwave.Cc.Management.WakeUpNoMoreInformation) Awake = false;

        var replies = Handler(current).ToList();
        if (supervision is not null) replies.Add(new SupervisionReport(supervision.SessionId, SupervisionStatus.Success));
        foreach (var reply in replies) Reply(reply, endpoint, security);
    }

    /// <summary>Sends a command to the controller the way the node received its last one.</summary>
    public void Reply(CommandClass reply, byte endpoint, SecurityClass security)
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
                Send(new Security2MessageEncapsulation(reply));
                break;
        }
    }

    public void Send(CommandClass cc)
    {
        cc.NodeId = MockNetwork.ControllerId;
        Network.SendToController(Id, cc.Serialize(Context));
    }

    /// <summary>Pre-serialized command bytes.</summary>
    private sealed class RawCommand(byte[] bytes) : CommandClass
    {
        public override CommandClasses Cc => (CommandClasses)bytes[0];
        public override byte Command => bytes[1];
        public override byte[] Serialize(CcContext context) => bytes;
    }
}
