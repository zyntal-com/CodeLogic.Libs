using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.AccessControl;

// Users and credentials over User Code CC: user N is the code in slot N. The status of the slot carries whether the user is
// active, and "messaging" (reported, but opens nothing) stands for a non-access user.
public sealed partial class AccessControlApi
{
    private const int MinCodeLength = 4;
    private const int MaxCodeLength = 10;

    /// <summary>What became of a User Code Set.</summary>
    private enum Written
    {
        /// <summary>The device confirmed it (Supervision).</summary>
        Confirmed,
        /// <summary>The device refused it (Supervision).</summary>
        Refused,
        /// <summary>The device received it, no more is known.</summary>
        Unconfirmed,
        /// <summary>The device should have confirmed it but did not, or was too busy to take it.</summary>
        Silent,
    }

    // An unknown version counts as 1, unless the capabilities (version 2 only) are known.
    private byte UserCodeVersion => Node.GetVersion(CommandClasses.UserCode, Endpoint) is > 0 and var version ? version
        : Stored(UserCodeCc.SupportedAsciiChars(Endpoint)) is not null ? (byte)2 : (byte)1;

    /// <summary>
    /// The one credential type of the device: passwords when its codes may contain anything but digits, else PIN codes (also while
    /// that is not known, as for version 1).
    /// </summary>
    private UserCredentialType UserCodeType =>
        Stored(UserCodeCc.SupportedAsciiChars(Endpoint)) is string chars && chars.Any(c => !char.IsAsciiDigit(c))
            ? UserCredentialType.Password
            : UserCredentialType.PINCode;

    private Error? CheckUserCodeType(UserCredentialType type) =>
        type == UserCodeType ? null : Invalid($"Credential type {type} is not supported by node {Node.Id}.");

    // ── Reading ─────────────────────────────────────────────────────────────

    private static UserData? ToUser(int userId, UserIdStatus status) => status switch
    {
        // Passage mode is a code that keeps the door open: not a user.
        UserIdStatus.Available or UserIdStatus.StatusNotAvailable or UserIdStatus.PassageMode => null,
        UserIdStatus.Disabled => new UserData(userId, false, UserCredentialUserType.General),
        UserIdStatus.Messaging => new UserData(userId, true, UserCredentialUserType.NonAccess),
        _ => new UserData(userId, true, UserCredentialUserType.General),
    };

    private static bool IsEmpty(UserIdStatus status) => status is UserIdStatus.Available or UserIdStatus.StatusNotAvailable;

    private CredentialData? ToCredential(UserCodeEntry entry) =>
        IsEmpty(entry.UserIdStatus) ? null : new CredentialData(entry.UserId, UserCodeType, entry.UserId, CredentialValue.FromStored(entry.UserCode));

    private UserIdStatus? StoredStatus(int userId) => (UserIdStatus?)StoredInt(UserCodeCc.UserIdStatusValue(userId, Endpoint));

    private UserData? StoredUserUc(int userId) => StoredStatus(userId) is { } status ? ToUser(userId, status) : null;

    private CredentialData? StoredCredentialUc(UserCredentialType type, int userId) =>
        type == UserCodeType && StoredStatus(userId) is { } status && !IsEmpty(status)
        && CredentialValue.FromStored(Stored(UserCodeCc.UserCode(userId, Endpoint))) is { } code
            ? new CredentialData(userId, type, userId, code)
            : null;

    private IEnumerable<int> StoredUserCodeIds()
    {
        var maxUsers = StoredInt(UserCodeCc.SupportedUsers(Endpoint)) ?? 0;
        return StoredKeys(CommandClasses.UserCode, "userIdStatus").Where(id => id >= 1 && id <= maxUsers).Order();
    }

    private async Task<Result> ReadUserCodeCapabilitiesAsync(CancellationToken ct)
    {
        if (UserCodeVersion >= 2)
        {
            var capabilities = await GetAsync(new UserCodeCapabilitiesGet(), ct).ConfigureAwait(false);
            if (capabilities.IsFailure) return capabilities.Error!;
        }
        return (await GetAsync(new UserCodeUsersNumberGet(), ct).ConfigureAwait(false)).ToResult();
    }

