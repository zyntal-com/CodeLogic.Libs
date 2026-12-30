using CL.DeviceProtocols.Protocols.ZWave.Devices;
using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>Something a node told us that is neither a value nor a stateless value.</summary>
/// <param name="Node">The node.</param>
/// <param name="Endpoint">The endpoint it is about.</param>
/// <param name="Name">What happened, one of <see cref="NodeNotifications"/>.</param>
/// <param name="Command">The command that said so, with the details.</param>
public sealed record NodeNotificationEventArgs(ZWaveNode Node, byte Endpoint, string Name, CommandClass Command);

/// <summary>The names used in <see cref="NodeNotificationEventArgs"/>.</summary>
public static class NodeNotifications
{
    /// <summary>The battery is low (<see cref="BatteryReport"/>).</summary>
    public const string BatteryLow = "batteryLow";
    /// <summary>A button started dimming (<see cref="MultilevelSwitchStartLevelChange"/>).</summary>
    public const string LevelChangeStarted = "levelChangeStarted";
    /// <summary>A button stopped dimming (<see cref="MultilevelSwitchStopLevelChange"/>).</summary>
    public const string LevelChangeStopped = "levelChangeStopped";
    /// <summary>A tag or code was used at a keypad, to lock or arm, or to unlock or disarm (<see cref="NotificationReport"/>).</summary>
    public const string KeypadUsed = "keypadUsed";
    /// <summary>A link test finished (<see cref="PowerlevelTestNodeReport"/>).</summary>
    public const string PowerlevelTest = "powerlevelTest";
    /// <summary>A user was added on the lock (<see cref="UserCredentialUserReport"/>).</summary>
    public const string UserAdded = "userAdded";
    /// <summary>A user was changed (<see cref="UserCredentialUserReport"/>).</summary>
    public const string UserModified = "userModified";
    /// <summary>A user was deleted (<see cref="UserCredentialUserReport"/>).</summary>
    public const string UserDeleted = "userDeleted";
    /// <summary>A credential was added (<see cref="UserCredentialCredentialReport"/>).</summary>
    public const string CredentialAdded = "credentialAdded";
    /// <summary>A credential was changed or moved to another user (<see cref="UserCredentialCredentialReport"/> or <see cref="UserCredentialAssociationReport"/>).</summary>
    public const string CredentialModified = "credentialModified";
    /// <summary>A credential was deleted (<see cref="UserCredentialCredentialReport"/>).</summary>
    public const string CredentialDeleted = "credentialDeleted";
    /// <summary>Learning a credential goes on (<see cref="UserCredentialCredentialLearnReport"/>).</summary>
    public const string CredentialLearnProgress = "credentialLearnProgress";
    /// <summary>Learning a credential ended, well or not (<see cref="UserCredentialCredentialLearnReport"/>).</summary>
    public const string CredentialLearnCompleted = "credentialLearnCompleted";
}

// What happens when a node sends a command nobody waits for (zwave-js Node.handleCommand and node/CCHandlers).
public sealed partial class ZWaveDriver
{
    private static readonly TimeSpan KeyUpTimeout = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan KeyUpTimeoutSlowRefresh = TimeSpan.FromSeconds(60);

    /// <summary>What the handlers remember about one node.</summary>
    private sealed class HandlerState
    {
        public Lock Gate { get; } = new();
        public byte? SceneSequence { get; set; }
        public (int Scene, byte Endpoint, ITimer Timer)? HeldKey { get; set; }
        public bool ForcedKeyUp { get; set; }
        public List<byte> EntrySequences { get; } = [];
        public DateTimeOffset? LastWakeUp { get; set; }
        public int SettingClock;
        public int Resetting;
    }

    private readonly ConcurrentDictionary<ushort, HandlerState> _handlerStates = new();

    private HandlerState StateOf(ZWaveNode node) => _handlerStates.GetOrAdd(node.Id, _ => new HandlerState());

    /// <summary>A node reported something that is not a value: a low battery, dimming by a button, a changed user or credential.</summary>
    public event Action<NodeNotificationEventArgs>? NodeNotification;

    private SupervisionStatus Notify(ZWaveNode node, string name, CommandClass command)
    {
        Raise(() => NodeNotification?.Invoke(new NodeNotificationEventArgs(node, command.EndpointIndex, name, command)), nameof(NodeNotification));
        return SupervisionStatus.Success;
    }

