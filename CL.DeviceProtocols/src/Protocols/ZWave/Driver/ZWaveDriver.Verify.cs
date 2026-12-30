using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Values that may be wrong: read back after a set nobody confirmed (zwave-js node/mixins/60_ScheduledPoll.ts), and read
// again when a node that should report has been quiet too long (autoRefreshValues, shouldRefreshValues).
public sealed partial class ZWaveDriver
{
    // Command classes whose sets are read back (zwave-js: the CCs that call schedulePoll).
    private static readonly HashSet<CommandClasses> Verified =
    [
        CommandClasses.BarrierOperator, CommandClasses.Basic, CommandClasses.BinarySwitch, CommandClasses.ColorSwitch, CommandClasses.Configuration,
        CommandClasses.DoorLock, CommandClasses.EntryControl, CommandClasses.HumidityControlMode, CommandClasses.HumidityControlSetpoint,
        CommandClasses.Lock, CommandClasses.Meter, CommandClasses.MultilevelSwitch, CommandClasses.Protection, CommandClasses.SoundSwitch, CommandClasses.ThermostatFanMode,
        CommandClasses.ThermostatMode, CommandClasses.ThermostatSetpoint, CommandClasses.UserCode, CommandClasses.WakeUp, CommandClasses.WindowCovering,
    ];

    // Classes that only a device lib knows are read back too.
    private static bool IsVerified(CommandClasses cc) =>
        Verified.Contains(cc) || cc == CommandClasses.ManufacturerProprietary || !CcRegistry.IsImplemented(cc);

    // These change at once; the others may take a while.
    private static readonly HashSet<CommandClasses> FastToChange =
        [CommandClasses.BinarySwitch, CommandClasses.ColorSwitch, CommandClasses.SoundSwitch, CommandClasses.WakeUp, CommandClasses.Protection];

    private sealed record Verification(object? Expected, CancellationTokenSource Cancel);

    private readonly ConcurrentDictionary<(ushort Node, ValueId Id), Verification> _verifications = new();
    private readonly ConcurrentDictionary<(ushort Node, byte Endpoint), CancellationTokenSource> _toneTimers = new();

