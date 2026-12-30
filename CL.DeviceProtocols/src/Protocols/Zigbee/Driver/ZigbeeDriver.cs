using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Driver;

/// <summary>What can be set for a <see cref="ZigbeeDriver"/>.</summary>
public sealed record ZigbeeDriverOptions
{
    /// <summary>How long to wait for the answer of a device.</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long something for a sleeping device waits until that is heard. Most of them are heard at least once in an hour.</summary>
    public TimeSpan SleepTimeout { get; init; } = TimeSpan.FromHours(24);

    /// <summary>What manufacturers do in ways of their own.</summary>
    public IReadOnlyList<ZigbeeManufacturer> Manufacturers { get; init; } = [];

    /// <summary>The clock; another one in tests.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>What multiplies the pauses while a device is read; less in tests.</summary>
    public double PauseFactor { get; init; } = 1;
}

/// <summary>How a request is sent.</summary>
public sealed record ZigbeeSendOptions
{
    /// <summary>The usual way.</summary>
    public static ZigbeeSendOptions Default { get; } = new();

    /// <summary>Not kept for a device that sleeps: it is tried once, now.</summary>
    public static ZigbeeSendOptions Now { get; } = new() { OnlyNow = true };

    /// <summary>The number of the manufacturer whose own command or value it is, or null.</summary>
    public ushort? Manufacturer { get; init; }

    /// <summary>Whether it is tried only once, now, instead of waiting until a sleeping device wakes up.</summary>
    public bool OnlyNow { get; init; }

    /// <summary>Whether nothing comes back: neither an answer nor a status. Some devices never send one.</summary>
    public bool NoAnswer { get; init; }

    /// <summary>Whether it is sent as the side that has the cluster.</summary>
    public bool FromServer { get; init; }

    /// <summary>The sequence number of the request that this answers, or null.</summary>
    public byte? Sequence { get; init; }

    /// <summary>How long to wait for the answer, or null for the usual time.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The profile, or null for the usual one.</summary>
    public ushort? ProfileId { get; init; }

    /// <summary>
    /// What it is about. Of several commands about the same thing that wait for a sleeping device, only the last one is sent. Null for the usual rule: one command of
    /// a cluster takes the place of another one.
    /// </summary>
    public string? Replaces { get; init; }
}

/// <summary>A command that a device sent.</summary>
/// <param name="Node">The device.</param>
/// <param name="Endpoint">Its endpoint.</param>
/// <param name="Cluster">The cluster.</param>
/// <param name="Header">The beginning of the frame.</param>
/// <param name="Command">The command, or null when nobody knows it.</param>
/// <param name="Values">What it had with it, by name.</param>
/// <param name="Payload">The bytes after the header.</param>
public sealed record ZigbeeCommand(ZigbeeNode Node, byte Endpoint, ushort Cluster, ZclHeader Header, ZclCommand? Command, IReadOnlyDictionary<string, object?> Values, byte[] Payload)
{
    /// <summary>The group that it was sent to, or null.</summary>
    public ushort? GroupId { get; init; }

    /// <summary>A number that it had with it, or null.</summary>
    /// <param name="name">Its name.</param>
    public long? Number(string name) => Values.GetValueOrDefault(name) switch { long n => n, bool b => b ? 1 : 0, _ => null };
}

/// <summary>Some values of a device were reported, read or set.</summary>
/// <param name="Node">The device.</param>
/// <param name="Values">The values that are new or were confirmed.</param>
/// <param name="ByDevice">Whether the device told them; false when they were set from here.</param>
public sealed record ZigbeeValues(ZigbeeNode Node, IReadOnlyList<(ValueKey Key, object? Before, object? Now)> Values, bool ByDevice);

/// <summary>
/// The Zigbee driver: it knows the devices of a network, asks and tells them things, and keeps what is for a sleeping one until that wakes up. It works with every
/// <see cref="ZigbeeAdapter"/>.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>controller/controller.ts</c>, <c>controller/model/device.ts</c>, <c>endpoint.ts</c> and <c>helpers/requestQueue.ts</c>.</remarks>
public sealed partial class ZigbeeDriver : IAsyncDisposable
{
    private readonly ZigbeeAdapter _adapter;
    private readonly ZigbeeDriverOptions _options;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<IeeeAddress, ZigbeeNode> _nodes = new();
    private readonly ConcurrentDictionary<ushort, IeeeAddress> _byShort = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _radio;
    private readonly ConcurrentDictionary<IeeeAddress, SemaphoreSlim> _turns = new();
    private readonly List<Waiter> _waiters = [];
    private int _sequence;

