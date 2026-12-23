using System.Collections.Concurrent;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Core;

namespace CL.Domotics.Protocols.ZWave.Nodes;

/// <summary>What a node (endpoint) says about one CC.</summary>
/// <param name="IsSupported">Supported.</param>
/// <param name="IsControlled">Controlled.</param>
/// <param name="Secure">Supported only securely (from Security Commands Supported).</param>
/// <param name="Version">Version from the Version CC (0 = not known yet).</param>
public sealed record CcSupport(bool IsSupported, bool IsControlled = false, bool Secure = false, byte Version = 0);

/// <summary>A node in the network: protocol info, supported CCs per endpoint, granted security classes, values.</summary>
/// <remarks>The state zwave-js keeps in <c>Node</c>/<c>Endpoint</c> and the value DB; ported as plain data here.</remarks>
public sealed class ZWaveNode(ushort id)
{
    private readonly ConcurrentDictionary<(byte Endpoint, CommandClasses Cc), CcSupport> _ccs = new();
    private readonly ConcurrentDictionary<SecurityClass, bool> _securityClasses = new();
    private readonly ConcurrentDictionary<ValueId, object?> _values = new();
    private readonly ConcurrentDictionary<ValueId, ValueMetadata> _metadata = new();
    private readonly ConcurrentDictionary<ValueId, ValueState> _states = new();

    /// <summary>Node ID.</summary>
    public ushort Id => id;

    /// <summary>Whether this is a Long Range node.</summary>
    public bool IsLongRange => NodeIds.IsLongRange(id);

    /// <summary>Protocol info from the controller.</summary>
    public NodeProtocolInfo? Protocol { get; set; }

    /// <summary>
    /// What knows this device: the handler from <c>ZWaveDriverOptions.Devices</c> or <c>CatalogDevices</c> for its manufacturer
    /// and product IDs, attached once Manufacturer Specific is known, else the one from <c>DefaultDevice</c>, or null.
    /// </summary>
    public Devices.DeviceHandler? Device { get; internal set; }

    /// <summary>The device handler as <typeparamref name="T"/>, or null when the node has another or none.</summary>
    public T? GetDevice<T>() where T : Devices.DeviceHandler => Device as T;

    /// <summary>How a command class works on this node: its device's own definition, else the standard one, or null.</summary>
    public CcDefinition? DefinitionOf(CommandClasses cc) => Device?.DefinitionFor(cc) ?? CcRegistry.Get(cc);

    /// <summary>What the user calls the device, or null.</summary>
    public string? CustomName { get; internal set; }

    /// <summary>The number of the object of the home it was put in (<see cref="Devices.Device.Object"/>), or null.</summary>
    public int? ObjectId { get; internal set; }

    /// <summary>What the user calls its endpoints, e.g. the outlets of a power strip.</summary>
    public IReadOnlyDictionary<byte, string> EndpointNames { get; internal set; } = new Dictionary<byte, string>();

    /// <summary>The device class whose settings were read already, so that a new one gets them once.</summary>
    internal string? SettingsReadFor { get; set; }

    /// <summary>Device class.</summary>
    public DeviceClass? DeviceClass { get; set; }

    /// <summary>Alive, dead, asleep or awake.</summary>
    public NodeStatus Status { get; set; } = NodeStatus.Unknown;

    /// <summary>How far the interview got.</summary>
    public InterviewStage InterviewStage { get; set; } = InterviewStage.None;

    /// <summary>Whether the interview finished: the node is ready to use.</summary>
    public bool IsReady => InterviewStage == InterviewStage.Complete;

    /// <summary>
    /// Whether the node sleeps (battery powered, neither listening nor FLiRS): commands wait for its Wake Up
    /// Notification.
    /// </summary>
    public bool IsSleeping => Protocol is { IsListening: false, FrequentListening: FrequentListening.No };

    /// <summary>When a frame last came from this node or a command to it was acknowledged; null when not seen in this run.</summary>
    public DateTimeOffset? LastSeen { get; internal set; }

    /// <summary>Marks every stored value as not confirmed (used when the node stops answering).</summary>
    internal void MarkValuesUnconfirmed()
    {
        foreach (var (id, s) in _states) if (s.Confirmed) _states[id] = s with { Confirmed = false };
    }

    /// <summary>True while an interview or command waits for this sleeping node's next Wake Up Notification.</summary>
    public bool WaitingForWakeUp { get; internal set; }

