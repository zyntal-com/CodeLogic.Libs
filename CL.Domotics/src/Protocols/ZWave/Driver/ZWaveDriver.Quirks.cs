using System.Collections.Concurrent;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Driver;

// What devices do differently (DeviceQuirks), where the driver has to deal with it.
public sealed partial class ZWaveDriver
{
    /// <summary>After this time a notification that never ends is over (zwave-js: 5 minutes).</summary>
    internal TimeSpan NotificationResetDelay { get; init; } = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<(ushort Node, ValueId Id), CancellationTokenSource> _notificationTimers = new();

    /// <summary>The name of the controller.</summary>
    internal string Name => Options.Name;

    /// <summary>A function that waited for a sleeping device ended.</summary>
    internal event Action<Device, string, Result<DeviceFunctionResult>>? QueuedFunctionFinished;

    internal void RaiseQueuedFunction(Device device, string function, Result<DeviceFunctionResult> result) =>
        Raise(() => QueuedFunctionFinished?.Invoke(device, function, result), nameof(QueuedFunctionFinished));

    /// <summary>How a node differs from the specification.</summary>
    internal DeviceQuirks QuirksOf(ZWaveNode node)
    {
        if (node.Device is not { } device) return DeviceQuirks.None;
        try
        {
            return device.Quirks;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Z-Wave: device handler \"{device.Definition?.Name}\" of node {node.Id} threw", ex);
            return DeviceQuirks.None;
        }
    }

    /// <summary>
    /// Asks ready nodes for their firmware when it is not known, once: network caches of earlier versions do not have it, and
    /// settings and fixes can depend on it. A sleeping node is asked at its next wake-up.
    /// </summary>
    /// <param name="found">Called for each node whose firmware is known now.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    internal Task ReadMissingFirmwareAsync(Action<ZWaveNode> found, CancellationToken cancellationToken) => Task.WhenAll(_nodes.Values
        .Where(n => n.IsReady && n.Id != Context.OwnNodeId && n.Supports(CommandClasses.Version) && DeviceTraits.Of(n).Firmware is null)
        .Select(async node =>
        {
            var r = await GetAsync(new Cc.Management.VersionGet { NodeId = node.Id }, new SendCommandOptions { Priority = MessagePriority.Poll }, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure)
            {
                _log.Debug($"Z-Wave: node {node.Id} did not say its firmware version: {r.Error!.Message}");
                return;
            }
            AttachDevice(node); // it may be another device with this firmware
            found(node);
        }));

    // A device handler may answer a question itself. The answer is stored like one of the device.
    private CommandClass? AnswerForDevice(ZWaveNode node, CommandClass question)
    {
        if (!question.ExpectsReport || node.Device is null) return null;
        CommandClass? answer = null;
        RunDeviceHook(node, d => (answer = d.AnswerFor(question)) is not null);
        if (answer is null) return null;
        if (!question.IsExpectedReport(answer))
        {
            _log.Error($"Z-Wave: device handler \"{node.Device?.Definition.Name}\" answered {question.GetType().Name} with {answer.GetType().Name}");
            return null;
        }
        answer.NodeId = node.Id;
        answer.EndpointIndex = question.EndpointIndex;
        ApplyValues(node, answer);
        return answer;
    }

    // A received command as what the device means with it. An answer to a question stays as it is, except for old alarms.
    private CommandClass Translate(ZWaveNode node, CommandClass command, CommandClass outer)
    {
        var quirks = QuirksOf(node);
        if (command is NotificationReport report)
        {
            if (report is { NotificationType: null, AlarmType: { } type, AlarmLevel: { } level }
                && quirks.Alarms.FirstOrDefault(a => a.AlarmType == type && (a.AlarmLevel is null || a.AlarmLevel == level)) is { } alarm)
                command = report = report.AsNotification(new NotificationRef(alarm.NotificationType, alarm.NotificationEvent), null, alarm.LevelIs is { } name ? new(name, level) : null);
            if (MeaningOf(quirks, report)?.Becomes is { } other) command = report.AsNotification(other, null, null);
        }
        if (quirks.RootReportsEndpoint is { } endpoint && command.EndpointIndex == 0 && node.Supports(command.Cc, endpoint)
            && command.GetType().Name.EndsWith("Report", StringComparison.Ordinal) && !IsAwaited(command, outer))
            command.EndpointIndex = endpoint;
        return command;
    }

    private static NotificationMeaning? MeaningOf(DeviceQuirks quirks, NotificationReport report) =>
        report is not { NotificationType: { } type, NotificationEvent: { } ev } ? null
            : quirks.Notifications.FirstOrDefault(n => n.From.Type == type && n.From.Event == ev);

    /// <summary>The values of a notification that only says that others are over, or null for any other one.</summary>
    private List<ValueUpdate>? EndedStates(ZWaveNode node, NotificationReport report)
    {
        if (MeaningOf(QuirksOf(node), report) is not { Becomes: null } meaning) return null;
        var ep = report.EndpointIndex;
        var view = new NodeValueView(node);
        List<ValueUpdate> updates = [];
        foreach (var idle in meaning.Idles) updates.AddRange(NotificationCc.ManuallyIdleNotificationValue(view, idle.Type, idle.Event, ep));
        foreach (var clear in meaning.Clears)
        {
            if (NotificationTables.Get(clear.Type) is not { } notification || notification.GetValue(clear.Event) is not { IsState: true } state) continue;
            var id = NotificationCc.NotificationVariable(notification.Name, state.VariableName!, ep);
            if (NotificationCc.ToInt(view.GetValue(id)) == clear.Event) updates.Add(new ValueUpdate(id, null));
            // The simple door state follows the door state.
            if (clear is { Type: 0x06, Event: 0x16 or 0x17 } && NotificationCc.ToInt(view.GetValue(NotificationCc.DoorStateSimple(ep))) == clear.Event)
                updates.Add(new ValueUpdate(NotificationCc.DoorStateSimple(ep), null));
        }
        return updates;
    }

    /// <summary>After the interview: lists the notifications that a device means instead of those that it says it has.</summary>
    internal void ApplyNotificationQuirks(ZWaveNode node, byte endpoint)
    {
        var quirks = QuirksOf(node);
        var translated = endpoint == 0 ? quirks.Alarms.Select(a => new NotificationRef(a.NotificationType, a.NotificationEvent)).ToList() : [];
        if (translated.Count == 0 && quirks.Notifications.Count == 0) return;

        var supported = (NotificationCc.ToIntList(node.GetValue(NotificationCc.SupportedNotificationTypes(endpoint))) ?? [])
            .ToDictionary(t => t, t => (NotificationCc.ToIntList(node.GetValue(NotificationCc.SupportedNotificationEvents(t, endpoint))) ?? []).ToHashSet());
        foreach (var n in quirks.Notifications)
        {
            // 0 is the end of any state, not an event of its own.
            if (n.From.Event != 0 && supported.TryGetValue(n.From.Type, out var events) && events.Remove(n.From.Event) && events.Count == 0) supported.Remove(n.From.Type);
            if (n.Becomes is { } to) translated.Add(to);
        }
        foreach (var to in translated)
        {
            if (NotificationTables.Get(to.Type) is not { } notification) continue;
            if (!supported.TryGetValue(to.Type, out var events)) supported[to.Type] = events = [];
            events.Add(to.Event);
            if (notification.GetValue(to.Event) is not { IsState: true } state) continue;
            var id = NotificationCc.NotificationVariable(notification.Name, state.VariableName!, endpoint);
            node.SetMetadata(id, NotificationCc.GetValueMetadata(node.GetMetadata(id), notification, state));
        }
        StoreValue(node, new ValueUpdate(NotificationCc.SupportedNotificationTypes(endpoint), supported.Keys.Order().ToArray()));
        foreach (var (type, events) in supported)
            StoreValue(node, new ValueUpdate(NotificationCc.SupportedNotificationEvents(type, endpoint), events.Order().ToArray()));
    }

    // For devices that do not say that a state is over.
    private void ScheduleNotificationReset(ZWaveNode node, ValueUpdate update)
    {
        if (update.Id.PropertyKey is null || !QuirksOf(node).NotificationsNeedReset) return;
        var key = (node.Id, update.Id);
        if (_notificationTimers.TryRemove(key, out var earlier)) earlier.Cancel();
        if (NotificationCc.ToInt(update.Value) is null or 0 || _cts is not { } running) return;
        var mine = CancellationTokenSource.CreateLinkedTokenSource(running.Token);
        _notificationTimers[key] = mine;
        var token = mine.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(NotificationResetDelay, Host.Time, token).ConfigureAwait(false);
                if (!_notificationTimers.TryRemove(new KeyValuePair<(ushort, ValueId), CancellationTokenSource>(key, mine))) return;
                foreach (var idle in NotificationCc.ManuallyIdleNotificationValue(new NodeValueView(node), update.Id)) StoreValue(node, idle);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }
}
