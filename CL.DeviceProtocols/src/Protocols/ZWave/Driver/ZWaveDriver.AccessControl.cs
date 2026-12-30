using CL.DeviceProtocols.Protocols.ZWave.AccessControl;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Users and credentials of locks: the entry point of the unified API and its events (zwave-js Endpoint.accessControl and
// node/CCHandlers/UserCredentialCC.ts).
public sealed partial class ZWaveDriver
{
    // Slots the API is changing: it raises the events itself, once, when the change is certain.
    private readonly List<(ushort Node, byte Endpoint, int UserId)> _userCodeChanges = [];

    /// <summary>
    /// A user or credential was added, changed or deleted, or learning a credential went on. Raised for changes made with
    /// <see cref="AccessControlApi"/> and for those the device reports by itself. It may hold a credential, which its
    /// <c>ToString</c> masks.
    /// </summary>
    public event Action<AccessControlEventArgs>? AccessControlChanged;

    /// <summary>The users and credentials of a lock or keypad.</summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <returns>An error when the node is not known, or supports neither User Credential CC nor User Code CC there.</returns>
    public Result<AccessControlApi> GetAccessControl(ushort nodeId, byte endpoint = 0)
    {
        if (!_nodes.TryGetValue(nodeId, out var node)) return Error.NotFound(DeviceProtocolsErrors.Invalid, $"Node {nodeId} is not in the network.");
        return AccessControlApi.IsSupported(node, endpoint)
            ? new AccessControlApi(this, node, endpoint)
            : Error.Validation(DeviceProtocolsErrors.NotSupported, $"Node {nodeId} endpoint {endpoint} has no users or credentials.");
    }

    internal void RaiseAccessControlChange(ZWaveNode node, byte endpoint, AccessControlChange change) =>
        Raise(() => AccessControlChanged?.Invoke(new AccessControlEventArgs(node, endpoint, change)), nameof(AccessControlChanged));

    /// <summary>Raises the events of a report the API asked for, as if the node had sent it by itself.</summary>
    internal void AnnounceAccessControlReport(ZWaveNode node, CommandClass report) => HandleUnsolicited(node, report);

    /// <summary>Raises <see cref="AccessControlChanged"/> for a report of User Credential CC that tells of a change.</summary>
    private void RaiseAccessControlChange(ZWaveNode node, CommandClass command)
    {
        if (ChangeIn(command) is { } change) RaiseAccessControlChange(node, command.EndpointIndex, change);
    }

    // "Occupied" and "empty" mean that what we knew was out of date; the report carries the real state.
    private static AccessControlChange? ChangeIn(CommandClass command)
    {
        switch (command)
        {
            case UserCredentialUserReport r:
                return r.ReportType switch
                {
                    UserCredentialUserReportType.UserAdded or UserCredentialUserReportType.UserAddRejectedLocationOccupied =>
                        new AccessControlChange.UserAdded(AccessControlApi.ToUser(r)),
                    UserCredentialUserReportType.UserModified => new AccessControlChange.UserModified(AccessControlApi.ToUser(r)),
                    UserCredentialUserReportType.UserDeleted or UserCredentialUserReportType.UserModifyRejectedLocationEmpty =>
                        new AccessControlChange.UserDeleted(r.UserId),
                    _ => null,
                };
            case UserCredentialCredentialReport r:
                var credential = new CredentialData(r.UserId, r.CredentialType, r.CredentialSlot, AccessControlApi.DataOf(r));
                return r.ReportType switch
                {
                    UserCredentialCredentialReportType.CredentialAdded => new AccessControlChange.CredentialAdded(credential),
                    UserCredentialCredentialReportType.CredentialAddRejectedLocationOccupied when r.CredentialReadBack =>
                        new AccessControlChange.CredentialAdded(credential),
                    UserCredentialCredentialReportType.CredentialModified => new AccessControlChange.CredentialModified(credential),
                    UserCredentialCredentialReportType.CredentialDeleted or UserCredentialCredentialReportType.CredentialModifyRejectedLocationEmpty =>
                        new AccessControlChange.CredentialDeleted(r.UserId, r.CredentialType, r.CredentialSlot),
                    _ => null,
                };
            case UserCredentialAssociationReport { Status: 0 } r:
                return new AccessControlChange.CredentialModified(new CredentialData(r.DestinationUserId, r.CredentialType, r.CredentialSlot));
            case UserCredentialCredentialLearnReport r:
                return IsLearning(r)
                    ? new AccessControlChange.CredentialLearnProgress(r.UserId, r.CredentialType, r.CredentialSlot, r.StepsRemaining, r.LearnStatus)
                    : new AccessControlChange.CredentialLearnCompleted(r.UserId, r.CredentialType, r.CredentialSlot, r.LearnStatus,
                        r.LearnStatus == UserCredentialLearnStatus.Success);
            default:
                return null;
        }
    }

    // Some devices report no steps left while they still learn: the status counts.
    private static bool IsLearning(UserCredentialCredentialLearnReport report) =>
        report.LearnStatus is UserCredentialLearnStatus.Started or UserCredentialLearnStatus.StepRetry || report.StepsRemaining > 0;

    // ── User Code CC ────────────────────────────────────────────────────────

    /// <summary>Marks a slot (0: all) as being changed by the API until disposed.</summary>
    internal IDisposable BeginUserCodeChange(ushort nodeId, byte endpoint, int userId)
    {
        var change = (nodeId, endpoint, userId);
        lock (_userCodeChanges) _userCodeChanges.Add(change);
        return new UserCodeChange(this, change);
    }

    private sealed class UserCodeChange(ZWaveDriver driver, (ushort, byte, int) change) : IDisposable
    {
        public void Dispose()
        {
            lock (driver._userCodeChanges) driver._userCodeChanges.Remove(change);
        }
    }

    private bool IsChangingUserCode(ushort nodeId, byte endpoint, int userId)
    {
        lock (_userCodeChanges) return _userCodeChanges.Exists(c => c.Node == nodeId && c.Endpoint == endpoint && (c.UserId == userId || c.UserId == 0 || userId == 0));
    }

    /// <summary>
    /// The stored state of the user codes a command is about, when the device sent it unasked: User Code CC does not say what
    /// changed, so it is compared with what was known. Null for all other commands.
    /// </summary>
    private IReadOnlyList<AccessControlApi.UserCodeState>? UserCodesBefore(ZWaveNode node, CommandClass command, CommandClass outer)
    {
        IEnumerable<int> users;
        switch (command)
        {
            case UserCodeReport report: users = [report.UserId]; break;
            case UserCodeExtendedUserCodeReport report: users = report.UserCodes.Select(c => c.UserId); break;
            case NotificationReport { NotificationType: AccessControlNotification, NotificationEvent: AllUserCodesDeleted }: users = []; break;
            default: return null;
        }
        if (!node.Supports(CommandClasses.UserCode, command.EndpointIndex) || IsAwaited(command, outer)) return null;
        var api = new AccessControlApi(this, node, command.EndpointIndex);
        if (api.UsesUserCredentialCc) return null;
        if (command is NotificationReport) return api.StateOfUserCodes();
        var maxUsers = node.GetValue(UserCodeCc.SupportedUsers(command.EndpointIndex)) is { } n ? Cch.ToInt(n) : ushort.MaxValue;
        // User 0 is no user: keypads report unknown codes and tags with it.
        return [.. users.Where(id => id >= 1 && id <= maxUsers).Distinct().Select(api.StateOfUserCode)];
    }

    private const byte AccessControlNotification = 0x06;
    private const byte AllUserCodesDeleted = 0x0C;

    private void RaiseUserCodeChanges(ZWaveNode node, CommandClass command, IReadOnlyList<AccessControlApi.UserCodeState> before)
    {
        var ep = command.EndpointIndex;
        var api = new AccessControlApi(this, node, ep);
        if (command is NotificationReport)
        {
            if (before.Count == 0 || IsChangingUserCode(node.Id, ep, 0)) return;
            RaiseAccessControlChange(node, ep, new AccessControlChange.UserDeleted(0));
            RaiseAccessControlChange(node, ep, new AccessControlChange.CredentialDeleted(0,
                before.Select(s => s.Credential?.Type).FirstOrDefault(t => t is not null) ?? UserCredentialType.PINCode, 0));
            return;
        }
        foreach (var state in before)
        {
            if (IsChangingUserCode(node.Id, ep, state.UserId)) continue;
            foreach (var change in api.ChangesSince(state).ToList()) RaiseAccessControlChange(node, ep, change);
        }
    }

    /// <summary>
    /// Adds the stored status and code of the user to a notification event that names one, when
    /// <see cref="ZWaveDriverOptions.LookupUserIdInNotificationEvents"/> is on.
    /// </summary>
    private ValueUpdate WithUserCode(ZWaveNode node, ValueUpdate update)
    {
        if (!Options.LookupUserIdInNotificationEvents || !update.IsEvent
            || update.Value is not NotificationEventArgs { Parameters: IReadOnlyDictionary<string, long> parameters } args) return update;
        if (!parameters.TryGetValue("userId", out var userId) && !parameters.TryGetValue("user ID", out userId)) return update;
        if (userId is < 1 or > ushort.MaxValue) return update;
        var ep = update.Id.Endpoint;
        return update with
        {
            Value = args with
            {
                UserIdStatus = node.GetValue(UserCodeCc.UserIdStatusValue((int)userId, ep)) is { } status ? (UserIdStatus)Cch.ToInt(status) : null,
                UserCode = node.GetValue(UserCodeCc.UserCode((int)userId, ep)),
            },
        };
    }
}