    /// <summary>Creates the driver of an adapter that is running already. It takes the adapter over.</summary>
    /// <param name="adapter">The stick.</param>
    /// <param name="info">What it is.</param>
    /// <param name="log">The log.</param>
    /// <param name="options">Options, or null.</param>
    public ZigbeeDriver(ZigbeeAdapter adapter, AdapterInfo info, ILogger log, ZigbeeDriverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(info);
        (_adapter, Info, _log, _options) = (adapter, info, log, options ?? new());
        _radio = new SemaphoreSlim(Math.Max(1, adapter.MaxConcurrent));
        adapter.ManufacturerCodeFor = device => _options.Manufacturers.Select(m => m.CoordinatorCodeFor(device)).FirstOrDefault(c => c is not null);
        adapter.MessageReceived += OnMessage;
        adapter.ZdoReceived += OnZdo;
        adapter.DeviceJoined += OnJoined;
        adapter.DeviceLeft += OnLeft;
        adapter.Lost += OnLost;
    }

    /// <summary>What the stick is.</summary>
    public AdapterInfo Info { get; }

    /// <summary>The stick.</summary>
    public ZigbeeAdapter Adapter => _adapter;

    /// <summary>Whether the stick is there.</summary>
    public bool IsRunning => _adapter.IsRunning && !_stop.IsCancellationRequested;

    /// <summary>The devices, without the stick.</summary>
    public IReadOnlyCollection<ZigbeeNode> Nodes => (IReadOnlyCollection<ZigbeeNode>)_nodes.Values;

    /// <summary>Is cancelled when the driver stops.</summary>
    public CancellationToken Stopping => _stop.Token;

    internal ILogger Log => _log;
    internal ZigbeeDriverOptions Options => _options;

    /// <summary>What time it is.</summary>
    public DateTimeOffset Now => _options.Time.GetUtcNow();

    /// <summary>What time it is here, as a person sees it on the wall.</summary>
    public DateTimeOffset LocalNow => TimeZoneInfo.ConvertTime(Now, _options.Time.LocalTimeZone);

    /// <summary>The manufacturers that say that a device is one of their own.</summary>
    /// <param name="node">The device.</param>
    internal IEnumerable<ZigbeeManufacturer> ManufacturersOf(ZigbeeNode node) => _options.Manufacturers.Where(m => m.Includes(node));

    /// <summary>A device by its address.</summary>
    public ZigbeeNode? Node(IeeeAddress address) => _nodes.GetValueOrDefault(address);

    /// <summary>A device by its short address.</summary>
    public ZigbeeNode? Node(ushort networkAddress) => _byShort.TryGetValue(networkAddress, out var a) ? Node(a) : null;

    // ── What happens ────────────────────────────────────────────────────────

    /// <summary>A device joined that was not known.</summary>
    public event Action<ZigbeeNode>? NodeJoined;
    /// <summary>A device left.</summary>
    public event Action<ZigbeeNode>? NodeLeft;
    /// <summary>Reading a device got further.</summary>
    public event Action<ZigbeeNode>? ReadingChanged;
    /// <summary>The product of a device is known now, or is another one than before.</summary>
    public event Action<ZigbeeNode>? ProductKnown;
    /// <summary>A device was read completely.</summary>
    public event Action<ZigbeeNode>? NodeReady;
    /// <summary>A device answers again, or not any more.</summary>
    public event Action<ZigbeeNode, bool>? OnlineChanged;
    /// <summary>Values were reported, read or set.</summary>
    public event Action<ZigbeeValues>? ValuesChanged;
    /// <summary>A device sent a command, e.g. because a button was pressed.</summary>
    public event Action<ZigbeeCommand>? CommandReceived;
    /// <summary>A device was switched on, or came back: it told everyone that it is there.</summary>
    public event Action<ZigbeeNode>? Announced;
    /// <summary>The stick is gone.</summary>
    public event Action<string>? Lost;

