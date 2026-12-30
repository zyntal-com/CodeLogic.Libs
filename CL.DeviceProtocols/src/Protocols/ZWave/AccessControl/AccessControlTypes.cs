using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

namespace CL.DeviceProtocols.Protocols.ZWave.AccessControl;

// The unified types of zwave-js node/feature-apis/AccessControl.ts. The enums of the User Credential command class
// (UserCredentialUserType, UserCredentialType, UserCredentialRule, UserCredentialCapability) are used as they are.

/// <summary>What a lock or keypad can do with users.</summary>
/// <param name="MaxUsers">Number of users; 0 when not known.</param>
/// <param name="SupportedUserTypes">
/// Kinds of users. On User Code CC: general users, and non-access users when it knows the status "messaging".
/// </param>
/// <param name="MaxUserNameLength">Longest user name; null when there are no names (User Code CC) or it is not known.</param>
/// <param name="SupportedCredentialRules">How many credentials a user can be asked for.</param>
/// <param name="SupportsUsersWithoutCredentials">False on User Code CC: a user and its code are one thing there.</param>
public sealed record UserCapabilities(int MaxUsers, IReadOnlyList<UserCredentialUserType> SupportedUserTypes, int? MaxUserNameLength,
    IReadOnlyList<UserCredentialRule> SupportedCredentialRules, bool SupportsUsersWithoutCredentials);

/// <summary>What a lock or keypad can do with credentials.</summary>
/// <param name="SupportedCredentialTypes">
/// The credential types with their slots and lengths. User Code CC has exactly one: PIN codes, or passwords when the codes
/// may contain anything but digits.
/// </param>
/// <param name="SupportsAdminCode">Whether there is an admin code.</param>
/// <param name="SupportsAdminCodeDeactivation">Whether the admin code can be turned off.</param>
/// <param name="SupportsCredentialAssignment">
/// Whether a credential can be given to another user without enrolling it again (<see cref="AccessControlApi.AssignCredentialAsync"/>).
/// </param>
public sealed record CredentialCapabilities(IReadOnlyDictionary<UserCredentialType, UserCredentialCapability> SupportedCredentialTypes,
    bool SupportsAdminCode, bool SupportsAdminCodeDeactivation, bool SupportsCredentialAssignment);

/// <summary>One user.</summary>
/// <param name="UserId">The user ID.</param>
/// <param name="Active">Whether the user is enabled.</param>
/// <param name="UserType">What kind of user it is.</param>
/// <param name="UserName">The name, or null.</param>
/// <param name="CredentialRule">How many credentials the user must present; null when not known.</param>
/// <param name="ExpiringTimeoutMinutes">When an expiring user expires; null for the others.</param>
public sealed record UserData(int UserId, bool Active, UserCredentialUserType UserType, string? UserName = null,
    UserCredentialRule? CredentialRule = null, int? ExpiringTimeoutMinutes = null);

/// <summary>
/// The content of a credential: text (PIN codes, passwords) or bytes (tags, biometrics). It is a secret: <see cref="ToString"/>
/// masks it, so records that contain it are safe to log.
/// </summary>
public sealed class CredentialValue : IEquatable<CredentialValue>
{
    private readonly object _value;

    /// <summary>A text credential.</summary>
    /// <param name="text">The code or password.</param>
    public CredentialValue(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _value = text;
    }

    /// <summary>A binary credential.</summary>
    /// <param name="bytes">The bytes (copied).</param>
    public CredentialValue(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        _value = bytes.Clone();
    }

    /// <summary>The text, or null for a binary credential.</summary>
    public string? Text => _value as string;

    /// <summary>A copy of the bytes, or null for a text credential.</summary>
    public byte[]? Bytes => (byte[]?)(_value as byte[])?.Clone();

    /// <summary>The length in characters or bytes.</summary>
    public int Length => UserCodes.Length(_value);

    /// <summary>The <see cref="string"/> or <c>byte[]</c>, as the values of a node hold it.</summary>
    internal object Raw => _value;

    /// <summary>A stored credential (string or bytes); null for anything else.</summary>
    internal static CredentialValue? FromStored(object? value) => value switch
    {
        string s => new CredentialValue(s),
        byte[] b => new CredentialValue(b),
        _ => null,
    };

    /// <summary>A text credential.</summary>
    /// <param name="text">The code or password.</param>
    public static implicit operator CredentialValue(string text) => new(text);

    /// <summary>A binary credential.</summary>
    /// <param name="bytes">The bytes.</param>
    public static implicit operator CredentialValue(byte[] bytes) => new(bytes);

