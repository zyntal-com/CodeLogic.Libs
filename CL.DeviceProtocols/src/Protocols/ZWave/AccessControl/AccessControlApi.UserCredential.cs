using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.AccessControl;

// Users and credentials over User Credential CC. The device answers every change with a report, whose values the driver has
// stored by the time it is here; Announce raises the events for it.
public sealed partial class AccessControlApi
{
    /// <summary>
    /// Sends a command that is answered with a report. Null when the node took it but did not answer; an error when it could not
    /// be sent.
    /// </summary>
    private async Task<Result<TReport?>> AskAsync<TReport>(CcGet<TReport> command, TimeSpan? timeout, CancellationToken ct) where TReport : CommandClass
    {
        var r = await _driver.GetAsync(Address(command), new SendCommandOptions { ReportTimeout = timeout }, ct).ConfigureAwait(false);
        if (r.IsFailure) return IsNoAnswer(r.Error!) ? Result<TReport?>.Success(null) : r.Error!;
        _driver.AnnounceAccessControlReport(Node, r.Value!);
        return r.Value;
    }

    // ── Users ───────────────────────────────────────────────────────────────

    internal static UserData ToUser(UserCredentialUserReport report) => new(report.UserId, report.Active, report.UserType,
        report.UserName.Length > 0 ? report.UserName : null, report.CredentialRule, report.ExpiringTimeoutMinutes > 0 ? report.ExpiringTimeoutMinutes : null);

    private static bool Exists(UserCredentialUserReport report) => report.UserId != 0 && report.ModifierType != UserCredentialModifierType.DoesNotExist;

    private UserData? StoredUserU3c(int userId)
    {
        if (StoredInt(UserCredentialCc.UserType(userId, Endpoint)) is not { } type) return null;
        return new UserData(userId,
            Stored(UserCredentialCc.UserActive(userId, Endpoint)) is true,
            (UserCredentialUserType)type,
            Stored(UserCredentialCc.UserName(userId, Endpoint)) is string { Length: > 0 } name ? name : null,
            (UserCredentialRule?)StoredInt(UserCredentialCc.CredentialRule(userId, Endpoint)),
            StoredInt(UserCredentialCc.ExpiringTimeoutMinutes(userId, Endpoint)) is > 0 and var minutes ? minutes : null);
    }

    private async Task<Result<UserData?>> GetUserU3cAsync(int userId, CancellationToken ct)
    {
        var r = await GetAsync(new UserCredentialUserGet((ushort)userId), ct).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return Result<UserData?>.Success(Exists(r.Value!) ? ToUser(r.Value!) : null);
    }

    private async Task<Result<IReadOnlyList<UserData>>> GetUsersU3cAsync(CancellationToken ct)
    {
        var users = new List<UserData>();
        var asked = new HashSet<int>();
        var nextUserId = 0; // asks for the first one
        var reachedEnd = false;
        Error? error = null;
        // A device that sends us around in circles must not keep us forever.
        while (asked.Add(nextUserId))
        {
            var r = await GetAsync(new UserCredentialUserGet((ushort)nextUserId), ct).ConfigureAwait(false);
            if (r.IsFailure)
            {
                error = r.Error!;
                break;
            }
            // One that was deleted meanwhile still says who comes next. User 0: there are none.
            if (Exists(r.Value!)) users.Add(ToUser(r.Value!));
            nextUserId = r.Value!.UserId == 0 ? 0 : r.Value.NextUserId ?? 0;
            if (nextUserId != 0) continue;
            reachedEnd = true;
            break;
        }
        ForgetUnreportedUsers(users, reachedEnd);
        return error is null ? users : error;
    }

