using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using ReportType = CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.UserCredentialCredentialReportType;
using UserReportType = CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.UserCredentialUserReportType;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>A lock with User Credential CC that remembers its users and credentials (zwave-js <c>mockCCBehaviors/UserCredential.ts</c>).</summary>
internal sealed class MockUserCredentialLock
{
    public sealed record User(UserCredentialUserType Type, bool Active, UserCredentialRule Rule, ushort Minutes, UserCredentialNameEncoding Encoding, string Name);

    private readonly Lock _lock = new();

    public MockUserCredentialLock(MockNode node)
    {
        Node = node;
        node.Handler = Handle;
    }

    public static UserCredentialCapability Pin { get; } = new(20, 4, 10, 0, false);

    public MockNode Node { get; }
    public int MaxUsers { get; set; } = 10;
    public bool AdminCodeSupported { get; set; }
    public bool AdminCodeDeactivation { get; set; }
    public string AdminCode { get; set; } = "";
    public List<UserCredentialRule> Rules { get; set; } = [UserCredentialRule.Single];
    public List<UserCredentialUserType> UserTypes { get; set; } = [UserCredentialUserType.General, UserCredentialUserType.NonAccess, UserCredentialUserType.Expiring];
    public SortedDictionary<UserCredentialType, UserCredentialCapability> Types { get; } = new() { [UserCredentialType.PINCode] = Pin };

    /// <summary>The users in the lock.</summary>
    public SortedDictionary<int, User> Users { get; } = [];

    /// <summary>The credentials in the lock.</summary>
    public SortedDictionary<(UserCredentialType Type, int Slot), (int Owner, byte[] Data)> Credentials { get; } = [];

    /// <summary>Answers instead of the lock; null leaves it to the lock, an empty list says nothing.</summary>
    public Func<CommandClass, IEnumerable<CommandClass>?>? Override { get; set; }

    private IEnumerable<CommandClass> Handle(CommandClass command)
    {
        lock (_lock)
        {
            Node.SupervisionAnswer = SupervisionStatus.Success;
            return Override?.Invoke(command) ?? Answer(command);
        }
    }

    private CommandClass[] Answer(CommandClass command) => command switch
    {
        UserCredentialUserCapabilitiesGet => [new UserCredentialUserCapabilitiesReport((ushort)MaxUsers, Rules, 32, false, false, false,
            [UserCredentialNameEncoding.ASCII, UserCredentialNameEncoding.ExtendedASCII, UserCredentialNameEncoding.UTF16BE], UserTypes)],
        UserCredentialCredentialCapabilitiesGet => [new UserCredentialCredentialCapabilitiesReport(false, AdminCodeSupported, AdminCodeDeactivation, [.. Types])],
        UserCredentialKeyLockerCapabilitiesGet => [new UserCredentialKeyLockerCapabilitiesReport([])],
        UserCredentialUserGet g => [Get(g)],
        UserCredentialUserSet s => Set(s),
        UserCredentialCredentialGet g => [Get(g)],
        UserCredentialCredentialSet s => Set(s),
        UserCredentialAssociationSet s => [Assign(s)],
        UserCredentialAdminPinCodeGet => [new UserCredentialAdminPinCodeReport(UserCredentialAdminCodeOperationResult.ResponseToGet, AdminCode)],
        UserCredentialAdminPinCodeSet s => SetAdmin(s.PinCode),
        UserCredentialCredentialLearnStart s => [new UserCredentialCredentialLearnReport(UserCredentialLearnStatus.Started, s.UserId, s.CredentialType, s.CredentialSlot, 0)],
        UserCredentialCredentialLearnCancel => [new UserCredentialCredentialLearnReport(UserCredentialLearnStatus.EndedNotDueToTimeout, 0, UserCredentialType.None, 0, 0)],
        _ => [],
    };

    private T Refused<T>(T report)
    {
        Node.SupervisionAnswer = SupervisionStatus.Fail;
        return report;
    }

    // ── Users ───────────────────────────────────────────────────────────────

    public static UserCredentialUserReport UserReport(UserReportType why, int userId, User? user, ushort? next = null) => new(why,
        user is null ? UserCredentialModifierType.DoesNotExist : UserCredentialModifierType.ZWave, (ushort)(user is null ? 0 : 1), (ushort)userId,
        user?.Type ?? UserCredentialUserType.General, user?.Active ?? false, user?.Rule ?? UserCredentialRule.Single, user?.Minutes ?? 0,
        user?.Encoding ?? UserCredentialNameEncoding.ASCII, user?.Name ?? "", next);