    /// <summary>
    /// Reads a value back a while after it was set, unless the node reports the expected value before that.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="id">The value to read (the current value for targets).</param>
    /// <param name="expected">What it should become; null when that is not known ("on" restores the last level).</param>
    /// <param name="transition">How long the change takes.</param>
    private void ScheduleVerification(ZWaveNode node, ValueId id, object? expected, TimeSpan transition)
    {
        if (!IsVerified(id.CommandClass) || _cts is not { } cts || node.DefinitionOf(id.CommandClass)?.PollValue?.Invoke(id) is null) return;
        var delay = transition + (transition > TimeSpan.Zero || FastToChange.Contains(id.CommandClass) ? Options.VerifyDelayFast : Options.VerifyDelay);
        var entry = new Verification(expected, CancellationTokenSource.CreateLinkedTokenSource(cts.Token));
        var key = (node.Id, id);
        _verifications.AddOrUpdate(key, entry, (_, old) =>
        {
            old.Cancel.Cancel();
            return entry;
        });
        var token = entry.Cancel.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, Host.Time, token).ConfigureAwait(false);
                if (!_verifications.TryRemove(new KeyValuePair<(ushort, ValueId), Verification>(key, entry))) return;
                var r = await PollValueAsync(node.Id, id, token).ConfigureAwait(false);
                if (r.IsFailure) _log.Debug($"Z-Wave: node {node.Id} {id} could not be read back: {r.Error!.Message}");
            }
            catch (OperationCanceledException) { }
            finally
            {
                entry.Cancel.Dispose();
            }
        }, CancellationToken.None);
    }

    // A report with the expected value makes reading it back unnecessary; another value may be a step on the way.
    private void OnReported(ZWaveNode node, ValueId id, object? value)
    {
        if (_verifications.IsEmpty || !_verifications.TryGetValue((node.Id, id), out var entry)) return;
        if (entry.Expected is not null && !SameValue(entry.Expected, value)) return;
        if (!_verifications.TryRemove(new KeyValuePair<(ushort, ValueId), Verification>((node.Id, id), entry))) return;
        try { entry.Cancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    // Callers may set 1.0 or 1L where the report says 1.
    private static bool SameValue(object? a, object? b) =>
        ValuesEqual(a, b) || (IsNumber(a) && IsNumber(b) && Cch.ToNumber(a).Equals(Cch.ToNumber(b)));

    private static bool IsNumber(object? v) => v is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    /// <summary>
    /// After a value was set: stores what is known now and reads the rest back (zwave-js set value hooks).
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="definition">The command class.</param>
    /// <param name="command">The command that was sent.</param>
    /// <param name="id">The value that was set.</param>
    /// <param name="value">What it was set to.</param>
    /// <param name="confirmed">Whether the node confirmed it.</param>
    /// <param name="options">The options it was set with.</param>
    /// <param name="group">Set for a group: reading every node of a group back would fill the radio, so it is left out (null = one node).</param>
    private void AfterSet(ZWaveNode node, CcDefinition definition, CommandClass command, ValueId id, object? value, bool confirmed, ValueSetOptions? options,
        VirtualNode? group = null)
    {
        void ScheduleVerification(ZWaveNode n, ValueId what, object? expected, TimeSpan transition, bool needed = false)
        {
            if (group is null || (needed && !group.IsBroadcast)) this.ScheduleVerification(n, what, expected, transition);
        }

        var restores = id.Property == "restorePrevious";
        var isLevel = id.CommandClass is CommandClasses.Basic or CommandClasses.MultilevelSwitch or CommandClasses.WindowCovering;
        // 255 means "on at the last level": which one is not known until the node says so.
        var unknownLevel = isLevel && (restores || (IsNumber(value) && Cch.ToInt(value) > 99));
        var target = restores ? id with { Property = "targetValue" } : id;
        var current = definition.CurrentValueFor?.Invoke(target);

        switch (id.CommandClass)
        {
            case CommandClasses.UserCode or CommandClasses.Protection:
                // The node decides whether it takes these, so only what it reports counts.
                ScheduleVerification(node, id, value, TimeSpan.Zero);
                return;
            case CommandClasses.Meter:
                foreach (var reading in MeterCc.ValuesAfterReset(id, node.Values))
                {
                    if (confirmed) StoreValue(node, reading, ValueSource.Set);
                    else ScheduleVerification(node, reading.Id, reading.Value, TimeSpan.Zero);
                }
                return;
            case CommandClasses.ColorSwitch when command is ColorSwitchSet colors:
                // One color can be written as a channel, all channels or a hex string: keep them alike.
                foreach (var update in ColorSwitchCc.ValuesAfterSet(colors, id.Endpoint, node.GetValue)) StoreValue(node, update, ValueSource.Set);
                if (!confirmed) ScheduleVerification(node, definition.CurrentValueFor?.Invoke(id) ?? id, null, Transition(options));
                return;
        }
        if (!restores) StoreValue(node, new ValueUpdate(id, value), ValueSource.Set);
        // A door that did not confirm may be blocked: do not show it as closed.
        // Motors take their time, so they are read back even when they accepted the command.
        var slow = IsSlowActuator(node, id.Endpoint) && NodeInterview.ActuatorCcs.Contains(id.CommandClass);
        var trust = !slow && (confirmed || id.CommandClass != CommandClasses.BarrierOperator);
        if (current is { } c && !unknownLevel && trust) StoreValue(node, new ValueUpdate(c, value), ValueSource.Set);
        if (id == SoundSwitchCc.ToneIdValue(id.Endpoint)) ScheduleToneEnd(node, id, value);

        if (!confirmed || unknownLevel || slow) ScheduleVerification(node, current ?? target, unknownLevel ? null : value, Transition(options), needed: unknownLevel);
    }

    private static TimeSpan Transition(ValueSetOptions? options) =>
        options?.TransitionDuration is { Kind: DurationKind.Time } d ? d.Value : TimeSpan.Zero;

    // Device classes of motors (zwave-js isSlowActuator).
    private static bool IsSlowActuator(ZWaveNode node, byte endpoint) =>
        (endpoint == 0 ? node.DeviceClass : node.GetValue(Cc.Encapsulation.MultiChannelCc.EndpointDeviceClass(endpoint)) as DeviceClass?) is { Generic: 0x09 }
            or { Generic: 0x11, Specific: 0x03 or 0x05 or 0x06 or 0x07 };

    // Sirens do not report the end of a tone: go back to "off" after its length.
    private void ScheduleToneEnd(ZWaveNode node, ValueId id, object? tone)
    {
        var key = (node.Id, id.Endpoint);
        if (_toneTimers.TryRemove(key, out var old)) old.Cancel();
        if (!IsNumber(tone) || Cch.ToInt(tone) is not (> 0 and var toneId) || _cts is not { } cts) return;
        if (node.GetValue(SoundSwitchCc.ToneDurationValue(toneId, id.Endpoint)) is not { } length || Cch.ToInt(length) is not (> 0 and var seconds)) return;
        var mine = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        _toneTimers[key] = mine;
        var token = mine.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), Host.Time, token).ConfigureAwait(false);
                if (_toneTimers.TryRemove(new KeyValuePair<(ushort, byte), CancellationTokenSource>(key, mine)))
                    StoreValue(node, new ValueUpdate(id, 0), ValueSource.Set);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    // ── Values that got old ─────────────────────────────────────────────────

    /// <summary>
    /// Whether a command class of an endpoint should have reported by now: battery after 7 days, meters and sensors when no
    /// value is younger than 6 hours, notifications of nodes that must be asked after 6 hours.
    /// </summary>
    private bool IsStale(ZWaveNode node, byte endpoint, CommandClasses cc)
    {
        var now = Host.Time.GetUtcNow();
        bool Older(ValueState? state, TimeSpan age) => state is not { } s || s.Age(now) is not { } a || a > age;
        switch (cc)
        {
            case CommandClasses.Battery:
                return Older(node.GetState(BatteryCc.Level(endpoint)), TimeSpan.FromDays(7));
            case CommandClasses.Meter:
            case CommandClasses.MultilevelSensor:
                return node.States.Where(s => s.Key.CommandClass == cc && s.Key.Endpoint == endpoint && s.Key.Property is not ("type" or "supportsReset" or "reset")
                        && !s.Key.Property.StartsWith("supported", StringComparison.Ordinal))
                    .All(s => Older(s.Value, TimeSpan.FromHours(6)));
            case CommandClasses.Notification:
                return NotificationCc.ShouldRefreshValues(node.GetValue(NotificationCc.NotificationMode(endpoint)),
                    node.GetValue(NotificationCc.LastRefresh(endpoint)), now);
            default:
                return false;
        }
    }

    /// <summary>Reads the values of a node that got old; does nothing for a node that sleeps, is dead or is not interviewed.</summary>
    /// <param name="node">The node.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public async Task RefreshStaleValuesAsync(ZWaveNode node, CancellationToken cancellationToken = default)
    {
        if (!node.IsReady || node.Status is NodeStatus.Dead or NodeStatus.Asleep || QuirksOf(node).NoAutoRefresh) return;
        if (!node.CommandClasses.Any(c => c.Value.IsSupported && IsStale(node, c.Key.Endpoint, c.Key.Cc))) return;
        _log.Debug($"Z-Wave: values of node {node.Id} are old; reading them again");
        await RefreshNodeAsync(node, cancellationToken, (cc, endpoint) => IsStale(node, endpoint, cc)).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks every hour whether nodes that do not sleep have old values (sleeping nodes are checked when they wake up),
    /// until cancelled.
    /// </summary>
    /// <param name="cancellationToken">Stops the loop.</param>
    public async Task RunStaleRefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromHours(1), Host.Time, cancellationToken).ConfigureAwait(false);
                foreach (var node in _nodes.Values.Where(n => n.Id != Context.OwnNodeId && !n.IsSleeping).OrderBy(n => n.Id))
                    await RefreshStaleValuesAsync(node, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }
}
