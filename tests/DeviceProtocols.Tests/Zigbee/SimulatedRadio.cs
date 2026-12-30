using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Zigbee;

/// <summary>A stick with devices around it. They answer with the bytes that a real device would send.</summary>
internal sealed class SimulatedRadio() : ZigbeeAdapter(new NoTransport(), CodeLogic.Core.Logging.NullLogger.Instance)
{
    public static readonly IeeeAddress Address = new(0x00124B0000000001);
    private readonly ConcurrentDictionary<ushort, SimulatedZigbeeDevice> _devices = new();
    private bool _running;

    public StoredNetwork? Holds { get; set; }
    public byte[] Key { get; set; } = new byte[16];
    public IeeeAddress Self { get; init; } = Address;
    public List<ApsRequest> Sent { get; } = [];
    public List<ZdoMessage> SentZdo { get; } = [];
    public List<byte> Permits { get; } = [];
    public List<(IeeeAddress, byte[])> JoinKeys { get; } = [];
    public CoordinatorBackup? Formed { get; private set; }
    public int Resumed { get; private set; }

    public override string Kind => AdapterKinds.Ember;
    public override int MaxConcurrent => 8;
    public override bool IsRunning => _running;

    public override Task<Result<AdapterInfo>> OpenAsync(CancellationToken cancellationToken) => Task.FromResult<Result<AdapterInfo>>(Info);
    public AdapterInfo Info => new(Self, "Simulated 1.0", Holds);

    public override Task<Result> ResumeAsync(CancellationToken cancellationToken) { Resumed++; _running = true; return Task.FromResult(Result.Success()); }

    public override Task<Result> FormAsync(CoordinatorBackup network, CancellationToken cancellationToken)
    {
        Formed = network;
        Holds = new(network.PanId, network.ExtendedPanId, network.Channel, network.UpdateId);
        Key = network.NetworkKey;
        _running = true;
        return Task.FromResult(Result.Success());
    }

    public override Task<Result<CoordinatorBackup>> BackupAsync(IReadOnlyCollection<IeeeAddress> devices, CancellationToken cancellationToken) => Task.FromResult<Result<CoordinatorBackup>>(new CoordinatorBackup
    {
        Coordinator = Self, PanId = Holds!.PanId, ExtendedPanId = Holds.ExtendedPanId, Channel = Holds.Channel, UpdateId = Holds.UpdateId, NetworkKey = Key, FrameCounter = 1234,
        Devices = [.. _devices.Values.Where(d => devices.Contains(d.Address)).Select(d => new BackupDevice(d.Address) { NetworkAddress = d.Node })],
    });

    public Action? OnPermit { get; set; }

    public override Task<Result> PermitJoinAsync(byte seconds, CancellationToken cancellationToken)
    {
        lock (Permits) Permits.Add(seconds);
        if (seconds > 0) OnPermit?.Invoke();
        return Task.FromResult(Result.Success());
    }
    public override Task<Result> AddJoinKeyAsync(IeeeAddress device, byte[] key, CancellationToken cancellationToken) { JoinKeys.Add((device, key)); return Task.FromResult(Result.Success()); }
    public override Task<Result> SetTransmitPowerAsync(sbyte dBm, CancellationToken cancellationToken) => Task.FromResult(Result.Success());

    public override Task<Result> SendAsync(ApsRequest request, CancellationToken cancellationToken)
    {
        lock (Sent) Sent.Add(request);
        if (request.Delivery != Delivery.Device) return Task.FromResult(Result.Success());
        if (!_devices.TryGetValue(request.Destination, out var d) || !d.CanHear) return Task.FromResult<Result>(Error.Unavailable(DeviceProtocolsErrors.Unreachable, "It does not confirm."));
        Deliver(() => d.Receive(request));
        return Task.FromResult(Result.Success());
    }

    public override Task<Result> SendZdoAsync(ZdoMessage request, CancellationToken cancellationToken)
    {
        lock (SentZdo) SentZdo.Add(request);
        if (request.Node >= ZigbeeIds.FirstBroadcast)
        {
            if (request.ClusterId == ZdoClusters.NetworkUpdate && Holds is { } h) { var r = new ZigbeeReader(request.Data); var mask = r.ReadUInt32(); r.Skip(1); Holds = h with { Channel = ZigbeeIds.Channels(mask)[0], UpdateId = r.ReadByte() }; }
            return Task.FromResult(Result.Success());
        }
        if (!_devices.TryGetValue(request.Node, out var d) || !d.CanHear) return Task.FromResult<Result>(Error.Unavailable(DeviceProtocolsErrors.Unreachable, "It does not confirm."));
        Deliver(() => d.ReceiveZdo(request));
        return Task.FromResult(Result.Success());
    }

    private Task _air = Task.CompletedTask;