    private UserCredentialUserReport Get(UserCredentialUserGet get)
    {
        var id = get.UserId == 0 ? Users.Keys.FirstOrDefault() : get.UserId;
        return UserReport(UserReportType.ResponseToGet, id, Users.GetValueOrDefault(id), (ushort)(id == 0 ? 0 : Users.Keys.FirstOrDefault(k => k > id)));
    }

    private CommandClass[] Set(UserCredentialUserSet set)
    {
        int id = set.UserId;
        if (set.OperationType == UserCredentialOperationType.Delete)
        {
            foreach (var user in Users.Keys.Where(u => id == 0 || u == id).ToList()) Users.Remove(user);
            foreach (var key in Credentials.Where(c => id == 0 || c.Value.Owner == id).Select(c => c.Key).ToList()) Credentials.Remove(key);
            return [new UserCredentialUserReport(UserReportType.UserDeleted, UserCredentialModifierType.ZWave, 1, (ushort)id, UserCredentialUserType.General,
                false, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, "")];
        }
        if (id == 0 || id > MaxUsers || !UserTypes.Contains(set.UserType!.Value) || !Rules.Contains(set.CredentialRule ?? UserCredentialRule.Single))
            return Refused(Array.Empty<CommandClass>());
        var existing = Users.GetValueOrDefault(id);
        if (set.OperationType == UserCredentialOperationType.Add && existing is not null)
            return [Refused(UserReport(UserReportType.UserAddRejectedLocationOccupied, id, existing))];
        if (set.OperationType == UserCredentialOperationType.Modify && existing is null)
            return [Refused(UserReport(UserReportType.UserModifyRejectedLocationEmpty, id, null))];
        if (set.UserType == UserCredentialUserType.Expiring && set.ExpiringTimeoutMinutes is null or 0)
            return [Refused(UserReport(UserReportType.ZeroExpiringMinutesInvalid, id, existing))];
        var next = new User(set.UserType!.Value, set.Active!.Value, set.CredentialRule ?? UserCredentialRule.Single, set.ExpiringTimeoutMinutes ?? 0,
            set.NameEncoding!.Value, set.UserName is { Length: > 0 } name ? name : $"User-{id}");
        if (next == existing) return [UserReport(UserReportType.UserUnchanged, id, existing)];
        Users[id] = next;
        return [UserReport(existing is null ? UserReportType.UserAdded : UserReportType.UserModified, id, next)];
    }

    // ── Credentials ─────────────────────────────────────────────────────────

    private UserCredentialCredentialReport CredentialReport(ReportType why, int userId, UserCredentialType type, int slot, byte[]? data,
        (UserCredentialType Type, int Slot) next = default)
    {
        var readBack = Types.TryGetValue(type, out var t) && t.MaxCredentialHashLength == 0;
        var exists = data is not null || why == ReportType.CredentialDeleted;
        return new UserCredentialCredentialReport(why, (ushort)userId, type, (ushort)slot, readBack, readBack ? data ?? [] : null,
            exists ? UserCredentialModifierType.ZWave : UserCredentialModifierType.DoesNotExist, (ushort)(exists ? 1 : 0), next.Type, (ushort)next.Slot);
    }

    private UserCredentialCredentialReport Get(UserCredentialCredentialGet get)
    {
        var mine = Credentials.Where(c => get.UserId == 0 || c.Value.Owner == get.UserId).ToList();
        var exact = get.CredentialSlot != 0;
        var hit = mine.Where(c => exact ? c.Key == (get.CredentialType, (int)get.CredentialSlot)
            : get.CredentialType == UserCredentialType.None || c.Key.Type == get.CredentialType).Select(c => ((UserCredentialType Type, int Slot)?)c.Key).FirstOrDefault();
        var at = hit ?? (get.CredentialType, get.CredentialSlot);
        var next = mine.Select(c => c.Key).FirstOrDefault(k => k.CompareTo(at) > 0);
        return hit is null
            ? CredentialReport(ReportType.ResponseToGet, get.UserId, at.Type, at.Slot, null, next)
            : CredentialReport(ReportType.ResponseToGet, Credentials[at].Owner, at.Type, at.Slot, Credentials[at].Data, next);
    }

