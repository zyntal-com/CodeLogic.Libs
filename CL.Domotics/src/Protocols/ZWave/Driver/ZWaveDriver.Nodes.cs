using System.Collections;
using System.Collections.Concurrent;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Encapsulation;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Nodes;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Driver;

/// <summary>A stored value changed.</summary>
/// <param name="Node">The node.</param>
/// <param name="Id">The value.</param>
/// <param name="PreviousValue">Value before.</param>
/// <param name="Value">Value now.</param>
/// <param name="Source">Where the new value came from.</param>
public sealed record ValueChangedEventArgs(ZWaveNode Node, ValueId Id, object? PreviousValue, object? Value, ValueSource Source = ValueSource.Report);

/// <summary>A value that was not confirmed (from the cache, or set by a command) was reported with the same value.</summary>
/// <param name="Node">The node.</param>
/// <param name="Id">The value.</param>
/// <param name="Value">The value.</param>
/// <param name="Source">What confirmed it.</param>
public sealed record ValueConfirmedEventArgs(ZWaveNode Node, ValueId Id, object? Value, ValueSource Source);

/// <summary>A stateless event value (Central Scene, Notification events, ...).</summary>
/// <param name="Node">The node.</param>
/// <param name="Id">The value.</param>
/// <param name="Value">The event value.</param>
public sealed record ValueNotificationEventArgs(ZWaveNode Node, ValueId Id, object? Value);

// Node state, values and the wake-up queue (zwave-js Node.ts value handling, Driver.ts wake-up handling).
public sealed partial class ZWaveDriver
{
    private readonly ConcurrentDictionary<ushort, TaskCompletionSource> _wakeUps = new();
    private readonly ConcurrentDictionary<ushort, int> _activity = new();
    private readonly ConcurrentDictionary<ushort, long> _lastActivity = new();
    private readonly ConcurrentDictionary<ushort, byte> _sleepTimers = new();

    /// <summary>A stored value of a node changed.</summary>
    public event Action<ValueChangedEventArgs>? ValueChanged;

    /// <summary>A node sent a stateless event value.</summary>
    public event Action<ValueNotificationEventArgs>? ValueNotification;

    /// <summary>
    /// A value from the cache, or one set by a command, was reported by the node with the same value, so it is
    /// confirmed now. (A different value raises <see cref="ValueChanged"/> instead.)
    /// </summary>
    public event Action<ValueConfirmedEventArgs>? ValueConfirmed;

    /// <summary>A node became alive, dead, asleep or awake.</summary>
    public event Action<ZWaveNode, NodeStatus>? NodeStatusChanged;

    /// <summary>A node finished its interview.</summary>
    public event Action<ZWaveNode>? NodeReady;

    /// <summary>A device reported something of its own, e.g. a keypad that read a tag (see <see cref="DeviceHandler"/>).</summary>
    public event Action<DeviceEventArgs>? DeviceEvent;

    internal void RaiseDeviceEvent(DeviceEventArgs args)
    {
        try
        {
            DeviceEvent?.Invoke(args);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Z-Wave: a DeviceEvent handler threw for node {args.Node.Id}", ex);
        }
    }

    /// <summary>Sets a node's status and raises <see cref="NodeStatusChanged"/> when it changed.</summary>
    public void SetStatus(ZWaveNode node, NodeStatus status)
    {
        if (node.Status == status) return;
        var was = node.Status;
        node.Status = status;
        _log.Debug($"Z-Wave: node {node.Id} is now {status}");
        if (status == NodeStatus.Dead) node.MarkValuesUnconfirmed(); // what we know may be out of date now
        else if (was == NodeStatus.Dead && node.IsReady && !node.IsSleeping && _cts is { } rcts)
            _ = Task.Run(() => RefreshNodeAsync(node, rcts.Token), CancellationToken.None); // back again: read it fresh
        else if (was == NodeStatus.Dead && !node.IsReady && !node.IsSleeping && node.InterviewStage >= InterviewStage.ProtocolInfo && _cts is { } icts)
            _ = Task.Run(() => new NodeInterview(this).InterviewAsync(node, icts.Token), CancellationToken.None); // it stopped answering during its interview
        NodeStatusChanged?.Invoke(node, status);
        if (status == NodeStatus.Awake)
        {
            _wakeUps.TryRemove(node.Id, out var tcs);
            tcs?.TrySetResult();
        }
    }