    /// <summary>Do not send the node back to sleep when its queue runs empty (zwave-js <c>keepAwake</c>).</summary>
    public bool KeepAwake { get; set; }

    /// <summary>Manufacturer, product type and product ID (from Manufacturer Specific), when known.</summary>
    public (ushort Manufacturer, ushort ProductType, ushort ProductId)? ProductIds { get; set; }

    /// <summary>Whether the node is always listening (or FLiRS): it can be reached at any time.</summary>
    public bool CanBeReached => Protocol is null || Protocol.IsListening || Protocol.FrequentListening != FrequentListening.No;

    /// <summary>All CC entries (endpoint, CC).</summary>
    public IReadOnlyDictionary<(byte Endpoint, CommandClasses Cc), CcSupport> CommandClasses => _ccs;

    /// <summary>Endpoint indexes besides the root.</summary>
    public IReadOnlyList<byte> EndpointIndexes => [.. _ccs.Keys.Select(k => k.Endpoint).Where(e => e > 0).Distinct().Order()];

    /// <summary>Adds or updates a CC.</summary>
    public void SetCc(CommandClasses cc, CcSupport support, byte endpoint = 0) => _ccs[(endpoint, cc)] = support;

    /// <summary>Updates a CC entry with a function.</summary>
    public void UpdateCc(CommandClasses cc, Func<CcSupport, CcSupport> update, byte endpoint = 0) =>
        _ccs.AddOrUpdate((endpoint, cc), _ => update(new CcSupport(false)), (_, old) => update(old));

    /// <summary>Removes a CC.</summary>
    public void RemoveCc(CommandClasses cc, byte endpoint = 0) => _ccs.TryRemove((endpoint, cc), out _);

    /// <summary>The CC entry, or null.</summary>
    public CcSupport? GetCc(CommandClasses cc, byte endpoint = 0) => _ccs.GetValueOrDefault((endpoint, cc));

    /// <summary>Whether the endpoint supports the CC.</summary>
    public bool Supports(CommandClasses cc, byte endpoint = 0) => GetCc(cc, endpoint)?.IsSupported == true;

    /// <summary>Supported CCs of an endpoint.</summary>
    public IReadOnlyList<CommandClasses> SupportedCcs(byte endpoint = 0) =>
        [.. _ccs.Where(kv => kv.Key.Endpoint == endpoint && kv.Value.IsSupported).Select(kv => kv.Key.Cc)];

    /// <summary>The CC version (0 = unknown). Endpoints fall back to the root's version, as in zwave-js.</summary>
    public byte GetVersion(CommandClasses cc, byte endpoint = 0)
    {
        var v = GetCc(cc, endpoint)?.Version ?? 0;
        return v == 0 && endpoint != 0 ? GetCc(cc)?.Version ?? 0 : v;
    }

    /// <summary>Whether the CC must be sent securely on this endpoint.</summary>
    public bool IsSecure(CommandClasses cc, byte endpoint = 0) => GetCc(cc, endpoint)?.Secure == true;

    // ── Security classes ────────────────────────────────────────────────────

    /// <summary>Whether a class is granted: true, false, or null when not known.</summary>
    public bool? HasSecurityClass(SecurityClass securityClass) => _securityClasses.TryGetValue(securityClass, out var v) ? v : null;

    /// <summary>Records whether a class is granted.</summary>
    public void SetSecurityClass(SecurityClass securityClass, bool granted) => _securityClasses[securityClass] = granted;

    /// <summary>Forgets whether a class is granted (back to not known).</summary>
    public void ForgetSecurityClass(SecurityClass securityClass) => _securityClasses.TryRemove(securityClass, out _);

    /// <summary>
    /// The highest granted class; <see cref="SecurityClass.None"/> when every class is known not to be granted, null when
    /// not known yet.
    /// </summary>
    public SecurityClass? HighestSecurityClass
    {
        get
        {
            foreach (var c in SecurityClasses.Order)
            {
                if (HasSecurityClass(c) == true) return c;
            }
            return SecurityClasses.Order.All(c => HasSecurityClass(c) == false) ? SecurityClass.None : null;
        }
    }

    /// <summary>Whether the node uses S2 or S0.</summary>
    public bool UsesSecurity => HighestSecurityClass is { } c && c != SecurityClass.None;

    // ── Mesh ────────────────────────────────────────────────────────────────