    private CommandClass[] Set(UserCredentialCredentialSet set)
    {
        int userId = set.UserId, slot = set.CredentialSlot;
        var type = set.CredentialType;
        if (set.OperationType == UserCredentialOperationType.Delete)
        {
            if (slot != 0 && (userId == 0 || type == UserCredentialType.None)) return Refused(Array.Empty<CommandClass>()); // not a valid combination
            foreach (var (key, c) in Credentials.ToList())
                if ((userId == 0 || c.Owner == userId) && (type == UserCredentialType.None || key.Type == type) && (slot == 0 || key.Slot == slot)) Credentials.Remove(key);
            return [CredentialReport(ReportType.CredentialDeleted, userId, type, slot, [])];
        }
        var data = set.CredentialData ?? [];
        if (!Types.TryGetValue(type, out var caps) || slot == 0 || slot > caps.NumberOfCredentialSlots || data.Length < caps.MinCredentialLength || data.Length > caps.MaxCredentialLength)
            return Refused(Array.Empty<CommandClass>());
        if (!Users.ContainsKey(userId)) return [Refused(CredentialReport(ReportType.WrongUserUniqueIdentifier, userId, type, slot, null))];
        var occupied = Credentials.TryGetValue((type, slot), out var old);
        if (set.OperationType == UserCredentialOperationType.Add && occupied)
            return [Refused(CredentialReport(ReportType.CredentialAddRejectedLocationOccupied, old.Owner, type, slot, old.Data))];
        if (set.OperationType == UserCredentialOperationType.Modify)
        {
            if (!occupied) return [Refused(CredentialReport(ReportType.CredentialModifyRejectedLocationEmpty, userId, type, slot, null))];
            if (old.Owner != userId) return [Refused(CredentialReport(ReportType.WrongUserUniqueIdentifier, old.Owner, type, slot, old.Data))];
        }
        var mine = occupied ? old.Data : null;
        if (Credentials.Any(c => c.Key.Type == type && c.Key.Slot != slot && c.Value.Data.AsSpan().SequenceEqual(data)))
            return [Refused(CredentialReport(ReportType.DuplicateCredential, userId, type, slot, mine))];
        if (type == UserCredentialType.PINCode && AdminCode.Length > 0 && UserCodes.ToBytes(AdminCode).AsSpan().SequenceEqual(data))
            return [Refused(CredentialReport(ReportType.DuplicateAdminPINCode, userId, type, slot, mine))];
        if (mine is not null && mine.AsSpan().SequenceEqual(data)) return [CredentialReport(ReportType.CredentialUnchanged, userId, type, slot, mine)];
        Credentials[(type, slot)] = (userId, data);
        return [CredentialReport(occupied ? ReportType.CredentialModified : ReportType.CredentialAdded, userId, type, slot, data)];
    }

    private UserCredentialAssociationReport Assign(UserCredentialAssociationSet set)
    {
        var key = (set.CredentialType, (int)set.CredentialSlot);
        byte status = !Types.TryGetValue(set.CredentialType, out var caps) ? (byte)1
            : set.CredentialSlot == 0 || set.CredentialSlot > caps.NumberOfCredentialSlots ? (byte)2
            : !Credentials.TryGetValue(key, out var credential) ? (byte)3
            : set.DestinationUserId == 0 || set.DestinationUserId > MaxUsers ? (byte)4
            : !Users.ContainsKey(set.DestinationUserId) ? (byte)5 : (byte)0;
        if (status == 0) Credentials[key] = (set.DestinationUserId, Credentials[key].Data);
        else Node.SupervisionAnswer = SupervisionStatus.Fail;
        return new UserCredentialAssociationReport(set.CredentialType, set.CredentialSlot, set.DestinationUserId, status);
    }

    private CommandClass[] SetAdmin(string code)
    {
        if (!AdminCodeSupported || (code.Length == 0 && !AdminCodeDeactivation)) return Refused(Array.Empty<CommandClass>());
        if (Credentials.Any(c => c.Key.Type == UserCredentialType.PINCode && c.Value.Data.AsSpan().SequenceEqual(UserCodes.ToBytes(code))))
            return [Refused(new UserCredentialAdminPinCodeReport(UserCredentialAdminCodeOperationResult.FailDuplicateCredential, AdminCode))];
        var result = code == AdminCode ? UserCredentialAdminCodeOperationResult.Unmodified : UserCredentialAdminCodeOperationResult.Modified;
        AdminCode = code;
        return [new UserCredentialAdminPinCodeReport(result, code)];
    }
}