    private async Task<Result<UserCodeEntry>> ReadUserCodeAsync(int userId, CancellationToken ct)
    {
        // A code used at the keypad meanwhile can be reported for another user: ask again then.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (userId > byte.MaxValue)
            {
                var extended = await GetAsync(new UserCodeExtendedUserCodeGet(userId), ct).ConfigureAwait(false);
                if (extended.IsFailure) return extended.Error!;
                if (extended.Value!.UserCodes.FirstOrDefault(c => c.UserId == userId) is { } entry) return entry;
            }
            else
            {
                var report = await GetAsync(new UserCodeGet((byte)userId), ct).ConfigureAwait(false);
                if (report.IsFailure) return report.Error!;
                if (report.Value!.UserId == userId) return new UserCodeEntry(userId, report.Value.UserIdStatus, report.Value.UserCode);
            }
        }
        return Error.Timeout(DeviceProtocolsErrors.Timeout, $"Node {Node.Id} did not report user {userId}.");
    }

    /// <summary>Reads every slot, several per report when the device can.</summary>
    private async Task<Result<List<UserCodeEntry>>> ReadUserCodesAsync(CancellationToken ct)
    {
        var number = await GetAsync(new UserCodeUsersNumberGet(), ct).ConfigureAwait(false);
        if (number.IsFailure) return number.Error!;
        var maxUsers = number.Value!.SupportedUsers;
        var entries = new List<UserCodeEntry>();

        if (Stored(UserCodeCc.SupportsMultipleUserCodeReport(Endpoint)) is true)
        {
            var userId = 1;
            while (userId > 0 && userId <= maxUsers)
            {
                var r = await GetAsync(new UserCodeExtendedUserCodeGet(userId, reportMore: true), ct).ConfigureAwait(false);
                if (r.IsFailure) return r.Error!;
                entries.AddRange(r.Value!.UserCodes);
                if (r.Value.NextUserId <= userId)
                {
                    // At the end (not with a device that goes around in circles): a slot that was not reported is empty, also when
                    // its code was removed at the keypad without a report.
                    if (r.Value.NextUserId == 0)
                    {
                        var reported = entries.Select(e => e.UserId).ToHashSet();
                        foreach (var gone in StoredUserCodeIds().Where(id => !reported.Contains(id) && StoredStatus(id) is { } s && !IsEmpty(s)).ToList())
                            StoreCleared(gone);
                    }
                    break;
                }
                userId = r.Value.NextUserId;
            }
            return entries;
        }

        Error? silent = null;
        for (var userId = 1; userId <= maxUsers; userId++)
        {
            var r = await ReadUserCodeAsync(userId, ct).ConfigureAwait(false);
            if (r.IsSuccess) entries.Add(r.Value!);
            else if (!IsNoAnswer(r.Error!)) return r.Error!;
            else silent = r.Error!; // some devices do not answer for every slot
        }
        return entries.Count == 0 && silent is not null ? silent : entries;
    }

    private async Task<Result<UserData?>> GetUserUcAsync(int userId, CancellationToken ct)
    {
        var r = await ReadUserCodeAsync(userId, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result<UserData?>.Success(ToUser(userId, r.Value!.UserIdStatus));
    }

    private async Task<Result<IReadOnlyList<UserData>>> GetUsersUcAsync(CancellationToken ct)
    {
        var r = await ReadUserCodesAsync(ct).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Select(e => ToUser(e.UserId, e.UserIdStatus)).OfType<UserData>().ToList();
    }

    private async Task<Result<CredentialData?>> GetCredentialUcAsync(int userId, CancellationToken ct)
    {
        var r = await ReadUserCodeAsync(userId, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result<CredentialData?>.Success(ToCredential(r.Value!));
    }

    private async Task<Result<IReadOnlyList<CredentialData>>> GetCredentialsUcAsync(CancellationToken ct)
    {
        var r = await ReadUserCodesAsync(ct).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Select(ToCredential).OfType<CredentialData>().ToList();
    }

    // ── Writing ─────────────────────────────────────────────────────────────

    /// <summary>Sends a User Code Set, or its extended form for version 2 (CL:0063.01.31.02.1).</summary>
    /// <param name="userId">The user (0 with status Available: all of them).</param>
    /// <param name="status">The status.</param>
    /// <param name="code">The code; null when clearing.</param>
    /// <param name="ct">Cancels waiting.</param>
    private async Task<Result<Written>> WriteUserCodeAsync(int userId, UserIdStatus status, CredentialValue? code, CancellationToken ct)
    {
        CommandClass command;
        try
        {
            if (code is not null)
            {
                if (code.Length is < MinCodeLength or > MaxCodeLength) return Invalid("A user code must have 4 to 10 characters.");
                if (code.Text is { } text && !UserCodes.IsPrintableAscii(text)) return Invalid("A user code can only have ASCII characters.");
            }
            command = UserCodeCc.SetCode(userId, status, code?.Raw, Node.GetValue, UserCodeVersion, Endpoint);
        }
        catch (ArgumentException ex)
        {
            return Invalid(ex.Message);
        }
        var sent = await SendAsync(command, ct).ConfigureAwait(false);
        if (sent.IsSuccess) return sent.Value is null ? Written.Unconfirmed : Written.Confirmed;
        return sent.Error!.Code switch
        {
            ZWaveErrors.SupervisionFailed => Written.Refused,
            DeviceProtocolsErrors.Timeout => Written.Silent,
            _ => sent.Error!,
        };
    }

    /// <summary>
    /// The slot as the device reports it after a change; null when that could not be read, for whatever reason. The change was sent
    /// by then, so a failure here is not an error of the call: what the lock holds is simply not known.
    /// </summary>
    private async Task<Result<UserCodeEntry?>> ReadBackAsync(int userId, CancellationToken ct)
    {
        var r = await ReadUserCodeAsync(userId, ct).ConfigureAwait(false);
        return r.IsSuccess ? r.Value : Result<UserCodeEntry?>.Success(null);
    }

    // Trailing zero bytes are padding and get lost when a code is read.
    private static bool SameCode(CredentialValue expected, object? actual) => actual switch
    {
        null => false,
        string text when expected.Text is { } wanted => text == wanted,
        _ => UserCodes.ToBytes(actual).AsSpan().TrimEnd((byte)0).SequenceEqual(UserCodes.ToBytes(expected.Raw).AsSpan().TrimEnd((byte)0)),
    };

    /// <summary>Whether a code read from a version 1 device is a placeholder ("******"): some of them hide the codes.</summary>
    private bool IsHidden(object? code) => UserCodeVersion == 1 && code is string { Length: > 0 } text && !text.AsSpan().ContainsAnyExcept('*');

    /// <summary>Whether a slot holds what was written, after reading it back when the device did not confirm it.</summary>
    /// <returns>Whether it is stored, and what the device reported (null: it was not asked or did not answer).</returns>
    private async Task<Result<(bool Stored, UserIdStatus? Found)>> VerifyCodeAsync(Written written, int userId, UserIdStatus status, CredentialValue code,
        CancellationToken ct)
    {
        if (written == Written.Confirmed)
        {
            StoreUserCode(userId, status, code);
            return (true, null);
        }
        var read = await ReadBackAsync(userId, ct).ConfigureAwait(false);
        if (read.IsFailure) return read.Error!;
        if (read.Value is not { } entry) return (false, null);
        // A hidden code cannot be compared (CC:0063.01.00.32.002). After a refusal it is the old one, so it proves nothing then.
        var same = SameCode(code, entry.UserCode) || (written != Written.Refused && IsHidden(entry.UserCode));
        return (entry.UserIdStatus == status && same, entry.UserIdStatus);
    }

    /// <summary>Whether a slot is empty after clearing it. A device that refuses to clear an empty slot is right too.</summary>
    private async Task<Result<bool>> ClearUserCodeAsync(int userId, CancellationToken ct)
    {
        var written = await WriteUserCodeAsync(userId, UserIdStatus.Available, null, ct).ConfigureAwait(false);
        if (written.IsFailure) return written.Error!;
        if (written.Value != Written.Confirmed)
        {
            var read = await ReadBackAsync(userId, ct).ConfigureAwait(false);
            if (read.IsFailure) return read.Error!;
            if (read.Value?.UserIdStatus != UserIdStatus.Available) return false;
        }
        StoreCleared(userId);
        return true;
    }

    /// <summary>
    /// Clears every slot. Reading them all back would take too long: without a confirmation, one slot that was known to hold a code
    /// is read back, and when none was known it counts as done.
    /// </summary>
    private async Task<Result<bool>> ClearUserCodesAsync(CancellationToken ct)
    {
        using var mine = _driver.BeginUserCodeChange(Node.Id, Endpoint, 0);
        int? occupied = StoredUserCodeIds().Where(id => StoredStatus(id) is { } s && !IsEmpty(s)).Select(id => (int?)id).FirstOrDefault();
        var written = await WriteUserCodeAsync(0, UserIdStatus.Available, null, ct).ConfigureAwait(false);
        if (written.IsFailure) return written.Error!;
        if (written.Value is Written.Refused or Written.Silent) return false;
        if (written.Value == Written.Unconfirmed && occupied is { } check)
        {
            var read = await ReadBackAsync(check, ct).ConfigureAwait(false);
            if (read.Value is not { } entry || !IsEmpty(entry.UserIdStatus)) return false; // still there, or not known
        }
        StoreCleared(null);
        return true;
    }

    // A confirmed change is not reported back, so it is stored here.
    private void StoreUserCode(int userId, UserIdStatus status, CredentialValue code)
    {
        foreach (var update in UserCodeCc.PersistUserCode(Endpoint, userId, status, code.Raw, UserCodeVersion, Node.GetValue).ToList())
            _driver.StoreValue(Node, update, ValueSource.Set);
    }

    /// <summary>Marks the stored slots as empty: all of them, or one.</summary>
    private void StoreCleared(int? userId)
    {
        foreach (var (id, value) in Node.Values.ToList())
        {
            if (value is null || id.CommandClass != CommandClasses.UserCode || id.Endpoint != Endpoint || (userId is not null && id.KeyAsInt() != userId)) continue;
            if (id.Property == "userIdStatus" && StoredInt(id) != (int)UserIdStatus.Available)
                _driver.StoreValue(Node, new ValueUpdate(id, (int)UserIdStatus.Available), ValueSource.Set);
            else if (id.Property == "userCode" && value is not "")
                _driver.StoreValue(Node, new ValueUpdate(id, ""), ValueSource.Set);
        }
    }

    // What the device cannot do must not turn into an ordinary user that opens the door.
    private Error? CheckUserOptions(UserCredentialUserType type, SetUserOptions options)
    {
        var statuses = StoredEnums<UserIdStatus>(UserCodeCc.SupportedUserIdStatuses(Endpoint)) ?? UserCodeCc.DefaultUserIdStatuses(UserCodeVersion);
        if (type != UserCredentialUserType.General && !(type == UserCredentialUserType.NonAccess && statuses.Contains(UserIdStatus.Messaging)))
            return Invalid($"User type {type} is not supported by node {Node.Id}.");
        return options.CredentialRule is null or UserCredentialRule.Single
            ? null
            : Invalid($"Credential rule {options.CredentialRule} is not supported by node {Node.Id}.");
    }

    private static UserIdStatus StatusOf(bool active, UserCredentialUserType type) =>
        !active ? UserIdStatus.Disabled : type == UserCredentialUserType.NonAccess ? UserIdStatus.Messaging : UserIdStatus.Enabled;

    private async Task<Result<AddUserResult>> AddUserUcAsync(int userId, SetUserOptions options, NewCredential? credential, CancellationToken ct)
    {
        if (credential is null) return Invalid($"Node {Node.Id} stores users and codes together: adding a user needs a credential.");
        if (credential.Slot != userId) return Invalid($"Node {Node.Id} stores users and codes together: the credential slot must equal the user ID.");
        var active = options.Active ?? true;
        var type = options.UserType ?? UserCredentialUserType.General;
        if ((CheckUserCodeType(credential.Type) ?? CheckUserOptions(type, options)) is { } bad) return bad;

        using var mine = _driver.BeginUserCodeChange(Node.Id, Endpoint, userId);
        var status = StatusOf(active, type);
        var written = await WriteUserCodeAsync(userId, status, credential.Data, ct).ConfigureAwait(false);
        if (written.IsFailure) return written.Error!;
        var verified = await VerifyCodeAsync(written.Value, userId, status, credential.Data, ct).ConfigureAwait(false);
        if (verified.IsFailure) return verified.Error!;
        if (!verified.Value.Stored) return new AddUserResult(SetUserResult.ErrorUnknown, SetCredentialResult.ErrorUnknown);
        Raise(new AccessControlChange.UserAdded(new UserData(userId, active, type)));
        Raise(new AccessControlChange.CredentialAdded(new CredentialData(userId, credential.Type, userId, credential.Data)));
        return new AddUserResult(SetUserResult.Ok, SetCredentialResult.Ok);
    }

    private async Task<Result<SetUserResult>> SetUserUcAsync(int userId, SetUserOptions options, CancellationToken ct)
    {
        var existing = StoredUserUc(userId);
        var active = options.Active ?? existing?.Active ?? true;
        var type = options.UserType ?? existing?.UserType ?? UserCredentialUserType.General;
        if (CheckUserOptions(type, options) is { } bad) return bad;

        // The status can only be sent together with the code.
        if (CredentialValue.FromStored(Stored(UserCodeCc.UserCode(userId, Endpoint))) is not { Length: > 0 } code)
            return Invalid($"The code of user {userId} is not known, and node {Node.Id} stores users and codes together. Use AddUserAsync with a credential.");
        if (IsHidden(code.Raw))
            return Invalid($"Node {Node.Id} hides its codes, so the code of user {userId} is not known. Use AddUserAsync with a credential.");

        using var mine = _driver.BeginUserCodeChange(Node.Id, Endpoint, userId);
        var status = StatusOf(active, type);
        var written = await WriteUserCodeAsync(userId, status, code, ct).ConfigureAwait(false);
        if (written.IsFailure) return written.Error!;
        if (written.Value == Written.Confirmed)
        {
            StoreUserCode(userId, status, code);
        }
        else
        {
            var read = await ReadBackAsync(userId, ct).ConfigureAwait(false);
            if (read.IsFailure) return read.Error!;
            if (read.Value?.UserIdStatus != status)
            {
                return written.Value == Written.Refused && read.Value?.UserIdStatus == UserIdStatus.Available
                    ? SetUserResult.ModifyRejectedLocationEmpty
                    : SetUserResult.ErrorUnknown;
            }
        }
        var user = new UserData(userId, active, type);
        Raise(existing is null ? new AccessControlChange.UserAdded(user) : new AccessControlChange.UserModified(user));
        return SetUserResult.Ok;
    }

    private async Task<Result<SetCredentialResult>> SetCredentialUcAsync(int userId, UserCredentialType type, CredentialValue data, CancellationToken ct)
    {
        if (CheckUserCodeType(type) is { } bad) return bad;
        var status = StoredStatus(userId) is { } known && !IsEmpty(known) ? known : UserIdStatus.Enabled;
        var existing = StoredCredentialUc(type, userId);

        using var mine = _driver.BeginUserCodeChange(Node.Id, Endpoint, userId);
        var written = await WriteUserCodeAsync(userId, status, data, ct).ConfigureAwait(false);
        if (written.IsFailure) return written.Error!;
        var verified = await VerifyCodeAsync(written.Value, userId, status, data, ct).ConfigureAwait(false);
        if (verified.IsFailure) return verified.Error!;
        if (!verified.Value.Stored)
        {
            return written.Value == Written.Refused && existing is not null && verified.Value.Found == UserIdStatus.Available
                ? SetCredentialResult.ModifyRejectedLocationEmpty
                : SetCredentialResult.ErrorUnknown;
        }
        var credential = new CredentialData(userId, type, userId, data);
        Raise(existing is null ? new AccessControlChange.CredentialAdded(credential) : new AccessControlChange.CredentialModified(credential));
        return SetCredentialResult.Ok;
    }

    private async Task<Result<SetUserResult>> DeleteUserUcAsync(int userId, CancellationToken ct)
    {
        // Only what was known is reported as deleted; the device may still have had a user we never saw.
        var existed = StoredUserUc(userId) is not null;
        using var mine = _driver.BeginUserCodeChange(Node.Id, Endpoint, userId);
        var cleared = await ClearUserCodeAsync(userId, ct).ConfigureAwait(false);
        if (cleared.IsFailure) return cleared.Error!;
        if (!cleared.Value) return SetUserResult.ErrorUnknown;
        if (existed)
        {
            Raise(new AccessControlChange.UserDeleted(userId));
            Raise(new AccessControlChange.CredentialDeleted(userId, UserCodeType, userId));
        }
        return SetUserResult.Ok;
    }

    private async Task<Result<SetUserResult>> DeleteAllUsersUcAsync(CancellationToken ct)
    {
        var cleared = await ClearUserCodesAsync(ct).ConfigureAwait(false);
        if (cleared.IsFailure) return cleared.Error!;
        if (!cleared.Value) return SetUserResult.ErrorUnknown;
        Raise(new AccessControlChange.UserDeleted(0));
        Raise(new AccessControlChange.CredentialDeleted(0, UserCodeType, 0));
        return SetUserResult.Ok;
    }

    private async Task<Result<SetCredentialResult>> DeleteCredentialUcAsync(int userId, UserCredentialType type, int slot, CancellationToken ct)
    {
        // Slot N always belongs to user N.
        if (userId != 0 && userId != slot) return SetCredentialResult.ModifyRejectedLocationEmpty;
        if ((CheckUser(slot) ?? CheckUserCodeType(type)) is { } bad) return bad;
        return await DeleteCredentialUcAsync(slot, StoredCredentialUc(type, slot) is not null, ct).ConfigureAwait(false);
    }

    private async Task<Result<SetCredentialResult>> DeleteCredentialsUcAsync(int userId, UserCredentialType type, CancellationToken ct)
    {
        // "Done" would be wrong for a type the device does not have: it says that the user is gone too.
        if (type != UserCredentialType.None && CheckUserCodeType(type) is { } bad) return bad;
        if (userId != 0) return await DeleteCredentialUcAsync(userId, StoredUserUc(userId) is not null, ct).ConfigureAwait(false);

        var cleared = await ClearUserCodesAsync(ct).ConfigureAwait(false);
        if (cleared.IsFailure) return cleared.Error!;
        if (!cleared.Value) return SetCredentialResult.ErrorUnknown;
        Raise(new AccessControlChange.CredentialDeleted(0, UserCodeType, 0));
        Raise(new AccessControlChange.UserDeleted(0));
        return SetCredentialResult.Ok;
    }

    private async Task<Result<SetCredentialResult>> DeleteCredentialUcAsync(int userId, bool existed, CancellationToken ct)
    {
        using var mine = _driver.BeginUserCodeChange(Node.Id, Endpoint, userId);
        var cleared = await ClearUserCodeAsync(userId, ct).ConfigureAwait(false);
        if (cleared.IsFailure) return cleared.Error!;
        if (!cleared.Value) return SetCredentialResult.ErrorUnknown;
        if (existed)
        {
            Raise(new AccessControlChange.CredentialDeleted(userId, UserCodeType, userId));
            Raise(new AccessControlChange.UserDeleted(userId));
        }
        return SetCredentialResult.Ok;
    }

    // ── Changes at the device ───────────────────────────────────────────────

    /// <summary>What is stored about a slot, to see what a report changed.</summary>
    internal readonly record struct UserCodeState(int UserId, UserData? User, CredentialData? Credential);

    /// <summary>The stored state of a slot.</summary>
    internal UserCodeState StateOfUserCode(int userId) => new(userId, StoredUserUc(userId), StoredCredentialUc(UserCodeType, userId));

    /// <summary>The stored state of every slot that has a user or code.</summary>
    internal IReadOnlyList<UserCodeState> StateOfUserCodes() =>
        [.. StoredUserCodeIds().Select(StateOfUserCode).Where(s => s.User is not null || s.Credential is not null)];

    /// <summary>What changed in a slot since <paramref name="before"/>.</summary>
    internal IEnumerable<AccessControlChange> ChangesSince(UserCodeState before)
    {
        var now = StateOfUserCode(before.UserId);
        if (now.User != before.User)
        {
            yield return now.User is not { } user ? new AccessControlChange.UserDeleted(before.UserId)
                : before.User is null ? new AccessControlChange.UserAdded(user)
                : new AccessControlChange.UserModified(user);
        }
        if (now.Credential == before.Credential) yield break;
        if (now.Credential is not { } credential) yield return new AccessControlChange.CredentialDeleted(before.UserId, UserCodeType, before.UserId);
        else if (before.Credential is null) yield return new AccessControlChange.CredentialAdded(credential);
        else if (!IsHidden(credential.Data?.Raw)) yield return new AccessControlChange.CredentialModified(credential);
    }
}