    /// <summary>Waits until a sleeping node is awake (returns at once for nodes that do not sleep).</summary>
    /// <param name="node">The node.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="timeout">How long to wait; null waits until the node wakes or the token is cancelled.</param>
    public async Task<Result> WaitForWakeUpAsync(ZWaveNode node, CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        if (!node.IsSleeping || node.Status == NodeStatus.Awake) return Result.Success();
        var tcs = _wakeUps.GetOrAdd(node.Id, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        if (node.Status == NodeStatus.Awake) return Result.Success();
        _log.Info($"Z-Wave: waiting for node {node.Id} to wake up (battery device: wake it by hand to go faster)");
        node.WaitingForWakeUp = true;
        try
        {
            if (timeout is { } limit) await tcs.Task.WaitAsync(limit, cancellationToken).ConfigureAwait(false);
            else await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (TimeoutException)
        {
            _wakeUps.TryRemove(node.Id, out _);
            var waited = timeout?.TotalMinutes ?? 0;
            _log.Info($"Z-Wave: node {node.Id} did not wake up within {waited:0.#} minutes; marking it dead until it does");
            SetStatus(node, NodeStatus.Dead);
            return Error.Timeout(ZWaveErrors.NodeTimeout, $"Node {node.Id} did not wake up within {waited:0.#} minutes.");
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(ZWaveErrors.Cancelled, $"Stopped waiting for node {node.Id} to wake up.");
        }
        finally
        {
            node.WaitingForWakeUp = false;
        }
    }

    /// <summary>How long to wait for a sleeping node: a few of its wake-up intervals, or the fallback while the interval is unknown.</summary>
    /// <param name="node">The node.</param>
    public TimeSpan WakeUpTimeout(ZWaveNode node) =>
        node.GetValue(WakeUpCc.WakeUpInterval) is { } v && Cch.ToInt(v) is > 0 and var seconds
            ? TimeSpan.FromSeconds((double)seconds * Math.Max(1, Options.WakeUpWaitIntervals))
            : Options.WakeUpWaitFallback;

    private readonly ConcurrentDictionary<ushort, byte> _interviewing = new();

    internal bool TryBeginInterview(ushort nodeId) => _interviewing.TryAdd(nodeId, 0);

    internal void EndInterview(ushort nodeId) => _interviewing.TryRemove(nodeId, out _);

    private void OnWakeUp(ZWaveNode node)
    {
        // Some nodes send this without having listed the command class.
        if (!node.Supports(CommandClasses.WakeUp))
            node.UpdateCc(CommandClasses.WakeUp, s => s with { IsSupported = true, Version = Math.Max(s.Version, (byte)1) });
        SetStatus(node, NodeStatus.Awake);
        _lastActivity[node.Id] = Environment.TickCount64;
        ScheduleSleep(node);
        CheckWakeUpInterval(node);
        RefreshAfterWakeUp(node);
        // A node that was never interviewed, or whose interview gave up waiting for it, continues now it is awake.
        if (!node.IsReady && node.InterviewStage < InterviewStage.Complete && !_interviewing.ContainsKey(node.Id) && _cts is { } icts)
            _ = Task.Run(() => new NodeInterview(this).InterviewAsync(node, icts.Token), CancellationToken.None);
        RunDeviceHook(node, d => d.OnWakeUp());
    }

    /// <summary>Reads the wake-up interval again when the node slept longer than it should have.</summary>
    private void CheckWakeUpInterval(ZWaveNode node)
    {
        var state = StateOf(node);
        var now = Host.Time.GetUtcNow();
        var last = state.LastWakeUp;
        state.LastWakeUp = now;
        if (!node.IsReady || _cts is not { } cts) return;
        // The interview could not read the interval, so it did not point the notifications at us either (it never writes a guess).
        // Whenever the node is seen awake after that, it is tried again.
        if (node.Supports(CommandClasses.WakeUp) && !(node.GetValue(WakeUpCc.ControllerNodeId) is { } destination && Cch.ToInt(destination) == Context.OwnNodeId))
        {
            _ = Task.Run(() => PointWakeUpsHereAsync(node, cts.Token), CancellationToken.None);
            return;
        }
        if (last is not { } before) return;
        // 0 means it only wakes up by hand.
        if (node.GetValue(WakeUpCc.WakeUpInterval) is not { } v || Cch.ToInt(v) is not (> 0 and var seconds)
            || now - before <= TimeSpan.FromSeconds(seconds) + TimeSpan.FromMinutes(5)) return;
        _ = Task.Run(() => SendCommandAsync(new WakeUpIntervalGet { NodeId = node.Id }, null, cts.Token), CancellationToken.None);
    }

    private async Task PointWakeUpsHereAsync(ZWaveNode node, CancellationToken ct)
    {
        var current = await GetAsync(new WakeUpIntervalGet { NodeId = node.Id }, null, ct).ConfigureAwait(false);
        if (current.IsFailure || current.Value!.ControllerNodeId == Context.OwnNodeId || Context.OwnNodeId > byte.MaxValue) return;
        // The interval stays as the device has it.
        var set = await SendCommandAsync(new WakeUpIntervalSet(current.Value.WakeUpInterval, (byte)Context.OwnNodeId) { NodeId = node.Id }, null, ct).ConfigureAwait(false);
        if (set.IsFailure) return;
        StoreValue(node, new ValueUpdate(WakeUpCc.ControllerNodeId, (int)Context.OwnNodeId));
        _log.Info($"Z-Wave: node {node.Id} now sends its wake-up notifications to this controller");
    }

    /// <summary>
    /// Attaches the device handler that matches the node's manufacturer and product IDs: <see cref="ZWaveDriverOptions.Devices"/>,
    /// then <see cref="ZWaveDriverOptions.CatalogDevices"/>. Does nothing when the right one is attached or none matches.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="firmwareMayFollow">
    /// Whether the firmware is still to be asked for: a product that is another device with another firmware then waits for it.
    /// </param>
    internal void AttachDevice(ZWaveNode node, bool firmwareMayFollow = false)
    {
        if (DeviceId.Of(node) is not { } id) return;
        var firmware = DeviceTraits.Of(node).Firmware;
        var known = node.Device is not null && !HasDefaultDevice(node);
        if (known && (firmware is null || node.Device!.Definition.MatchesFirmware(firmware)))
        {
            RunDeviceHook(node, d => d.OnTraitsKnown()); // the firmware may be new
            return;
        }
        if ((Find(Options.Devices) ?? Find(Options.CatalogDevices)) is not { } definition || ReferenceEquals(definition, node.Device?.Definition)) return;
        Attach(node, definition, id.ToString());
        if (node.IsReady) NodeInterview.ApplyClassQuirks(node);

        DeviceDefinition? Find(IReadOnlyList<DeviceDefinition> all)
        {
            var matches = all.Where(d => d.Matches(id)).ToList();
            var fitting = matches.Where(d => d.MatchesFirmware(firmware)).ToList();
            // Without a firmware to go by, any of them is better than none.
            if (fitting.Count == 0 && firmware is null && !firmwareMayFollow) fitting = matches;
            return fitting.Find(d => d.IsPreferred) ?? fitting.FirstOrDefault();
        }
    }

    /// <summary>
    /// The device of a node. A node without a handler of its own gets <see cref="ZWaveDriverOptions.DefaultDevice"/>; null when
    /// that is not set.
    /// </summary>
    public DeviceHandler? GetDevice(ZWaveNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Device is null) AttachDevice(node);
        if (node.Device is null && Options.DefaultDevice is { } definition)
        {
            lock (_defaultDeviceLock)
            {
                if (node.Device is null) Attach(node, definition, "default");
            }
        }
        return node.Device;
    }

    /// <summary>The device of a node: a known device, or a <see cref="GenericDevice"/>.</summary>
    /// <param name="nodeId">The node.</param>
    public Result<Device> GetDevice(ushort nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var node)) return Error.NotFound(ZWaveErrors.PayloadInvalid, $"Node {nodeId} is not in the network.");
        return GetDevice(node) switch
        {
            Device device => device,
            null => Error.Validation(ZWaveErrors.PayloadInvalid, $"Node {nodeId} has no device, and there is no default one."),
            var other => Error.Validation(ZWaveErrors.PayloadInvalid, $"Node {nodeId} has the handler {other.GetType().Name}, which is not a Device."),
        };
    }

    private readonly Lock _defaultDeviceLock = new();

    private bool HasDefaultDevice(ZWaveNode node) => Options.DefaultDevice is { } d && ReferenceEquals(node.Device?.Definition, d);

    private void Attach(ZWaveNode node, DeviceDefinition definition, string id)
    {
        try
        {
            var handler = definition.Create();
            node.Device = handler;
            handler.Attach(this, node, definition);
            _log.Info($"Z-Wave: node {node.Id} ({id}) uses the device handler \"{definition.Name}\"");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            node.Device = null;
            _log.Error($"Z-Wave: device handler \"{definition.Name}\" for node {node.Id} failed to attach", ex);
        }
    }

    /// <summary>Runs a device hook; a throwing handler is logged, never breaks the driver.</summary>
    internal bool RunDeviceHook(ZWaveNode node, Func<DeviceHandler, bool> hook)
    {
        if (node.Device is not { } device) return false;
        try
        {
            return hook(device);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Z-Wave: device handler \"{device.Definition.Name}\" of node {node.Id} threw", ex);
            return false;
        }
    }

    private void RunDeviceHook(ZWaveNode node, Action<DeviceHandler> hook) => RunDeviceHook(node, d =>
    {
        hook(d);
        return false;
    });

    /// <summary>Called when <see cref="ZWaveNode.KeepAwake"/> was cleared: the node may go back to sleep once idle.</summary>
    internal void ReleaseKeepAwake(ZWaveNode node)
    {
        _lastActivity[node.Id] = Environment.TickCount64;
        ScheduleSleep(node);
    }

    private void BeginActivity(ZWaveNode node)
    {
        _activity.AddOrUpdate(node.Id, 1, (_, n) => n + 1);
        _lastActivity[node.Id] = Environment.TickCount64;
    }

    private void EndActivity(ZWaveNode node)
    {
        var left = _activity.AddOrUpdate(node.Id, 0, (_, n) => Math.Max(0, n - 1));
        _lastActivity[node.Id] = Environment.TickCount64;
        if (left == 0) ScheduleSleep(node);
    }

    /// <summary>
    /// Sends a sleeping node back to sleep once nothing has been sent to it for
    /// <see cref="ZWaveDriverOptions.SleepAfterIdle"/> (zwave-js sends Wake Up No More Information when the queue for the
    /// node is empty).
    /// </summary>
    private void ScheduleSleep(ZWaveNode node)
    {
        if (!node.IsSleeping || node.Status != NodeStatus.Awake || node.KeepAwake || _cts is null) return;
        if (!_sleepTimers.TryAdd(node.Id, 0)) return;
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var idleFor = TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastActivity.GetValueOrDefault(node.Id));
                    var wait = Options.SleepAfterIdle - idleFor;
                    if (wait <= TimeSpan.Zero) break;
                    await Task.Delay(wait, Host.Time, token).ConfigureAwait(false);
                }
                if (node.Status != NodeStatus.Awake || node.KeepAwake || _activity.GetValueOrDefault(node.Id) > 0) return;
                _log.Debug($"Z-Wave: sending node {node.Id} back to sleep");
                var r = await SendCommandAsync(new WakeUpNoMoreInformation { NodeId = node.Id },
                    new SendCommandOptions { SendEvenIfAsleep = true, MaxSendAttempts = 1, Priority = MessagePriority.WakeUp }, token).ConfigureAwait(false);
                if (r.IsFailure) _log.Debug($"Z-Wave: node {node.Id} did not take No More Information ({r.Error!.Message}); assuming asleep");
                if (_activity.GetValueOrDefault(node.Id) == 0) SetStatus(node, NodeStatus.Asleep);
            }
            catch (OperationCanceledException) { }
            finally
            {
                _sleepTimers.TryRemove(node.Id, out _);
            }
        }, CancellationToken.None);
    }

    // ── Values ──────────────────────────────────────────────────────────────

    /// <summary>Stores the values a received command carries (zwave-js <c>persistValues</c>).</summary>
    private void ApplyValues(ZWaveNode node, CommandClass command)
    {
        IEnumerable<ValueUpdate> updates;
        try
        {
            IReadOnlyList<ValueUpdate>? mapped = null;
            RunDeviceHook(node, d => (mapped = d.MapValues(command)) is not null);
            updates = mapped ?? MapBasic(node, command) ?? ValuesOf(node, command).ToList();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            _log.Debug($"Z-Wave: values of {command.GetType().Name} from node {node.Id} could not be read: {ex.Message}");
            return;
        }
        foreach (var update in updates) StoreValue(node, update);
    }

    /// <summary>
    /// The values of a Basic command, as zwave-js reads them by default (its Basic CC handler):
    /// <list type="bullet">
    /// <item>A Basic Report is mapped onto the CC the endpoint's device class stands for (Binary Sensor, Binary Switch
    /// or Multilevel Switch) when the node supports it, else stored as Basic values.</item>
    /// <item>A Basic Set is read as a report of the node's state: the Basic current value. Devices that mean something
    /// else have a handler with <see cref="DeviceHandler.MapValues"/>.</item>
    /// </list>
    /// </summary>
    private List<ValueUpdate>? MapBasic(ZWaveNode node, CommandClass command)
    {
        if (command.Cc != CommandClasses.Basic) return null;
        var ep = command.EndpointIndex;
        // Some devices report with a Set (see DeviceQuirks.BasicSet).
        int? reported = command switch
        {
            BasicReport r => r.CurrentValue,
            BasicSet s when QuirksOf(node).BasicSet == BasicSetMeaning.Mapped => s.TargetValue,
            _ => null,
        };
        switch (command)
        {
            case BasicReport or BasicSet when reported is { } level
                && BasicMappingTarget(ep == 0 ? node.DeviceClass : node.GetValue(MultiChannelCc.EndpointDeviceClass(ep)) as DeviceClass?) is { } target
                    && node.Supports(target, ep) && node.DefinitionOf(target)?.MapBasicValue is { } map:
                return target == CommandClasses.BinarySensor
                    ? [Cc.Application.BinarySensorCc.MapBasic(ep, level, id => node.GetMetadata(id) is not null)]
                    : [.. map(ep, level)];
            case BasicSet set:
                // It controls Basic at least: kept, so the network cache knows it too.
                if (node.GetCc(CommandClasses.Basic, ep) is not { IsControlled: true })
                    node.UpdateCc(CommandClasses.Basic, s => s with { IsControlled = true }, ep);
                return [new ValueUpdate(BasicCc.CurrentValue(ep), (int)set.TargetValue)];
            default:
                return null;
        }
    }

    /// <summary>The CC Basic commands stand for, by generic/specific device class (zwave-js <c>getBasicMappingTarget</c>).</summary>
    internal static CommandClasses? BasicMappingTarget(DeviceClass? deviceClass) => deviceClass switch
    {
        { Generic: 0x20 } => CommandClasses.BinarySensor,
        { Generic: 0x10 } => CommandClasses.BinarySwitch,
        { Generic: 0x11 } => CommandClasses.MultilevelSwitch,
        { Generic: 0x12, Specific: 0x01 } => CommandClasses.BinarySwitch,
        { Generic: 0x12, Specific: 0x02 } => CommandClasses.MultilevelSwitch,
        _ => null,
    };

    /// <summary>Stores one value update and raises the matching event.</summary>
    /// <param name="node">The node.</param>
    /// <param name="update">The update.</param>
    /// <param name="source">Where it came from; a report, a poll or a refresh confirms the value.</param>
    public void StoreValue(ZWaveNode node, ValueUpdate update, ValueSource source = ValueSource.Report)
    {
        if (update.Metadata is not null) node.SetMetadata(update.Id, update.Metadata);
        if (update.IsEvent || update.Metadata?.Stateless == true)
        {
            ValueNotification?.Invoke(new ValueNotificationEventArgs(node, update.Id, update.Value));
            return;
        }
        if (source != ValueSource.Set) OnReported(node, update.Id, update.Value);
        if (update.Id.CommandClass == CommandClasses.Notification) ScheduleNotificationReset(node, update);
        var before = node.GetState(update.Id);
        var state = ValueState.From(source, Host.Time.GetUtcNow());
        var previous = node.SetValue(update.Id, update.Value, state);
        if (!ValuesEqual(previous, update.Value))
            ValueChanged?.Invoke(new ValueChangedEventArgs(node, update.Id, previous, update.Value, source));
        else if (state.Confirmed && before is { Confirmed: false })
            ValueConfirmed?.Invoke(new ValueConfirmedEventArgs(node, update.Id, update.Value, source));
    }

    private static bool ValuesEqual(object? a, object? b)
    {
        if (Equals(a, b)) return true;
        if (a is IEnumerable ea && b is IEnumerable eb && a is not string && b is not string)
            return ea.Cast<object?>().SequenceEqual(eb.Cast<object?>());
        return false;
    }

    /// <summary>
    /// Sets a writeable value: builds the CC's Set command, sends it (with Supervision when the node supports it) and
    /// updates the stored value optimistically when it went through (zwave-js <c>Node.setValue</c>).
    /// </summary>
    public async Task<Result> SetValueAsync(ushort nodeId, ValueId id, object? value, ValueSetOptions? options = null, CancellationToken cancellationToken = default)
    {
        var node = GetOrAddNode(nodeId);
        var definition = node.DefinitionOf(id.CommandClass);
        if (definition?.StoreOnly?.Invoke(id, node.GetValue) == true)
        {
            StoreValue(node, new ValueUpdate(id, value), ValueSource.Set);
            return Result.Success();
        }
        if (definition?.SetValue is null) return Error.Validation(ZWaveErrors.PayloadInvalid, $"{id.CommandClass} has no writeable values.");
        CommandClass? command;
        try
        {
            command = definition.SetValue(id, value, (options ?? ValueSetOptions.None) with { StoredValues = node.Values, Quirks = QuirksOf(node) });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidCastException or FormatException or OverflowException)
        {
            return Error.Validation(ZWaveErrors.PayloadInvalid, $"Invalid value for {id}: {ex.Message}");
        }
        if (command is null) return Error.Validation(ZWaveErrors.PayloadInvalid, $"{id} is not writeable.");
        command.NodeId = nodeId;
        command.EndpointIndex = id.Endpoint;

        var r = await SendCommandAsync(command, new SendCommandOptions { UseSupervision = true }, cancellationToken).ConfigureAwait(false);
        if (r.IsFailure)
        {
            // A change that failed on the way leaves the value somewhere: read it.
            if (r.Error!.Code == ZWaveErrors.SupervisionFailed && definition.CurrentValueFor?.Invoke(id) is { } unknown)
                ScheduleVerification(node, unknown, null, TimeSpan.Zero);
            return r.Error;
        }
        AfterSet(node, definition, command, id, value, r.Value is SupervisionReport { Status: SupervisionStatus.Success }, options);
        return Result.Success();
    }

    /// <summary>Asks the node for the current state of a value (zwave-js <c>Node.pollValue</c>) and returns it.</summary>
    public Task<Result<object?>> PollValueAsync(ushort nodeId, ValueId id, CancellationToken cancellationToken = default) =>
        PollValueAsync(nodeId, id, null, cancellationToken);

    /// <summary>The same, with a priority: work in the background lets commands of the application go first.</summary>
    internal async Task<Result<object?>> PollValueAsync(ushort nodeId, ValueId id, SendCommandOptions? options, CancellationToken cancellationToken)
    {
        var node = GetOrAddNode(nodeId);
        var get = node.DefinitionOf(id.CommandClass)?.PollValue?.Invoke(id);
        if (get is null) return Error.Validation(ZWaveErrors.PayloadInvalid, $"{id} cannot be polled.");
        // Ask for the unit the value is shown in, not for the default one.
        if (get is Cc.Application.MultilevelSensorGet { SensorType: { } type } && node.GetMetadata(id)?.Unit is { } unit
            && Cc.Application.MultilevelSensorTypes.Get(type)?.Scales.Values.FirstOrDefault(s => s.Unit == unit) is { } scale)
            get = new Cc.Application.MultilevelSensorGet(type, (byte)scale.Key);
        get.NodeId = nodeId;
        get.EndpointIndex = id.Endpoint;
        var r = await SendCommandAsync(get, options, cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return node.GetValue(id);
    }

    // ── Interview and cache ─────────────────────────────────────────────────

    /// <summary>Interviews a node (resuming after its last completed stage).</summary>
    public Task<Result> InterviewNodeAsync(ushort nodeId, CancellationToken cancellationToken = default) =>
        new NodeInterview(this).InterviewAsync(GetOrAddNode(nodeId), cancellationToken);

    /// <summary>
    /// Interviews every node that is not ready yet: nodes that can be reached first, one after the other, then the sleeping
    /// ones as they wake up (concurrently, each waits for its own Wake Up Notification).
    /// </summary>
    /// <param name="cancellationToken">Cancels the interviews.</param>
    /// <param name="reinterview">Start every node's interview over, also the ones that are ready (values stay until replaced).</param>
    /// <param name="skipSleeping">Leave battery devices that sleep alone: they are not reset and not interviewed.</param>
    public async Task InterviewAllAsync(CancellationToken cancellationToken = default, bool reinterview = false, bool skipSleeping = false)
    {
        var interview = new NodeInterview(this);
        bool Skipped(ZWaveNode n) => skipSleeping && n.IsSleeping;
        if (reinterview)
            foreach (var n in _nodes.Values.Where(n => n.Id != Context.OwnNodeId && !Skipped(n))) n.InterviewStage = InterviewStage.None;
        var pending = _nodes.Values.Where(n => n.Id != Context.OwnNodeId && !n.IsReady).OrderBy(n => n.Id).ToList();
        var sleeping = new List<Task>();
        foreach (var node in pending)
        {
            // Protocol info comes from the controller, so it never waits for the node; it tells whether the node sleeps.
            var info = await interview.EnsureProtocolInfoAsync(node, cancellationToken).ConfigureAwait(false);
            if (info.IsFailure)
            {
                _log.Info($"Z-Wave: node {node.Id} interview stopped: {info.Error!.Message}");
                continue;
            }
            if (Skipped(node))
            {
                _log.Info($"Z-Wave: node {node.Id} is a battery device; left out of the start-up interview");
                continue;
            }
            if (!node.IsSleeping)
            {
                var r = await interview.InterviewAsync(node, cancellationToken).ConfigureAwait(false);
                if (r.IsFailure) _log.Info($"Z-Wave: node {node.Id} interview stopped: {r.Error!.Message}");
                continue;
            }
            sleeping.Add(RunAsync(node));
        }
        await Task.WhenAll(sleeping).ConfigureAwait(false);

        async Task RunAsync(ZWaveNode node)
        {
            var r = await interview.InterviewAsync(node, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) _log.Info($"Z-Wave: node {node.Id} interview stopped: {r.Error!.Message}");
        }
    }

    /// <summary>Replaces the known nodes with the ones in the cache file (nodes the controller no longer has are dropped) and restores the controller's associations.</summary>
    public async Task<Result> LoadCacheAsync(string path, CancellationToken cancellationToken = default)
    {
        var loaded = await NetworkCache.LoadAllAsync(path, Context.HomeId, cancellationToken).ConfigureAwait(false);
        if (loaded.IsFailure) return loaded.Error!;
        var known = Identity?.AllNodeIds.ToHashSet();
        foreach (var node in loaded.Value!.Nodes)
        {
            if (known is not null && !known.Contains(node.Id)) continue;
            _nodes[node.Id] = node;
            AttachDevice(node);
        }
        lock (_roleLock) _associations = [.. loaded.Value!.ControllerAssociations.Where(a => _nodes.ContainsKey(a.NodeId))];
        _log.Info($"Z-Wave: restored {loaded.Value!.Nodes.Count} nodes from the cache");
        return Result.Success();
    }

    /// <summary>Writes the known nodes and the controller's associations to the cache file.</summary>
    public Task<Result> SaveCacheAsync(string path, CancellationToken cancellationToken = default) =>
        NetworkCache.SaveAsync(path, Context.HomeId, _nodes.Values, ControllerAssociations, cancellationToken);

    internal void MarkReady(ZWaveNode node)
    {
        if (node.GetValue(ManufacturerSpecificCc.ManufacturerId) is int m && node.GetValue(ManufacturerSpecificCc.ProductType) is int t
            && node.GetValue(ManufacturerSpecificCc.ProductId) is int p)
            node.ProductIds = ((ushort)m, (ushort)t, (ushort)p);
        NodeReady?.Invoke(node);
    }

    internal ILogger Logger => _log;

    /// <summary>Cancelled when the driver stops.</summary>
    internal CancellationToken Stopping
    {
        get
        {
            try { return _cts?.Token ?? CancellationToken.None; }
            catch (ObjectDisposedException) { return new CancellationToken(true); }
        }
    }
}
