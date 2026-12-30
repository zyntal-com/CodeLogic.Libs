using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.AccessControl;

/// <summary>
/// Users and credentials of a lock or keypad, the same way for both command classes: User Credential CC, and User Code CC of
/// older devices. Get one from <see cref="ZWaveDriver.GetAccessControl"/>.
/// </summary>
/// <remarks>
/// <para>
/// Ported from zwave-js <c>node/feature-apis/AccessControl.ts</c>. A device that supports both command classes is used through
/// User Credential CC, unless it says there that it has 0 users.
/// </para>
/// <para>
/// <b>User Code CC</b> has one code per user, so a user and its credential are one thing: the credential slot is the user ID,
/// adding a credential adds the user, and deleting either deletes both. There are no names, credential rules or learning. After
/// a change without a confirmation (Supervision) the code is read back.
/// </para>
/// <para>
/// <b>Results.</b> An <see cref="Error"/> means that the call was invalid, is not supported, or the node could not be reached.
/// What the device answered to a change is the value: check it too, a refused change is not an error. When a change was sent and
/// its outcome could not be read, the value is <c>ErrorUnknown</c>: the lock may or may not hold it.
/// </para>
/// <para>
/// The methods ending in <c>Cached</c> read what is stored for the node; the others ask the node and update what is stored. Changes
/// raise <see cref="ZWaveDriver.AccessControlChanged"/>.
/// </para>
/// </remarks>
public sealed partial class AccessControlApi
{
    // Deleting everything takes devices much longer than the usual report timeout.
    private static readonly TimeSpan BulkDeleteTimeout = TimeSpan.FromSeconds(15);

    private readonly ZWaveDriver _driver;

    internal AccessControlApi(ZWaveDriver driver, ZWaveNode node, byte endpoint)
    {
        _driver = driver;
        Node = node;
        Endpoint = endpoint;
    }

    /// <summary>The node.</summary>
    public ZWaveNode Node { get; }

    /// <summary>The endpoint.</summary>
    public byte Endpoint { get; }