    /// <summary>
    /// Handles an unwrapped command that no caller waited for, after its values were stored, and says what a supervised
    /// sender is told: Fail when it could not be done, NoSupport for commands the controller does not know.
    /// </summary>
    private SupervisionStatus HandleUnsolicited(ZWaveNode node, CommandClass command)
    {
        if (HandleControllerRole(node, command) is { } role) return role;
        RaiseAccessControlChange(node, command);
        switch (command)
        {
            case UnknownCommand:
                return SupervisionStatus.NoSupport;
            case InclusionControllerInitiate initiate:
                return HandleInclusionInitiate(node, initiate);

            case BatteryReport { IsLow: true }:
                return Notify(node, NodeNotifications.BatteryLow, command);
            case ClockReport report:
                CorrectClock(node, report);
                return SupervisionStatus.Success;
            case Hail:
                MarkAwake(node);
                if (node.IsReady && _cts is { } cts)
                {
                    _log.Debug($"Z-Wave: node {node.Id} sent a Hail; reading its values");
                    _ = Task.Run(() => RefreshNodeAsync(node, cts.Token), CancellationToken.None);
                }
                return SupervisionStatus.Success;
            case DeviceResetLocallyNotification:
                HandleResetLocally(node, command);
                return SupervisionStatus.Success;
            case ApplicationBusy busy:
                MarkBusy(node, busy);
                return SupervisionStatus.Success;
            case SupervisionReport update:
                _earlySupervision[(node.Id, update.SessionId)] = update;
                // Someone may have started to wait in the meantime.
                if (IsAwaited(update, update) && _earlySupervision.TryRemove((node.Id, update.SessionId), out _)) Deliver(update, update);
                return SupervisionStatus.Success;
            case SecurityNonceReport nonce:
                // Nobody asked for it: keep it for the next frame to this node.
                Context.SecurityManagerS0?.StoreNonceFrom(node.Id, nonce.Nonce);
                return SupervisionStatus.Success;

            case MultilevelSwitchStartLevelChange:
                return Notify(node, NodeNotifications.LevelChangeStarted, command);
            case MultilevelSwitchStopLevelChange:
                return Notify(node, NodeNotifications.LevelChangeStopped, command);
            case NotificationReport { NotificationType: ZWaveCapabilities.AccessControl, NotificationEvent: ZWaveCapabilities.KeypadLock or ZWaveCapabilities.KeypadUnlock }:
                return Notify(node, NodeNotifications.KeypadUsed, command);
            case PowerlevelTestNodeReport:
                return Notify(node, NodeNotifications.PowerlevelTest, command);

            case UserCredentialUserReport report:
                return report.ReportType switch
                {
                    // "Occupied" and "empty" mean our picture was out of date; the report carries the real state.
                    UserCredentialUserReportType.UserAdded or UserCredentialUserReportType.UserAddRejectedLocationOccupied =>
                        Notify(node, NodeNotifications.UserAdded, command),
                    UserCredentialUserReportType.UserModified => Notify(node, NodeNotifications.UserModified, command),
                    UserCredentialUserReportType.UserDeleted or UserCredentialUserReportType.UserModifyRejectedLocationEmpty =>
                        Notify(node, NodeNotifications.UserDeleted, command),
                    _ => SupervisionStatus.Success,
                };
            case UserCredentialCredentialReport report:
                return report.ReportType switch
                {
                    UserCredentialCredentialReportType.CredentialAdded => Notify(node, NodeNotifications.CredentialAdded, command),
                    UserCredentialCredentialReportType.CredentialAddRejectedLocationOccupied when report.CredentialReadBack =>
                        Notify(node, NodeNotifications.CredentialAdded, command),
                    UserCredentialCredentialReportType.CredentialModified => Notify(node, NodeNotifications.CredentialModified, command),
                    UserCredentialCredentialReportType.CredentialDeleted or UserCredentialCredentialReportType.CredentialModifyRejectedLocationEmpty =>
                        Notify(node, NodeNotifications.CredentialDeleted, command),
                    _ => SupervisionStatus.Success,
                };
            case UserCredentialAssociationReport { Status: 0 }:
                return Notify(node, NodeNotifications.CredentialModified, command);
            case UserCredentialCredentialLearnReport learn:
                return Notify(node, IsLearning(learn) ? NodeNotifications.CredentialLearnProgress : NodeNotifications.CredentialLearnCompleted, command);

            // Their values are stored or raised as events; nothing more to do.
            case NoOperation or BasicSet or BinarySwitchSet or MultilevelSwitchSet or ThermostatModeSet or CentralSceneNotification or EntryControlNotification
                or SceneActivationSet or WakeUpNotification or InclusionControllerComplete:
                return SupervisionStatus.Success;
            default:
                // Reports have stored their values. The security and firmware commands are handled by their own state machines.
                return command.Cc is CommandClasses.Security or CommandClasses.Security2 or CommandClasses.FirmwareUpdateMetaData
                    or CommandClasses.TransportService or CommandClasses.Supervision
                    || command.GetType().Name.EndsWith("Report", StringComparison.Ordinal)
                    || command.GetType().Assembly != typeof(ZWaveDriver).Assembly // a device lib knew it
                    ? SupervisionStatus.Success
                    : SupervisionStatus.NoSupport;
        }
    }