    // Whoever listens must not stop the driver with a mistake.
    private void Raise(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Error($"Zigbee: {what} failed", ex); }
    }

    // ── The devices ─────────────────────────────────────────────────────────

    /// <summary>Adds devices that are known from an earlier time.</summary>
    internal void Restore(IEnumerable<ZigbeeNode> nodes)
    {
        foreach (var n in nodes)
        {
            _nodes[n.Address] = n;
            _byShort[n.NetworkAddress] = n.Address;
        }
    }

    private void Move(ZigbeeNode node, ushort networkAddress)
    {
        if (networkAddress >= ZigbeeIds.FirstBroadcast) return;
        if (node.NetworkAddress != networkAddress)
        {
            _log.Debug($"Zigbee: {node.Address} has the short address 0x{networkAddress:X4} now");
            _byShort.TryRemove(new(node.NetworkAddress, node.Address));
            node.NetworkAddress = networkAddress;
        }
        _byShort[networkAddress] = node.Address;
    }

    private void OnJoined(IeeeAddress device, ushort node)
    {
        if (device == Info.Address || !device.IsKnown || node == ZigbeeIds.Coordinator) return;
        var isNew = false;
        var known = _nodes.GetOrAdd(device, a => { isNew = true; return new ZigbeeNode(a, node); });
        Move(known, node);
        Heard(known);
        if (isNew)
        {
            _log.Info($"Zigbee: {known} joined");
            Raise("telling about a new device", () => NodeJoined?.Invoke(known));
        }
        // It is awake now, and may sleep soon.
        if (!known.IsReady && known.Reading is not { State: ReadingState.Reading }) _ = InterviewAsync(known, CancellationToken.None);
    }

    private void OnLeft(IeeeAddress device, ushort node)
    {
        var known = device.IsKnown ? Node(device) : Node(node);
        if (known is not null) Remove(known);
    }

    private void Remove(ZigbeeNode node)
    {
        if (!_nodes.TryRemove(node.Address, out _)) return;
        _byShort.TryRemove(new(node.NetworkAddress, node.Address));
        _log.Info($"Zigbee: {node} left");
        node.Gone.Cancel(); // what waits for it need not wait any longer
        _turns.TryRemove(node.Address, out _);
        Raise("telling that a device left", () => NodeLeft?.Invoke(node));
    }

    private void OnLost(string reason)
    {
        _log.Warning($"Zigbee: the stick is gone: {reason}");
        _stop.Cancel();
        EndAll(Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The connection to the stick was lost."));
        Raise("telling that the stick is gone", () => Lost?.Invoke(reason));
    }

    // It said something: it is there, and it listens for a moment.
    private void Heard(ZigbeeNode node)
    {
        var now = Now;
        node.LastSeen = now;
        SetOnline(node, true);
        node.AwakeUntil = Max(node.AwakeUntil, now + TimeSpan.FromSeconds(2));
        node.Failures = 0;
        node.WakeUp();

        static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    }

    internal void SetOnline(ZigbeeNode node, bool isOnline)
    {
        if (node.IsOnline == isOnline) return;
        node.IsOnline = isOnline;
        _log.Info($"Zigbee: {node} {(isOnline ? "answers again" : "does not answer any more")}");
        Raise("telling whether a device answers", () => OnlineChanged?.Invoke(node, isOnline));
    }

    /// <summary>Notes values that a device told in a way of its own, or that follow from what it was told, and tells everybody about them.</summary>
    /// <param name="node">The device.</param>
    /// <param name="values">The values.</param>
    /// <param name="byDevice">Whether the device told them.</param>
    public void Note(ZigbeeNode node, IEnumerable<(ValueKey Key, object? Value)> values, bool byDevice)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(values);
        Store(node, values, byDevice);
    }

    internal void Store(ZigbeeNode node, IEnumerable<(ValueKey Key, object? Value)> values, bool byDevice)
    {
        var at = Now;
        List<(ValueKey, object?, object?)> changes = [];
        foreach (var (key, value) in values)
        {
            var before = node.Value(key)?.Value;
            node.Store(key, new ZigbeeValue(value, at));
            changes.Add((key, before, value));
        }
        if (changes.Count > 0) Raise("telling about values", () => ValuesChanged?.Invoke(new(node, changes, byDevice)));
    }

    // ── Joining and leaving ─────────────────────────────────────────────────

    /// <summary>Lets devices join, at the stick and at every router.</summary>
    /// <param name="seconds">How long, up to 254; 0 ends it.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result> PermitJoinAsync(byte seconds, CancellationToken cancellationToken = default)
    {
        var self = await _adapter.PermitJoinAsync(seconds, cancellationToken).ConfigureAwait(false);
        if (self.IsFailure) return self;
        // Without routers there is nobody else to tell, so a failure is not serious.
        var others = await _adapter.SendZdoAsync(new ZdoMessage(ZigbeeIds.AllRouters, ZdoClusters.PermitJoin, ZdoMessages.PermitJoin(seconds)), cancellationToken).ConfigureAwait(false);
        if (others.IsFailure) _log.Debug($"Zigbee: the routers were not told about joining: {others.Error!.Message}");
        return Result.Success();
    }

    /// <summary>Tells a device to leave. It goes when it hears that.</summary>
    public async Task<Result> LeaveAsync(ZigbeeNode node, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        var left = await ZdoAsync(node, ZdoClusters.Leave, ZdoMessages.Leave(node.Address, false), cancellationToken).ConfigureAwait(false);
        if (left.IsFailure) return left.Error!;
        Remove(node);
        return Result.Success();
    }

    /// <summary>Takes a device out of the list, without telling it.</summary>
    public void Forget(ZigbeeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Remove(node);
    }

    /// <summary>Stops, and closes the stick.</summary>
    public async ValueTask DisposeAsync()
    {
        _adapter.MessageReceived -= OnMessage;
        _adapter.ZdoReceived -= OnZdo;
        _adapter.DeviceJoined -= OnJoined;
        _adapter.DeviceLeft -= OnLeft;
        _adapter.Lost -= OnLost;
        await _stop.CancelAsync().ConfigureAwait(false);
        EndAll(Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The network was stopped."));
        await _adapter.DisposeAsync().ConfigureAwait(false);
    }
}