    /// <summary>
    /// Forgets the stored users the device did not report, with their credentials. Those after the last reported one only when
    /// the device's list was read to its end.
    /// </summary>
    private void ForgetUnreportedUsers(List<UserData> users, bool reachedEnd)
    {
        // Owners of credentials count as users too, so credentials without a user go as well. Owner 0 is no user.
        var credentials = StoredKeys(CommandClasses.UserCredential, "credentialOwner")
            .ToLookup(key => StoredInt(UserCredentialCc.CredentialOwner(TypeOf(key), SlotOf(key), Endpoint)) ?? 0);
        var known = StoredKeys(CommandClasses.UserCredential, "userType").Concat(credentials.Select(g => g.Key)).Where(id => id > 0).ToHashSet();
        var reported = users.Select(u => u.UserId).ToHashSet();
        var last = users.Count > 0 ? users[^1].UserId : 0;
        foreach (var userId in known)
        {
            if (reported.Contains(userId) || (!reachedEnd && userId > last)) continue;
            Forget(UserCredentialCc.UserValueIds(userId, Endpoint));
            // Without the checksum the next refresh reads everything again.
            Forget([UserCredentialCc.AllUsersChecksum(Endpoint)]);
            ForgetCredentials(userId, credentials[userId], 0, int.MaxValue);
        }
    }