    private NodeStatistics _statistics = NodeStatistics.Empty;

    /// <summary>What the controller has learned about reaching this node: counters, signal strength and routes.</summary>
    public NodeStatistics Statistics => Volatile.Read(ref _statistics);

    internal void UpdateStatistics(Func<NodeStatistics, NodeStatistics> update)
    {
        NodeStatistics current, next;
        do
        {
            current = Volatile.Read(ref _statistics);
            next = update(current);
        }
        while (Interlocked.CompareExchange(ref _statistics, next, current) != current);
    }

    /// <summary>The neighbours the controller has stored for this node, or null until they were read.</summary>
    public IReadOnlyList<ushort>? Neighbors { get; internal set; }

    /// <summary>When <see cref="Neighbors"/> was read; null when it was not.</summary>
    public DateTimeOffset? NeighborsUpdatedAt { get; internal set; }

    /// <summary>Why the node is thought to have moved, or null. Cleared when its routes are rebuilt.</summary>
    public MoveSuspicion? MoveSuspicion { get; internal set; }

    /// <summary>
    /// When we last changed the node's neighbours or routes ourselves (a neighbour update or route rebuild). Route and
    /// neighbour changes shortly after are what we caused, not a sign that the node was moved.
    /// </summary>
    public DateTimeOffset? RoutesChangedByUsAt { get; internal set; }

    // ── Values ──────────────────────────────────────────────────────────────

    /// <summary>All stored values.</summary>
    public IReadOnlyDictionary<ValueId, object?> Values => _values;

    /// <summary>All stored metadata.</summary>
    public IReadOnlyDictionary<ValueId, ValueMetadata> Metadata => _metadata;

    /// <summary>When each stored value was last set, where it came from and whether it is confirmed.</summary>
    public IReadOnlyDictionary<ValueId, ValueState> States => _states;

    /// <summary>The state of a stored value, or null when the value is not stored.</summary>
    public ValueState? GetState(ValueId id) => _states.TryGetValue(id, out var s) ? s : null;

    /// <summary>A stored value.</summary>
    public object? GetValue(ValueId id) => _values.GetValueOrDefault(id);

    /// <summary>Whether a value is stored.</summary>
    public bool HasValue(ValueId id) => _values.ContainsKey(id);

    /// <summary>Stores a value reported just now; returns the previous one.</summary>
    public object? SetValue(ValueId id, object? value) => SetValue(id, value, ValueState.From(ValueSource.Report, DateTimeOffset.UtcNow));

    /// <summary>Stores a value with its state; returns the previous value.</summary>
    public object? SetValue(ValueId id, object? value, ValueState state)
    {
        object? previous = null;
        _values.AddOrUpdate(id, value, (_, old) =>
        {
            previous = old;
            return value;
        });
        _states[id] = state;
        return previous;
    }

    /// <summary>Removes a value and its metadata.</summary>
    public void RemoveValue(ValueId id)
    {
        _values.TryRemove(id, out _);
        _metadata.TryRemove(id, out _);
        _states.TryRemove(id, out _);
    }

    /// <summary>Metadata of a value, or null.</summary>
    public ValueMetadata? GetMetadata(ValueId id) => _metadata.GetValueOrDefault(id);

    /// <summary>Stores metadata.</summary>
    public void SetMetadata(ValueId id, ValueMetadata metadata) => _metadata[id] = metadata;

    /// <inheritdoc/>
    public override string ToString() => $"node {id}";
}

/// <summary>Interview progress (zwave-js <c>InterviewStage</c>, without the device-config stage).</summary>
public enum InterviewStage
{
    /// <summary>Not started.</summary>
    None,
    /// <summary>Protocol info queried.</summary>
    ProtocolInfo,
    /// <summary>Node information frame received.</summary>
    NodeInfo,
    /// <summary>All CCs interviewed.</summary>
    CommandClasses,
    /// <summary>Done.</summary>
    Complete,
}

/// <summary>Node status.</summary>
public enum NodeStatus
{
    /// <summary>Not known yet.</summary>
    Unknown,
    /// <summary>Listening node that answers.</summary>
    Alive,
    /// <summary>Listening node that stopped answering.</summary>
    Dead,
    /// <summary>Sleeping node, asleep.</summary>
    Asleep,
    /// <summary>Sleeping node, awake.</summary>
    Awake,
}