    // Later and from another thread, as from a port, but in the order it was sent: one message cannot overtake another on the air.
    private void Deliver(Action receive)
    {
        lock (Sent) _air = _air.ContinueWith(_ => receive(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    public override ValueTask DisposeAsync() { _running = false; return ValueTask.CompletedTask; }

    // ── What happens around it ──────────────────────────────────────────────

    public SimulatedZigbeeDevice Put(SimulatedZigbeeDevice device) { device.Radio = this; _devices[device.Node] = device; return device; }
    public void Join(SimulatedZigbeeDevice device) { Put(device); OnJoined(device.Address, device.Node); }
    public void Leave(SimulatedZigbeeDevice device) { _devices.TryRemove(device.Node, out _); OnLeft(device.Address, device.Node); }
    public void Pull(string why = "it was unplugged") { _running = false; OnLost(why); }
    // One after the other, as a real stick does.
    private readonly Lock _telling = new();
    public void Tell(ApsMessage message) { lock (_telling) OnMessage(message); }
    public void Tell(ZdoMessage message) { lock (_telling) OnZdo(message); }

    private sealed class NoTransport : IByteTransport
    {
        public string Name => "simulated";
        public bool IsOpen => true;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => Task.FromResult(Result.Success());
        public Task CloseAsync() => Task.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    }
}

/// <summary>An attribute of a simulated device.</summary>
internal sealed record SimulatedValue(ZclType Type, object? Value, bool IsReadOnly = false);

/// <summary>A device: its endpoints, and the values in them.</summary>
internal sealed class SimulatedZigbeeDevice(ulong address, ushort node, NodeKind kind, ushort manufacturerCode = 0x1234)
{
    public IeeeAddress Address { get; } = new(address);
    public ushort Node { get; set; } = node;
    public NodeKind Kind { get; } = kind;
    public bool CanHear { get; set; } = true;
    public bool Answers { get; set; } = true;
    public SimulatedRadio Radio { get; set; } = null!;
    public List<SimpleDescriptor> Endpoints { get; } = [];
    public ConcurrentDictionary<(byte, ushort, ushort), SimulatedValue> Values { get; } = new();
    public List<(byte Endpoint, ushort Cluster, ZclFrame Frame)> Received { get; } = [];
    public List<(byte Endpoint, ushort Cluster)> Bound { get; } = [];
    public List<(byte Endpoint, ushort Cluster, ushort Id)> Reports { get; } = [];
    public Func<byte, ushort, ZclFrame, bool>? OnCommand { get; set; }
    private int _sequence = 100;

    public SimulatedZigbeeDevice Endpoint(byte id, ushort deviceId, ushort[] inputs, ushort[]? outputs = null) { Endpoints.Add(new(id, 0x0104, deviceId, inputs, outputs ?? [])); return this; }
    public SimulatedZigbeeDevice Has(byte endpoint, ushort cluster, ushort id, ZclType type, object? value, bool isReadOnly = false) { Values[(endpoint, cluster, id)] = new(type, value, isReadOnly); return this; }
    public SimulatedZigbeeDevice Named(string manufacturer, string model, byte power = 1) => Has(1, 0, 4, ZclType.String, manufacturer).Has(1, 0, 5, ZclType.String, model).Has(1, 0, 7, ZclType.Enum8, (long)power).Has(1, 0, 0, ZclType.UInt8, 3L);
    public object? this[byte endpoint, ushort cluster, ushort id] => Values.GetValueOrDefault((endpoint, cluster, id))?.Value;

    public void Send(byte endpoint, ushort cluster, ZclFrame frame, byte quality = 180, ushort? group = null) =>
        Radio.Tell(new ApsMessage(Node, cluster, frame.ToArray()) { SourceEndpoint = endpoint, DestinationEndpoint = 1, LinkQuality = quality, GroupId = group });

    public byte NextSequence() => (byte)Interlocked.Increment(ref _sequence);

    /// <summary>Changes a value, and reports it.</summary>
    public void Report(byte endpoint, ushort cluster, ushort id, object? value, ushort? manufacturer = null)
    {
        var v = Values[(endpoint, cluster, id)] = Values[(endpoint, cluster, id)] with { Value = value };
        Send(endpoint, cluster, new ZclFrame(new(true, (byte)ZclGeneral.ReportAttributes, NextSequence()) { FromServer = true, NoDefaultResponse = true, Manufacturer = manufacturer }, ZclPayloads.Write([new(id, v.Type, value)])));
    }

    /// <summary>Sends a command as a remote does.</summary>
    public void Press(byte endpoint, ushort cluster, byte command, byte[]? payload = null, ushort? manufacturer = null, byte? sequence = null) =>
        Send(endpoint, cluster, new ZclFrame(new(false, command, sequence ?? NextSequence()) { Manufacturer = manufacturer }, payload ?? []));

    public void ReceiveZdo(ZdoMessage m)
    {
        if (!Answers) return;
        var w = new ZigbeeWriter().Byte(0);
        switch (m.ClusterId)
        {
            case ZdoClusters.IeeeAddress: w.Ieee(Address).UInt16(Node); break;
            case ZdoClusters.NodeDescriptor: w.UInt16(Node).Byte((byte)Kind).Byte(0x40).Byte(Kind == NodeKind.Router ? (byte)0x8E : (byte)0x80).UInt16(manufacturerCode).Byte(82).UInt16(82).UInt16(0).UInt16(82).Byte(0); break;
            case ZdoClusters.ActiveEndpoints: w.UInt16(Node).Byte((byte)Endpoints.Count).Bytes([.. Endpoints.Select(e => e.Endpoint)]); break;
            case ZdoClusters.SimpleDescriptor:
                var e = Endpoints.Single(e => e.Endpoint == m.Data[2]);
                w.UInt16(Node).Byte((byte)(8 + 2 * (e.InputClusters.Count + e.OutputClusters.Count))).Byte(e.Endpoint).UInt16(e.ProfileId).UInt16(e.DeviceId).Byte(1).Byte((byte)e.InputClusters.Count).UInt16List(e.InputClusters).Byte((byte)e.OutputClusters.Count).UInt16List(e.OutputClusters);
                break;
            case ZdoClusters.Bind: lock (Bound) Bound.Add((m.Data[8], (ushort)(m.Data[9] | m.Data[10] << 8))); break;
            case ZdoClusters.Leave: Radio.Tell(new ZdoMessage(Node, ZdoClusters.Leave | ZdoClusters.Response, [0])); return;
        }
        Radio.Tell(new ZdoMessage(Node, (ushort)(m.ClusterId | ZdoClusters.Response), w.ToArray()));
    }

    public void Receive(ApsRequest r)
    {
        var frame = ZclFrame.Read(r.Data)!;
        lock (Received) Received.Add((r.DestinationEndpoint, r.ClusterId, frame));
        if (!Answers) return;
        var (endpoint, cluster) = (r.DestinationEndpoint, r.ClusterId);
        void General(ZclGeneral command, byte[] payload) => Send(endpoint, cluster, new ZclFrame(new(true, (byte)command, frame.Header.Sequence) { FromServer = true, NoDefaultResponse = true, Manufacturer = frame.Header.Manufacturer }, payload));
        var reader = new ZigbeeReader(frame.Payload);
        if (frame.Header.IsGeneral)
        {
            switch ((ZclGeneral)frame.Header.Command)
            {
                case ZclGeneral.ReadAttributes:
                    List<AttributeRecord> all = [];
                    while (reader.HasMore) { var id = reader.ReadUInt16(); all.Add(Values.TryGetValue((endpoint, cluster, id), out var v) ? new(id, v.Type, v.Value) : new(id, ZclType.None, null, ZclStatus.UnsupportedAttribute)); }
                    General(ZclGeneral.ReadAttributesResponse, ZclPayloads.ReadResponse(all));
                    return;
                case ZclGeneral.WriteAttributes:
                    var failed = new ZigbeeWriter();
                    while (reader.HasMore)
                    {
                        var id = reader.ReadUInt16();
                        var value = ZclCodec.Read(reader, (ZclType)reader.ReadByte());
                        if (!Values.TryGetValue((endpoint, cluster, id), out var old)) failed.Byte((byte)ZclStatus.UnsupportedAttribute).UInt16(id);
                        else if (old.IsReadOnly) failed.Byte((byte)ZclStatus.ReadOnly).UInt16(id);
                        else Values[(endpoint, cluster, id)] = old with { Value = value };
                    }
                    General(ZclGeneral.WriteAttributesResponse, failed.Length == 0 ? [0] : failed.ToArray());
                    return;
                case ZclGeneral.ConfigureReporting:
                    var refused = new ZigbeeWriter();
                    while (reader.HasMore)
                    {
                        reader.Skip(1);
                        var (id, type) = (reader.ReadUInt16(), (ZclType)reader.ReadByte());
                        reader.Skip(4);
                        if (ZclTypes.IsAnalog(type)) ZclCodec.Read(reader, type);
                        if (Values.ContainsKey((endpoint, cluster, id))) lock (Reports) Reports.Add((endpoint, cluster, id));
                        else refused.Byte((byte)ZclStatus.UnsupportedAttribute).Byte(0).UInt16(id);
                    }
                    General(ZclGeneral.ConfigureReportingResponse, refused.Length == 0 ? [0] : refused.ToArray());
                    return;
                default: return;
            }
        }
        if (OnCommand?.Invoke(endpoint, cluster, frame) == true) return;
        if (cluster == 6 && frame.Header.Command <= 1 && Values.TryGetValue((endpoint, 6, 0), out var on)) Values[(endpoint, 6, 0)] = on with { Value = frame.Header.Command == 1 };
        if (cluster == 0x0500 && frame.Header.Command == 0) Values[(endpoint, 0x0500, 0)] = new(ZclType.Enum8, 1L);
        if (!frame.Header.NoDefaultResponse) General(ZclGeneral.DefaultResponse, ZclPayloads.DefaultResponse(frame.Header.Command, ZclStatus.Success));
    }
}