    /// <summary>Whether an endpoint has users and credentials: it supports User Credential CC or User Code CC.</summary>
    /// <param name="node">The node.</param>
    /// <param name="endpoint">The endpoint.</param>
    public static bool IsSupported(ZWaveNode node, byte endpoint = 0)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Supports(CommandClasses.UserCredential, endpoint) || node.Supports(CommandClasses.UserCode, endpoint);
    }

    /// <summary>
    /// Whether User Credential CC is used; User Code CC otherwise. A device that has both and is not interviewed yet counts as
    /// User Credential CC.
    /// </summary>
    public bool UsesUserCredentialCc =>
        Node.Supports(CommandClasses.UserCredential, Endpoint)
        && (!Node.Supports(CommandClasses.UserCode, Endpoint) || StoredInt(UserCredentialCc.SupportedUsers(Endpoint)) != 0);

    // ── Capabilities ────────────────────────────────────────────────────────

    /// <summary>What the device can do with users, as the interview found out.</summary>
    public UserCapabilities GetUserCapabilitiesCached()
    {
        if (UsesUserCredentialCc)
        {
            return new UserCapabilities(
                StoredInt(UserCredentialCc.SupportedUsers(Endpoint)) ?? 0,
                StoredEnums<UserCredentialUserType>(UserCredentialCc.SupportedUserTypes(Endpoint)) ?? [],
                StoredInt(UserCredentialCc.MaxUserNameLength(Endpoint)),
                StoredEnums<UserCredentialRule>(UserCredentialCc.SupportedCredentialRules(Endpoint)) ?? [],
                SupportsUsersWithoutCredentials: true);
        }
        // The status "messaging" (the code opens nothing, but is reported) is the closest there is to a non-access user.
        var messaging = StoredEnums<UserIdStatus>(UserCodeCc.SupportedUserIdStatuses(Endpoint))?.Contains(UserIdStatus.Messaging) == true;
        return new UserCapabilities(
            StoredInt(UserCodeCc.SupportedUsers(Endpoint)) ?? 0,
            messaging ? [UserCredentialUserType.General, UserCredentialUserType.NonAccess] : [UserCredentialUserType.General],
            MaxUserNameLength: null,
            [UserCredentialRule.Single],
            SupportsUsersWithoutCredentials: false);
    }

    /// <summary>What the device can do with credentials, as the interview found out.</summary>
    public CredentialCapabilities GetCredentialCapabilitiesCached()
    {
        var types = new Dictionary<UserCredentialType, UserCredentialCapability>();
        if (UsesUserCredentialCc)
        {
            foreach (var type in StoredEnums<UserCredentialType>(UserCredentialCc.SupportedCredentialTypes(Endpoint)) ?? [])
                if (Stored(UserCredentialCc.CredentialCapabilities(type, Endpoint)) is UserCredentialCapability capability) types[type] = capability;
            return new CredentialCapabilities(types,
                Stored(UserCredentialCc.SupportsAdminCode(Endpoint)) is true,
                Stored(UserCredentialCc.SupportsAdminCodeDeactivation(Endpoint)) is true,
                SupportsCredentialAssignment: true);
        }
        // One code of 4 to 10 characters per user (CC:0063.01.01.11.006).
        types[UserCodeType] = new UserCredentialCapability(StoredInt(UserCodeCc.SupportedUsers(Endpoint)) ?? 0, MinCodeLength, MaxCodeLength, 0, false);
        return new CredentialCapabilities(types,
            Stored(UserCodeCc.SupportsAdminCode(Endpoint)) is true,
            Stored(UserCodeCc.SupportsAdminCodeDeactivation(Endpoint)) is true,
            SupportsCredentialAssignment: false);
    }

    /// <summary>Asks the device what it can do with users.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<Result<UserCapabilities>> GetUserCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        if (UsesUserCredentialCc)
        {
            // With 0 users in the answer the device uses User Code CC from here on.
            var users = await GetAsync(new UserCredentialUserCapabilitiesGet(), cancellationToken).ConfigureAwait(false);
            if (users.IsFailure) return users.Error!;
            if (UsesUserCredentialCc) return GetUserCapabilitiesCached();
        }
        var read = await ReadUserCodeCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        return read.IsFailure ? read.Error! : GetUserCapabilitiesCached();
    }

    /// <summary>Asks the device what it can do with credentials.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<Result<CredentialCapabilities>> GetCredentialCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        var read = UsesUserCredentialCc
            ? (await GetAsync(new UserCredentialCredentialCapabilitiesGet(), cancellationToken).ConfigureAwait(false)).ToResult()
            : await ReadUserCodeCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        return read.IsFailure ? read.Error! : GetCredentialCapabilitiesCached();
    }

    // ── Users ───────────────────────────────────────────────────────────────

    /// <summary>Reads a user from the device.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The user, or null when it does not exist.</returns>
    public async Task<Result<UserData?>> GetUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        if (CheckUser(userId) is { } bad) return bad;
        return UsesUserCredentialCc
            ? await GetUserU3cAsync(userId, cancellationToken).ConfigureAwait(false)
            : await GetUserUcAsync(userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A user as it is stored, or null when it does not exist or is not known.</summary>
    /// <param name="userId">The user ID.</param>
    public UserData? GetUserCached(int userId) => UsesUserCredentialCc ? StoredUserU3c(userId) : StoredUserUc(userId);

    /// <summary>
    /// Reads all users from the device. Stored users that are gone are forgotten, with their credentials. On User Code CC that
    /// needs a device that reports several slots at once; a slot that is asked for alone and does not answer keeps what was stored.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// The users. An error when the device stopped answering before the end; what was read until then is stored. On User Code CC
    /// a slot without an answer is left out, because some devices do not answer for every slot.
    /// </returns>
    public Task<Result<IReadOnlyList<UserData>>> GetUsersAsync(CancellationToken cancellationToken = default) =>
        UsesUserCredentialCc ? GetUsersU3cAsync(cancellationToken) : GetUsersUcAsync(cancellationToken);

    /// <summary>All stored users, by user ID.</summary>
    public IReadOnlyList<UserData> GetUsersCached()
    {
        var u3c = UsesUserCredentialCc;
        var (cc, property) = u3c ? (CommandClasses.UserCredential, "userType") : (CommandClasses.UserCode, "userIdStatus");
        var maxUsers = GetUserCapabilitiesCached().MaxUsers;
        return [.. StoredKeys(cc, property).Where(id => id >= 1 && id <= maxUsers).Order()
            .Select(id => u3c ? StoredUserU3c(id) : StoredUserUc(id)).OfType<UserData>()];
    }

    /// <summary>Adds a user, with a credential when given.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="options">What to set; null for an active general user.</param>
    /// <param name="credential">
    /// The credential. Required when <see cref="UserCapabilities.SupportsUsersWithoutCredentials"/> is false (User Code CC), with the
    /// user ID as slot.
    /// </param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>
    /// What the device answered. When the user was added but its credential could not be sent, the credential is
    /// <see cref="SetCredentialResult.ErrorUnknown"/>.
    /// </returns>
    public async Task<Result<AddUserResult>> AddUserAsync(int userId, SetUserOptions? options = null, NewCredential? credential = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new SetUserOptions();
        if (CheckUser(userId) is { } bad) return bad;
        if (!UsesUserCredentialCc) return await AddUserUcAsync(userId, options, credential, cancellationToken).ConfigureAwait(false);

        // Checked first: a user without the credential is not what was asked for.
        if (credential is not null && (CheckSlot(credential.Type, credential.Slot) ?? CheckCredential(credential.Type, credential.Data)) is { } invalid)
            return invalid;
        var user = await SetUserU3cAsync(userId, options, null, UserCredentialOperationType.Add, cancellationToken).ConfigureAwait(false);
        if (user.IsFailure) return user.Error!;
        if (user.Value != SetUserResult.Ok || credential is null) return new AddUserResult(user.Value);
        var set = await SetCredentialAsync(userId, credential.Type, credential.Slot, credential.Data, cancellationToken).ConfigureAwait(false);
        // The user is there by now, so a failure on the way must not hide that.
        return new AddUserResult(user.Value, set.IsFailure ? SetCredentialResult.ErrorUnknown : set.Value);
    }

    /// <summary>
    /// Changes a user, or adds it when it is not known. On User Code CC the code is sent along, so the user must have one that is
    /// known; add new users with <see cref="AddUserAsync"/>.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="options">What to set; what is null stays as it is.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>What the device answered.</returns>
    public async Task<Result<SetUserResult>> SetUserAsync(int userId, SetUserOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (CheckUser(userId) is { } bad) return bad;
        if (!UsesUserCredentialCc) return await SetUserUcAsync(userId, options, cancellationToken).ConfigureAwait(false);
        var existing = StoredUserU3c(userId);
        return await SetUserU3cAsync(userId, options, existing,
            existing is null ? UserCredentialOperationType.Add : UserCredentialOperationType.Modify, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a user and its credentials.</summary>
    /// <param name="userId">The user ID (not 0: see <see cref="DeleteAllUsersAsync"/>).</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>What the device answered.</returns>
    public async Task<Result<SetUserResult>> DeleteUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        if (CheckUser(userId) is { } bad) return bad;
        return UsesUserCredentialCc
            ? await DeleteUsersU3cAsync(userId, cancellationToken).ConfigureAwait(false)
            : await DeleteUserUcAsync(userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes every user and every credential. On User Code CC without Supervision, one slot that was known to hold a code is read
    /// back; when none was known, it counts as done when the device received it.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>What the device answered.</returns>
    public Task<Result<SetUserResult>> DeleteAllUsersAsync(CancellationToken cancellationToken = default) =>
        UsesUserCredentialCc ? DeleteUsersU3cAsync(0, cancellationToken) : DeleteAllUsersUcAsync(cancellationToken);

    // ── Credentials ─────────────────────────────────────────────────────────

    /// <summary>Reads a credential from the device.</summary>
    /// <param name="type">The credential type.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The credential, or null when the slot is empty.</returns>
    public async Task<Result<CredentialData?>> GetCredentialAsync(UserCredentialType type, int slot, CancellationToken cancellationToken = default)
    {
        if (CheckSlot(type, slot) is { } bad) return bad;
        return UsesUserCredentialCc
            ? await GetCredentialU3cAsync(type, slot, cancellationToken).ConfigureAwait(false)
            : await GetCredentialUcAsync(slot, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A credential as it is stored, or null when the slot is empty, not known or does not exist.</summary>
    /// <param name="type">The credential type.</param>
    /// <param name="slot">The slot.</param>
    public CredentialData? GetCredentialCached(UserCredentialType type, int slot) =>
        CheckSlot(type, slot) is not null ? null
        : UsesUserCredentialCc ? StoredCredentialU3c(type, slot) : StoredCredentialUc(type, slot);

    /// <summary>Reads the credentials of a user from the device.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="type">Only this type; null for all types.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The credentials (none for a type the device does not have). An error when the device stopped answering before the end.</returns>
    public async Task<Result<IReadOnlyList<CredentialData>>> GetCredentialsForUserAsync(int userId, UserCredentialType? type = null,
        CancellationToken cancellationToken = default)
    {
        if (CheckUser(userId) is { } bad) return bad;
        if (type is { } t && !SupportsType(t)) return Array.Empty<CredentialData>();
        if (UsesUserCredentialCc) return await WalkCredentialsAsync(userId, type, cancellationToken).ConfigureAwait(false);
        var credential = await GetCredentialAsync(UserCodeType, userId, cancellationToken).ConfigureAwait(false);
        if (credential.IsFailure) return credential.Error!;
        return credential.Value is { } c ? new[] { c } : Array.Empty<CredentialData>();
    }

    /// <summary>The stored credentials of a user.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="type">Only this type; null for all types.</param>
    public IReadOnlyList<CredentialData> GetCredentialsForUserCached(int userId, UserCredentialType? type = null)
    {
        if (type is { } t && !SupportsType(t)) return [];
        if (UsesUserCredentialCc) return [.. StoredCredentialsU3c().Where(c => c.UserId == userId && (type is null || c.Type == type))];
        return StoredCredentialUc(UserCodeType, userId) is { } credential ? [credential] : [];
    }

    /// <summary>Reads all credentials of a type from the device.</summary>
    /// <param name="type">The credential type.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The credentials (none for a type the device does not have). An error when the device stopped answering before the end.</returns>
    public async Task<Result<IReadOnlyList<CredentialData>>> GetCredentialsByTypeAsync(UserCredentialType type, CancellationToken cancellationToken = default)
    {
        if (!SupportsType(type)) return Array.Empty<CredentialData>();
        return UsesUserCredentialCc
            ? await WalkCredentialsAsync(0, type, cancellationToken).ConfigureAwait(false)
            : await GetCredentialsUcAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>All stored credentials of a type.</summary>
    /// <param name="type">The credential type.</param>
    public IReadOnlyList<CredentialData> GetCredentialsByTypeCached(UserCredentialType type) =>
        SupportsType(type) ? [.. GetAllCredentialsCached().Where(c => c.Type == type)] : [];

    /// <summary>
    /// Reads all credentials from the device. Stored credentials that are gone are forgotten.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The credentials, by type and slot. An error when the device stopped answering before the end.</returns>
    public Task<Result<IReadOnlyList<CredentialData>>> GetAllCredentialsAsync(CancellationToken cancellationToken = default) =>
        UsesUserCredentialCc ? WalkCredentialsAsync(0, null, cancellationToken) : GetCredentialsUcAsync(cancellationToken);

    /// <summary>All stored credentials, by type and slot.</summary>
    public IReadOnlyList<CredentialData> GetAllCredentialsCached()
    {
        if (UsesUserCredentialCc) return [.. StoredCredentialsU3c()];
        var type = UserCodeType;
        return [.. StoredUserCodeIds().Select(id => StoredCredentialUc(type, id)).OfType<CredentialData>()];
    }

    /// <summary>
    /// Stores a credential for a user: changes the one that is known in the slot, or adds it. On User Code CC the slot is
    /// ignored (it is the user ID), and a user that does not exist is added with it.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="type">The credential type.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="data">The credential: text, or bytes (secret).</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>What the device answered.</returns>
    public async Task<Result<SetCredentialResult>> SetCredentialAsync(int userId, UserCredentialType type, int slot, CredentialValue data,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (CheckUser(userId) is { } bad) return bad;
        if (!UsesUserCredentialCc) return await SetCredentialUcAsync(userId, type, data, cancellationToken).ConfigureAwait(false);
        if ((CheckSlot(type, slot) ?? CheckCredential(type, data)) is { } invalid) return invalid;
        return await SetCredentialU3cAsync(userId, type, slot, data, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a credential. On User Code CC this deletes its user too.</summary>
    /// <param name="type">The credential type.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="userId">The user it must belong to; null (or 0) when that does not matter.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>What the device answered.</returns>
    public async Task<Result<SetCredentialResult>> DeleteCredentialAsync(UserCredentialType type, int slot, int? userId = null,
        CancellationToken cancellationToken = default)
    {
        var owner = userId ?? 0;
        if (owner != 0 && CheckUser(owner) is { } badUser) return badUser;
        if (!UsesUserCredentialCc) return await DeleteCredentialUcAsync(owner, type, slot, cancellationToken).ConfigureAwait(false);
        if (CheckSlot(type, slot) is { } bad) return bad;
        if (owner == 0)
        {
            // The command only knows "this slot of this user" and "all slots", so find out whose it is.
            var current = await GetCredentialU3cAsync(type, slot, cancellationToken).ConfigureAwait(false);
            if (current.IsFailure) return current.Error!;
            if (current.Value is not { } credential) return SetCredentialResult.ModifyRejectedLocationEmpty;
            owner = credential.UserId;
        }
        return await DeleteCredentialsU3cAsync(owner, type, slot, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes all credentials that match; without filters, all credentials of the device. On User Code CC this deletes the users
    /// too; without a user, one slot that was known to hold a code is read back when the device does not confirm.
    /// </summary>
    /// <param name="userId">Only those of this user; null (or 0) for every user.</param>
    /// <param name="type">Only those of this type; null (or None) for every type.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>What the device answered.</returns>
    public async Task<Result<SetCredentialResult>> DeleteCredentialsAsync(int? userId = null, UserCredentialType? type = null,
        CancellationToken cancellationToken = default)
    {
        var owner = userId ?? 0;
        if (owner != 0 && CheckUser(owner) is { } bad) return bad;
        var only = type ?? UserCredentialType.None;
        return UsesUserCredentialCc
            ? await DeleteCredentialsU3cAsync(owner, only, 0, BulkDeleteTimeout, cancellationToken).ConfigureAwait(false)
            : await DeleteCredentialsUcAsync(owner, only, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gives a credential to another user without enrolling it again, e.g. a fingerprint that was added at the device and got a
    /// user of its own. Only on User Credential CC (<see cref="CredentialCapabilities.SupportsCredentialAssignment"/>).
    /// </summary>
    /// <param name="type">The credential type.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="destinationUserId">The user that gets it.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>What the device answered.</returns>
    public async Task<Result<AssignCredentialResult>> AssignCredentialAsync(UserCredentialType type, int slot, int destinationUserId,
        CancellationToken cancellationToken = default)
    {
        if (!UsesUserCredentialCc) return NotSupported("giving a credential to another user");
        if (CheckSlot(type, slot) is { } bad) return bad;
        if (destinationUserId is < 0 or > ushort.MaxValue) return Invalid($"User ID {destinationUserId} is out of range.");
        return await AssignCredentialU3cAsync(type, slot, destinationUserId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the device to learn a credential: the user presents it there. Only on User Credential CC, for types with
    /// <see cref="UserCredentialCapability.SupportsCredentialLearn"/>. How it goes is reported with
    /// <see cref="ZWaveDriver.AccessControlChanged"/>.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="type">The credential type.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="timeout">How long the device waits for the user (1 to 255 s); null for what the device recommends.</param>
    /// <param name="cancellationToken">Cancels waiting for the device to accept it.</param>
    public async Task<Result> StartCredentialLearnAsync(int userId, UserCredentialType type, int slot, TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (!UsesUserCredentialCc) return NotSupported("learning credentials");
        if ((CheckUser(userId) ?? CheckSlot(type, slot)) is { } bad) return bad;
        var capability = GetCredentialCapabilitiesCached().SupportedCredentialTypes[type];
        if (!capability.SupportsCredentialLearn) return NotSupported($"learning credentials of type {type}");
        var seconds = timeout is { } t ? Math.Round(t.TotalSeconds) : capability.CredentialLearnRecommendedTimeout ?? 0;
        if (seconds is not (>= 1 and <= 255)) return Invalid("The learn timeout must be 1 to 255 seconds.");
        var operation = StoredCredentialU3c(type, slot)?.UserId == userId ? UserCredentialOperationType.Modify : UserCredentialOperationType.Add;
        return (await SendAsync(new UserCredentialCredentialLearnStart((ushort)userId, type, (ushort)slot, operation, (byte)seconds), cancellationToken)
            .ConfigureAwait(false)).ToResult();
    }

    /// <summary>Stops learning a credential. Only on User Credential CC.</summary>
    /// <param name="cancellationToken">Cancels waiting for the device to accept it.</param>
    public async Task<Result> CancelCredentialLearnAsync(CancellationToken cancellationToken = default) =>
        UsesUserCredentialCc
            ? (await SendAsync(new UserCredentialCredentialLearnCancel(), cancellationToken).ConfigureAwait(false)).ToResult()
            : NotSupported("learning credentials");

    // ── Admin code ──────────────────────────────────────────────────────────

    /// <summary>Reads the admin code from the device.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The code (secret); empty when it is turned off.</returns>
    public async Task<Result<string>> GetAdminCodeAsync(CancellationToken cancellationToken = default)
    {
        if (CheckAdminCode() is { } bad) return bad;
        if (UsesUserCredentialCc)
        {
            var pin = await GetAsync(new UserCredentialAdminPinCodeGet(), cancellationToken).ConfigureAwait(false);
            return pin.IsFailure ? pin.Error! : pin.Value!.PinCode;
        }
        var code = await GetAsync(new UserCodeAdminCodeGet(), cancellationToken).ConfigureAwait(false);
        return code.IsFailure ? code.Error! : code.Value!.AdminCode;
    }

    /// <summary>
    /// Sets the admin code. With Supervision the result is what the device answered; without it, success means that the device
    /// received the command.
    /// </summary>
    /// <param name="code">The code (secret); empty turns it off (<see cref="CredentialCapabilities.SupportsAdminCodeDeactivation"/>).</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result> SetAdminCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (CheckAdminCode() is { } bad) return bad;
        return UsesUserCredentialCc
            ? await SetAdminCodeU3cAsync(code, cancellationToken).ConfigureAwait(false)
            // Checks the code against the capabilities and reads it back when it was not confirmed.
            : await _driver.SetValueAsync(Node.Id, UserCodeCc.AdminCode(Endpoint), code, null, cancellationToken).ConfigureAwait(false);
    }

    private Error? CheckAdminCode()
    {
        // Not known yet is no reason to refuse; only version 1 of User Code CC never has one.
        var supported = UsesUserCredentialCc
            ? Stored(UserCredentialCc.SupportsAdminCode(Endpoint)) is not false
            : UserCodeVersion >= 2 && Stored(UserCodeCc.SupportsAdminCode(Endpoint)) is not false;
        return supported ? null : NotSupported("an admin code");
    }

    // ── Checks ──────────────────────────────────────────────────────────────

    private Error Invalid(string message) => Error.Validation(DeviceProtocolsErrors.Invalid, message);

    private Error NotSupported(string what) => Error.Validation(DeviceProtocolsErrors.NotSupported, $"Node {Node.Id} does not support {what}.");

    // While the number of users is not known (the interview did not finish) every ID is tried.
    private Error? CheckUser(int userId)
    {
        var maxUsers = GetUserCapabilitiesCached().MaxUsers;
        return userId < 1 || userId > (maxUsers == 0 ? ushort.MaxValue : maxUsers) ? Invalid($"User ID {userId} is out of range.") : null;
    }

    private Error? CheckSlot(UserCredentialType type, int slot) =>
        GetCredentialCapabilitiesCached().SupportedCredentialTypes.TryGetValue(type, out var capability) && slot >= 1 && slot <= capability.NumberOfCredentialSlots
            ? null
            : Invalid($"Credential slot {slot} is out of range for credential type {type}.");

    private bool SupportsType(UserCredentialType type) => GetCredentialCapabilitiesCached().SupportedCredentialTypes.ContainsKey(type);

    // ── Node access ─────────────────────────────────────────────────────────

    private object? Stored(ValueId id) => Node.GetValue(id);

    private int? StoredInt(ValueId id) => UserCredentialCc.AsInt(Node.GetValue(id));

    private List<T>? StoredEnums<T>(ValueId id) where T : struct, Enum => Sg1.Enums<T>(Node.GetValue(id));

    /// <summary>The numeric property keys of a value of this endpoint that hold something, in no particular order.</summary>
    private IEnumerable<int> StoredKeys(CommandClasses cc, string property) =>
        Node.Values.Where(v => v.Value is not null && v.Key.CommandClass == cc && v.Key.Endpoint == Endpoint && v.Key.Property == property)
            .Select(v => v.Key.KeyAsInt()).OfType<int>();

    private void Forget(IEnumerable<ValueId> ids)
    {
        foreach (var update in Sg1.Clear(ids, Node.GetValue).ToList()) _driver.StoreValue(Node, update);
    }

    private void Raise(AccessControlChange change) => _driver.RaiseAccessControlChange(Node, Endpoint, change);

    private T Address<T>(T command) where T : CommandClass
    {
        command.NodeId = Node.Id;
        command.EndpointIndex = Endpoint;
        return command;
    }

    private Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken ct) where TReport : CommandClass =>
        _driver.GetAsync(Address(get), null, ct);

    /// <summary>Sends a change. The value is the Supervision report, or null when nobody confirmed it.</summary>
    private Task<Result<CommandClass?>> SendAsync(CommandClass command, CancellationToken ct) =>
        _driver.SendCommandAsync(Address(command), new SendCommandOptions { UseSupervision = true }, ct);

    private static bool IsNoAnswer(Error error) => error.Code == DeviceProtocolsErrors.Timeout;
}