    private async Task<Result<SetUserResult>> SetUserU3cAsync(int userId, SetUserOptions options, UserData? existing,
        UserCredentialOperationType operation, CancellationToken ct)
    {
        var type = options.UserType ?? existing?.UserType ?? UserCredentialUserType.General;
        ushort? minutes = null;
        if (type == UserCredentialUserType.Expiring)
        {
            var wanted = options.ExpiringTimeoutMinutes ?? existing?.ExpiringTimeoutMinutes ?? 0;
            if (wanted is < 0 or > ushort.MaxValue) return Invalid("A user can expire after 1 to 65535 minutes.");
            minutes = (ushort)wanted; // 0 is refused by the device
        }
        var name = options.UserName ?? existing?.UserName ?? "";
        var encodings = StoredEnums<UserCredentialNameEncoding>(UserCredentialCc.SupportedUserNameEncodings(Endpoint))
            ?? [UserCredentialNameEncoding.ASCII, UserCredentialNameEncoding.ExtendedASCII, UserCredentialNameEncoding.UTF16BE];
        if (UserCredentialCc.ChooseNameEncoding(name, encodings) is not { } encoding)
            return Invalid($"Node {Node.Id} has no encoding for all characters of the user name.");
        if (UserCredentialCc.EncodeName(encoding, name).Length > byte.MaxValue) return Invalid("The user name is too long.");

        var r = await AskAsync(new UserCredentialUserSet(operation, (ushort)userId, type, options.Active ?? existing?.Active ?? true,
            options.CredentialRule ?? existing?.CredentialRule, minutes, encoding, name), null, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : ToResult(r.Value?.ReportType);
    }

    private async Task<Result<SetUserResult>> DeleteUsersU3cAsync(int userId, CancellationToken ct)
    {
        var r = await AskAsync(new UserCredentialUserSet(UserCredentialOperationType.Delete, (ushort)userId),
            userId == 0 ? BulkDeleteTimeout : null, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : ToResult(r.Value?.ReportType);
    }

    private static SetUserResult ToResult(UserCredentialUserReportType? report) => report switch
    {
        UserCredentialUserReportType.UserAdded or UserCredentialUserReportType.UserModified or UserCredentialUserReportType.UserDeleted
            or UserCredentialUserReportType.UserUnchanged => SetUserResult.Ok,
        UserCredentialUserReportType.UserAddRejectedLocationOccupied => SetUserResult.AddRejectedLocationOccupied,
        UserCredentialUserReportType.UserModifyRejectedLocationEmpty => SetUserResult.ModifyRejectedLocationEmpty,
        _ => SetUserResult.ErrorUnknown,
    };

    // ── Credentials ─────────────────────────────────────────────────────────

    // Credentials are ordered by type, then slot: the key their values are stored with.
    private static int KeyOf(int type, int slot) => (type << 16) | slot;
    private static UserCredentialType TypeOf(int key) => (UserCredentialType)(byte)(key >> 16);
    private static int SlotOf(int key) => key & 0xFFFF;

    private static CredentialData? ToCredential(UserCredentialCredentialReport report) =>
        report.CredentialSlot == 0 || report.ModifierType == UserCredentialModifierType.DoesNotExist
            ? null
            : new CredentialData(report.UserId, report.CredentialType, report.CredentialSlot, DataOf(report));

    internal static CredentialValue? DataOf(UserCredentialCredentialReport report) =>
        report.CredentialData is { } data ? CredentialValue.FromStored(UserCredentialCc.NormalizeCredentialData(report.CredentialType, data)) : null;

    private static byte[] Encode(UserCredentialType type, CredentialValue data) =>
        data.Text is { } text ? UserCredentialCc.EncodeCredentialData(type, text) : data.Bytes!;

    // The device checks the rest; what does not fit in the command would arrive as something else.
    private Error? CheckCredential(UserCredentialType type, CredentialValue data)
    {
        try
        {
            var length = Encode(type, data).Length;
            if (length is < 1 or > byte.MaxValue) return Invalid("A credential must have 1 to 255 bytes.");
            return type == UserCredentialType.Password && length % 2 != 0 ? Invalid("A password must have an even number of bytes (UTF-16).") : null;
        }
        catch (EncoderFallbackException)
        {
            return Invalid("The credential contains invalid characters.");
        }
    }

    // Without read-back the device never gives the data out; the slot is taken all the same.
    private CredentialData? StoredCredentialU3c(UserCredentialType type, int slot) =>
        StoredInt(UserCredentialCc.CredentialOwner(type, slot, Endpoint)) is { } owner
            ? new CredentialData(owner, type, slot, CredentialValue.FromStored(Stored(UserCredentialCc.Credential(type, slot, Endpoint))))
            : null;

    private IEnumerable<CredentialData> StoredCredentialsU3c() =>
        StoredKeys(CommandClasses.UserCredential, "credentialOwner").Order()
            .Select(key => StoredCredentialU3c(TypeOf(key), SlotOf(key))).OfType<CredentialData>();

    /// <summary>Forgets stored credentials with a key in [<paramref name="from"/>, <paramref name="to"/>) of a user (0: every user).</summary>
    private void ForgetCredentials(int userId, IEnumerable<int> keys, int from, int to)
    {
        foreach (var key in keys)
        {
            if (key < from || key >= to) continue;
            // The owner may have changed since the keys were listed.
            if (StoredInt(UserCredentialCc.CredentialOwner(TypeOf(key), SlotOf(key), Endpoint)) is not { } owner) continue;
            if (userId != 0 && owner != userId) continue;
            Forget(UserCredentialCc.CredentialValueIds(TypeOf(key), SlotOf(key), Endpoint));
        }
    }

    private async Task<Result<CredentialData?>> GetCredentialU3cAsync(UserCredentialType type, int slot, CancellationToken ct)
    {
        var r = await GetAsync(new UserCredentialCredentialGet(0, type, (ushort)slot), ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result<CredentialData?>.Success(ToCredential(r.Value!));
    }

    /// <summary>
    /// Reads the credentials of a user (0: every user), one after the other: each report names the next credential. Stored
    /// credentials in the gaps between them are gone and forgotten.
    /// </summary>
    private async Task<Result<IReadOnlyList<CredentialData>>> WalkCredentialsAsync(int userId, UserCredentialType? only, CancellationToken ct)
    {
        var credentials = new List<CredentialData>();
        var start = KeyOf((int)(only ?? UserCredentialType.None), 0);
        var end = KeyOf(only is { } o ? (int)o + 1 : 0x100, 0);
        HashSet<int>? stored = null;
        void ForgetGap(int from, int to) =>
            ForgetCredentials(userId, stored ??= [.. StoredKeys(CommandClasses.UserCredential, "credentialOwner")], from, to);

        var asked = new HashSet<int>();
        var query = start;
        while (asked.Add(query)) // a device that sends us around in circles must not keep us forever
        {
            var r = await GetAsync(new UserCredentialCredentialGet((ushort)userId, TypeOf(query), (ushort)SlotOf(query)), ct).ConfigureAwait(false);
            if (r.IsFailure) return r.Error!;
            var report = r.Value!;
            var credential = ToCredential(report);
            if (credential is null && credentials.Count == 0)
            {
                ForgetGap(start, end); // there are none at all
                break;
            }
            // One that was deleted meanwhile still says which comes next (CC:0083.01.0C.11.016/.017).
            if (credential is null && report.CredentialSlot == 0) break;
            if (only is { } type && report.CredentialType != type) break; // some devices go on with another type

            var key = KeyOf((int)report.CredentialType, report.CredentialSlot);
            if (credential is not null)
            {
                if (credentials.Count == 0) ForgetGap(start, key);
                stored?.Add(key); // its report just stored it
                credentials.Add(credential);
            }

            var next = KeyOf((int)(report.NextCredentialType ?? UserCredentialType.None), report.NextCredentialSlot ?? 0);
            if (next == 0)
            {
                ForgetGap(key + 1, end);
                break;
            }
            // The next one may be of another type (CC:0083.01.0C.11.024/.025).
            if (only is { } wanted && TypeOf(next) != wanted)
            {
                if (TypeOf(next) > wanted) ForgetGap(key + 1, end);
                break;
            }
            ForgetGap(key + 1, next);
            query = next;
        }
        return credentials;
    }

    private async Task<Result<SetCredentialResult>> SetCredentialU3cAsync(int userId, UserCredentialType type, int slot, CredentialValue data, CancellationToken ct)
    {
        var operation = StoredCredentialU3c(type, slot)?.UserId == userId ? UserCredentialOperationType.Modify : UserCredentialOperationType.Add;
        var r = await AskAsync(new UserCredentialCredentialSet((ushort)userId, type, (ushort)slot, operation, Encode(type, data)), null, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : ToResult(r.Value?.ReportType);
    }

    private async Task<Result<SetCredentialResult>> DeleteCredentialsU3cAsync(int userId, UserCredentialType type, int slot, TimeSpan? timeout, CancellationToken ct)
    {
        var r = await AskAsync(new UserCredentialCredentialSet((ushort)userId, type, (ushort)slot, UserCredentialOperationType.Delete), timeout, ct)
            .ConfigureAwait(false);
        return r.IsFailure ? r.Error! : ToResult(r.Value?.ReportType);
    }

    private static SetCredentialResult ToResult(UserCredentialCredentialReportType? report) => report switch
    {
        UserCredentialCredentialReportType.CredentialAdded or UserCredentialCredentialReportType.CredentialModified
            or UserCredentialCredentialReportType.CredentialDeleted or UserCredentialCredentialReportType.CredentialUnchanged => SetCredentialResult.Ok,
        UserCredentialCredentialReportType.CredentialAddRejectedLocationOccupied => SetCredentialResult.AddRejectedLocationOccupied,
        UserCredentialCredentialReportType.CredentialModifyRejectedLocationEmpty => SetCredentialResult.ModifyRejectedLocationEmpty,
        UserCredentialCredentialReportType.DuplicateCredential => SetCredentialResult.DuplicateCredential,
        UserCredentialCredentialReportType.ManufacturerSecurityRules => SetCredentialResult.ManufacturerSecurityRules,
        UserCredentialCredentialReportType.DuplicateAdminPINCode => SetCredentialResult.DuplicateAdminPinCode,
        UserCredentialCredentialReportType.WrongUserUniqueIdentifier => SetCredentialResult.WrongUserUniqueIdentifier,
        _ => SetCredentialResult.ErrorUnknown,
    };

    private async Task<Result<AssignCredentialResult>> AssignCredentialU3cAsync(UserCredentialType type, int slot, int destinationUserId, CancellationToken ct)
    {
        var r = await AskAsync(new UserCredentialAssociationSet(type, (ushort)slot, (ushort)destinationUserId), null, ct).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value?.Status switch
        {
            0x00 => AssignCredentialResult.Ok,
            0x01 or 0x02 or 0x03 => AssignCredentialResult.InvalidCredential, // type invalid, slot invalid, slot empty
            0x04 or 0x05 => AssignCredentialResult.InvalidUser, // user invalid, user does not exist
            _ => AssignCredentialResult.ErrorUnknown,
        };
    }

    private async Task<Result> SetAdminCodeU3cAsync(string code, CancellationToken ct)
    {
        if (code.Length == 0)
        {
            // The device may ignore it otherwise (CC:0083.01.1A.13.003).
            if (Stored(UserCredentialCc.SupportsAdminCodeDeactivation(Endpoint)) is false) return NotSupported("turning the admin code off");
        }
        else if (code.Length > 15 || !UserCodes.IsPrintableAscii(code))
        {
            return Invalid("The admin code can have at most 15 ASCII characters.");
        }
        var sent = await SendAsync(new UserCredentialAdminPinCodeSet(code), ct).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        // The device's own report stores it too, when it sends one.
        if (sent.Value is not null) _driver.StoreValue(Node, new ValueUpdate(UserCredentialCc.AdminPinCode(Endpoint), code), Nodes.ValueSource.Set);
        return Result.Success();
    }
}