    /// <inheritdoc/>
    public bool Equals(CredentialValue? other) => (_value, other?._value) switch
    {
        (string a, string b) => string.Equals(a, b, StringComparison.Ordinal),
        (byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b),
        _ => false,
    };

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as CredentialValue);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        if (_value is string s) return s.GetHashCode(StringComparison.Ordinal);
        var hash = new HashCode();
        hash.AddBytes((byte[])_value);
        return hash.ToHashCode();
    }

    /// <summary>One <c>*</c> per character or byte, never the credential.</summary>
    public override string ToString() => UserCodes.ToLogString(_value);
}

/// <summary>One credential of a user.</summary>
/// <param name="UserId">The user it belongs to.</param>
/// <param name="Type">The credential type.</param>
/// <param name="Slot">The slot within the type. On User Code CC it is the user ID.</param>
/// <param name="Data">The credential (secret); null when the device does not give it out.</param>
public sealed record CredentialData(int UserId, UserCredentialType Type, int Slot, CredentialValue? Data = null);

/// <summary>A credential to store together with a new user (see <see cref="AccessControlApi.AddUserAsync"/>).</summary>
/// <param name="Type">The credential type.</param>
/// <param name="Slot">The slot. On User Code CC it must be the user ID.</param>
/// <param name="Data">The credential (secret).</param>
public sealed record NewCredential(UserCredentialType Type, int Slot, CredentialValue Data);

/// <summary>What to set on a user. What is null keeps its value, or gets the default for a new user.</summary>
public sealed record SetUserOptions
{
    /// <summary>Whether the user is enabled (default true).</summary>
    public bool? Active { get; init; }

    /// <summary>The kind of user (default general).</summary>
    public UserCredentialUserType? UserType { get; init; }

    /// <summary>The name. Ignored on User Code CC, which has no names.</summary>
    public string? UserName { get; init; }

    /// <summary>How many credentials the user must present (default one).</summary>
    public UserCredentialRule? CredentialRule { get; init; }

    /// <summary>When a user of type <see cref="UserCredentialUserType.Expiring"/> expires (1 to 65535 minutes).</summary>
    public int? ExpiringTimeoutMinutes { get; init; }
}

/// <summary>What the device said to adding, changing or deleting a user.</summary>
public enum SetUserResult
{
    /// <summary>Done (or nothing had to change).</summary>
    Ok = 0,
    /// <summary>Not added: the user ID is taken.</summary>
    AddRejectedLocationOccupied = 1,
    /// <summary>Not changed: there is no such user.</summary>
    ModifyRejectedLocationEmpty = 2,
    /// <summary>Not done, or not known: the device gave another reason or did not say.</summary>
    ErrorUnknown = 0xFF,
}

/// <summary>What the device said to storing or deleting a credential.</summary>
public enum SetCredentialResult
{
    /// <summary>Done (or nothing had to change).</summary>
    Ok = 0,
    /// <summary>Not added: the slot is taken.</summary>
    AddRejectedLocationOccupied = 1,
    /// <summary>Not changed: the slot is empty.</summary>
    ModifyRejectedLocationEmpty = 2,
    /// <summary>The same credential is stored in another slot.</summary>
    DuplicateCredential = 3,
    /// <summary>The device's own security rules do not allow it (e.g. "1234").</summary>
    ManufacturerSecurityRules = 4,
    /// <summary>It is the same as the admin PIN code.</summary>
    DuplicateAdminPinCode = 5,
    /// <summary>The user does not exist, or the credential belongs to another user.</summary>
    WrongUserUniqueIdentifier = 6,
    /// <summary>Not done, or not known: the device gave another reason or did not say.</summary>
    ErrorUnknown = 0xFF,
}

/// <summary>What the device said to giving a credential to another user.</summary>
public enum AssignCredentialResult
{
    /// <summary>Done.</summary>
    Ok = 0,
    /// <summary>The credential type or slot is invalid, or the slot is empty.</summary>
    InvalidCredential = 1,
    /// <summary>The other user is invalid or does not exist.</summary>
    InvalidUser = 2,
    /// <summary>Not done, or not known: the device gave another reason or did not say.</summary>
    ErrorUnknown = 0xFF,
}

/// <summary>What the device said to a new user and its credential.</summary>
/// <param name="User">The user.</param>
/// <param name="Credential">
/// The credential; null when there was none, or it was not sent because the user was not added. User Code CC stores both in one
/// step, so both have the same result there.
/// </param>
public sealed record AddUserResult(SetUserResult User, SetCredentialResult? Credential = null)
{
    /// <summary>Whether everything that was asked for is stored.</summary>
    public bool IsOk => User == SetUserResult.Ok && Credential is null or SetCredentialResult.Ok;
}