    /// <summary>
    /// Filters what must not reach the application: repeated Central Scene and Entry Control notifications, and a key
    /// release that was raised already. Also runs the timer that releases a held key.
    /// </summary>
    /// <returns>True when the command is dropped.</returns>
    private bool IsAbsorbed(ZWaveNode node, CommandClass command)
    {
        switch (command)
        {
            case EntryControlNotification entry:
                var entries = StateOf(node);
                lock (entries.Gate)
                {
                    if (entries.EntrySequences.Contains(entry.SequenceNumber))
                    {
                        _log.Debug($"Z-Wave: node {node.Id} repeated Entry Control notification {entry.SequenceNumber}; ignored");
                        return true;
                    }
                    entries.EntrySequences.Insert(0, entry.SequenceNumber);
                    if (entries.EntrySequences.Count > 5) entries.EntrySequences.RemoveAt(5);
                }
                return false;
            case CentralSceneNotification scene:
                return IsSceneAbsorbed(node, scene);
            default:
                return false;
        }
    }

    // A held key repeats every 200 ms, or every 55 s with slow refresh, until it is released. When the release gets lost, it
    // is raised after 400 ms or 60 s. A release that comes after that means the node uses slow refresh without saying so.
    private bool IsSceneAbsorbed(ZWaveNode node, CentralSceneNotification scene)
    {
        var state = StateOf(node);
        var slowRefresh = CentralSceneCc.SlowRefresh(scene.EndpointIndex);
        (int Scene, byte Endpoint)? release = null;
        var learnSlowRefresh = false;
        lock (state.Gate)
        {
            if (state.SceneSequence == scene.SequenceNumber) return true;
            state.SceneSequence = scene.SequenceNumber;

            if (state.HeldKey is { } other && other.Scene != scene.SceneNumber)
            {
                // Another key was pressed: the first one is no longer held.
                other.Timer.Dispose();
                state.HeldKey = null;
                state.ForcedKeyUp = true;
                release = (other.Scene, other.Endpoint);
            }
            if (scene.KeyAttribute == CentralSceneKey.KeyHeldDown)
            {
                state.ForcedKeyUp = false;
                state.HeldKey?.Timer.Dispose();
                var slow = scene.SlowRefresh == true || node.GetValue(slowRefresh) is true;
                // The timer checks that it is still the current one: a refresh may arrive while it fires.
                var mine = new object?[1];
                var timer = Host.Time.CreateTimer(_ => ReleaseHeldKey(node, state, mine), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                mine[0] = timer;
                state.HeldKey = (scene.SceneNumber, scene.EndpointIndex, timer);
                timer.Change(slow ? KeyUpTimeoutSlowRefresh : KeyUpTimeout, Timeout.InfiniteTimeSpan);
            }
            else if (scene.KeyAttribute == CentralSceneKey.KeyReleased)
            {
                if (state.HeldKey is { } held)
                {
                    held.Timer.Dispose();
                    state.HeldKey = null;
                }
                else if (state.ForcedKeyUp)
                {
                    learnSlowRefresh = true;
                }
            }
        }
        if (release is { } r) RaiseKeyUp(node, r.Scene, r.Endpoint);
        if (learnSlowRefresh) StoreValue(node, new ValueUpdate(slowRefresh, true, CentralSceneCc.SlowRefreshMetadata));
        return learnSlowRefresh;
    }

    private void ReleaseHeldKey(ZWaveNode node, HandlerState state, object?[] timer)
    {
        (int Scene, byte Endpoint) key;
        lock (state.Gate)
        {
            if (state.HeldKey is not { } held || !ReferenceEquals(held.Timer, timer[0])) return;
            held.Timer.Dispose();
            state.HeldKey = null;
            state.ForcedKeyUp = true;
            key = (held.Scene, held.Endpoint);
        }
        RaiseKeyUp(node, key.Scene, key.Endpoint);
    }

    private void RaiseKeyUp(ZWaveNode node, int scene, byte endpoint) =>
        Raise(() => StoreValue(node, new ValueUpdate(CentralSceneCc.Scene(scene, endpoint), (int)CentralSceneKey.KeyReleased,
            CentralSceneCc.SceneMetadata(scene), IsEvent: true)), nameof(ValueNotification));

    /// <summary>A node that sends its clock unasked suspects it is wrong: set it when it is off.</summary>
    private void CorrectClock(ZWaveNode node, ClockReport report)
    {
        var now = Host.Time.GetLocalNow();
        if (now.Second >= 30) now = now.AddSeconds(60 - now.Second); // nodes round to the nearest minute
        var weekday = now.DayOfWeek == DayOfWeek.Sunday ? ClockWeekday.Sunday : (ClockWeekday)(byte)now.DayOfWeek;
        if (report.Weekday == weekday && report.Hour == now.Hour && report.Minute == now.Minute) return;
        var state = StateOf(node);
        if (_cts is not { } cts || Interlocked.Exchange(ref state.SettingClock, 1) == 1) return;
        _log.Debug($"Z-Wave: the clock of node {node.Id} is off; setting it");
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var r = await SendCommandAsync(new ClockSet((byte)now.Hour, (byte)now.Minute, weekday) { NodeId = node.Id, EndpointIndex = report.EndpointIndex },
                    new SendCommandOptions { UseSupervision = true }, token).ConfigureAwait(false);
                if (r.IsFailure) _log.Debug($"Z-Wave: the clock of node {node.Id} was not set: {r.Error!.Message}");
            }
            finally
            {
                Volatile.Write(ref state.SettingClock, 0);
            }
        }, CancellationToken.None);
    }

    /// <summary>A node was reset to factory defaults and left the network: remove it from the controller too.</summary>
    private void HandleResetLocally(ZWaveNode node, CommandClass command)
    {
        // Only the root device may say so; from an endpoint it is most likely a corrupted frame.
        if (command.EndpointIndex != 0 || _cts is not { } cts) return;
        var state = StateOf(node);
        if (Interlocked.Exchange(ref state.Resetting, 1) == 1) return;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                // Leaves time for the answer to a supervised notification.
                await Task.Delay(TimeSpan.FromMilliseconds(500), Host.Time, token).ConfigureAwait(false);
                _log.Info($"Z-Wave: node {node.Id} was reset; removing it from the network");
                // The controller only removes nodes that do not answer, and this one may still be on its way out.
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    if (!await PingNodeAsync(node.Id, token).ConfigureAwait(false))
                    {
                        var r = await RemoveFailedNodeAsync(node.Id, token).ConfigureAwait(false);
                        if (r.IsFailure) _log.Warning($"Z-Wave: node {node.Id} was reset but not removed: {r.Error!.Message}");
                        return;
                    }
                    if (attempt < 2) await Task.Delay(TimeSpan.FromSeconds(2), Host.Time, token).ConfigureAwait(false);
                }
                _log.Warning($"Z-Wave: node {node.Id} said it was reset but still answers; it is not removed");
            }
            catch (OperationCanceledException) { }
            finally
            {
                Volatile.Write(ref state.Resetting, 0);
            }
        }, CancellationToken.None);
    }

    // ── Busy nodes ──────────────────────────────────────────────────────────

    private readonly ConcurrentDictionary<ushort, DateTimeOffset> _busyUntil = new();

    private static bool AsksToRetry(CommandClass command) => command is ApplicationBusy { Status: not ApplicationStatusKind.RequestQueued };

    private void MarkBusy(ZWaveNode node, ApplicationBusy busy)
    {
        if (!AsksToRetry(busy)) return;
        var wait = busy.Status == ApplicationStatusKind.TryAgainInWaitTime ? Math.Min(busy.WaitTime, (byte)30) : 1;
        _log.Debug($"Z-Wave: node {node.Id} is busy; its commands wait {wait} s");
        _busyUntil[node.Id] = Host.Time.GetUtcNow() + TimeSpan.FromSeconds(wait);
    }

    /// <summary>Waits while the node is busy; false when it is not (nothing was waited for).</summary>
    private async Task<bool> WaitWhileBusyAsync(ZWaveNode node, CancellationToken ct)
    {
        if (!_busyUntil.TryGetValue(node.Id, out var until)) return false;
        var wait = until - Host.Time.GetUtcNow();
        if (wait <= TimeSpan.Zero)
        {
            _busyUntil.TryRemove(new KeyValuePair<ushort, DateTimeOffset>(node.Id, until));
            return false;
        }
        await Task.Delay(wait, Host.Time, ct).ConfigureAwait(false);
        return true;
    }

    // ── Awake nodes and node information ────────────────────────────────────

    /// <summary>Notes that a sleeping node is awake: it said something it only says while awake.</summary>
    private void MarkAwake(ZWaveNode node)
    {
        if (!node.IsSleeping) return;
        SetStatus(node, NodeStatus.Awake);
        _lastActivity[node.Id] = Environment.TickCount64;
        ScheduleSleep(node);
    }

    /// <summary>
    /// A node sent its node information unasked: it is awake, and one that does not report its state by itself wants
    /// to be read (zwave-js <c>updateNodeInfo</c>).
    /// </summary>
    private void OnNodeInfoReceived(ApplicationUpdateNodeInfo update)
    {
        if (!_nodes.TryGetValue(update.Node.NodeId, out var node)) return;
        node.LastSeen = Host.Time.GetUtcNow();
        if (node.Status == NodeStatus.Dead && !node.IsSleeping) SetStatus(node, NodeStatus.Alive);
        if (node.InterviewStage < InterviewStage.NodeInfo) NodeInterview.ApplyNodeInfo(node, update.Node);
        MarkAwake(node);
        if (!node.IsReady || node.Supports(CommandClasses.ZWavePlusInfo) || SendsUnsolicitedReports(node) || _cts is not { } cts) return;
        _log.Debug($"Z-Wave: node {node.Id} does not report by itself; reading its values");
        _ = Task.Run(async () =>
        {
            try
            {
                if (QuirksOf(node).RefreshDelay is var delay && delay > TimeSpan.Zero) await Task.Delay(delay, Host.Time, cts.Token).ConfigureAwait(false);
                await RefreshNodeAsync(node, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    // zwave-js doesAnyLifelineSendActuatorOrSensorReports; "not known" counts as no.
    private static bool SendsUnsolicitedReports(ZWaveNode node)
    {
        if (node.GetValue(AssociationCc.HasLifeline()) is not true || !node.Supports(CommandClasses.AssociationGroupInformation)) return false;
        return node.Values.Any(v => v.Key is { CommandClass: CommandClasses.AssociationGroupInformation, Endpoint: 0, PropertyKey: "1" }
            && ((v.Value is AssociationGroupInfo info && info.Profile == AssociationGroupInfoProfiles.GeneralLifeline)
                || (v.Value is IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> issued
                    && issued.Keys.Any(cc => NodeInterview.ActuatorCcs.Contains(cc) || NodeInterview.SensorCcs.Contains(cc)))));
    }

    /// <summary>The stored values of a node, for the notification handling that depends on them.</summary>
    private sealed class NodeValueView(ZWaveNode node) : INotificationValueView
    {
        public object? GetValue(ValueId id) => node.GetValue(id);
        public ValueMetadata? GetMetadata(ValueId id) => node.GetMetadata(id);
        public bool SupportsCc(CommandClasses cc) => node.Supports(cc);
    }

    /// <summary>The values of a received command, read together with what is stored already.</summary>
    private IEnumerable<ValueUpdate> ValuesOf(ZWaveNode node, CommandClass command)
    {
        if (command is not NotificationReport notification) return command.GetValues(node.GetValue);
        if (EndedStates(node, notification) is { } ended) return ended;
        List<ValueUpdate> updates = [.. notification.ResolveValues(new NodeValueView(node),
            Context.GetSupportedVersion(node.Id, command.EndpointIndex, CommandClasses.Notification)).Select(u => WithUserCode(node, u))];
        // Access Control "all user codes deleted": forget the stored ones.
        if (notification is { NotificationType: 0x06, NotificationEvent: 0x0C } && node.Supports(CommandClasses.UserCode)
            && node.GetValue(UserCodeCc.SupportedUsers(command.EndpointIndex)) is { } users)
        {
            for (var user = 1; user <= Cch.ToInt(users); user++)
                updates.AddRange(UserCodeCc.PersistUserCode(command.EndpointIndex, user, UserIdStatus.Available, ""));
        }
        return updates;
    }
}
