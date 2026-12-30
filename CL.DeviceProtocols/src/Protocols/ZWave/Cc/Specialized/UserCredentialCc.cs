using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/UserCredentialCC.ts (implemented version 2).

/// <summary>Kinds of credentials.</summary>
public enum UserCredentialType : byte
{
    /// <summary>None (wildcard in queries).</summary>
    None = 0x00,
    /// <summary>PIN code.</summary>
    PINCode = 0x01,
    /// <summary>Password (UTF-16BE on the wire).</summary>
    Password = 0x02,
    /// <summary>RFID code.</summary>
    RFIDCode = 0x03,
    /// <summary>BLE.</summary>
    BLE = 0x04,
    /// <summary>NFC.</summary>
    NFC = 0x05,
    /// <summary>UWB.</summary>
    UWB = 0x06,
    /// <summary>Eye biometric.</summary>
    EyeBiometric = 0x07,
    /// <summary>Face biometric.</summary>
    FaceBiometric = 0x08,
    /// <summary>Finger biometric.</summary>
    FingerBiometric = 0x09,
    /// <summary>Hand biometric.</summary>
    HandBiometric = 0x0A,
    /// <summary>Unspecified biometric.</summary>
    UnspecifiedBiometric = 0x0B,
    /// <summary>DESFire (version 2).</summary>
    DESFire = 0x0C,
}

/// <summary>Kinds of users.</summary>
public enum UserCredentialUserType : byte
{
    /// <summary>General.</summary>
    General = 0x00,
    /// <summary>Programming.</summary>
    Programming = 0x03,
    /// <summary>Non-access.</summary>
    NonAccess = 0x04,
    /// <summary>Duress.</summary>
    Duress = 0x05,
    /// <summary>Disposable.</summary>
    Disposable = 0x06,
    /// <summary>Expiring (needs a timeout).</summary>
    Expiring = 0x07,
    /// <summary>Remote only.</summary>
    RemoteOnly = 0x09,
}

/// <summary>How many credentials a user must present.</summary>
public enum UserCredentialRule : byte
{
    /// <summary>One.</summary>
    Single = 0x01,
    /// <summary>Two.</summary>
    Dual = 0x02,
    /// <summary>Three.</summary>
    Triple = 0x03,
}

/// <summary>Operation of a set command.</summary>
public enum UserCredentialOperationType : byte
{
    /// <summary>Add.</summary>
    Add = 0x00,
    /// <summary>Modify.</summary>
    Modify = 0x01,
    /// <summary>Delete.</summary>
    Delete = 0x02,
}

/// <summary>Why a User Report was sent.</summary>
public enum UserCredentialUserReportType : byte
{
    /// <summary>User added.</summary>
    UserAdded = 0x00,
    /// <summary>User modified.</summary>
    UserModified = 0x01,
    /// <summary>User deleted.</summary>
    UserDeleted = 0x02,
    /// <summary>User unchanged.</summary>
    UserUnchanged = 0x03,
    /// <summary>Response to a User Get.</summary>
    ResponseToGet = 0x04,
    /// <summary>Add rejected: the location is occupied.</summary>
    UserAddRejectedLocationOccupied = 0x05,
    /// <summary>Modify rejected: the location is empty.</summary>
    UserModifyRejectedLocationEmpty = 0x06,
    /// <summary>Zero expiring minutes are invalid.</summary>
    ZeroExpiringMinutesInvalid = 0x07,
}

/// <summary>Why a Credential Report was sent.</summary>
public enum UserCredentialCredentialReportType : byte
{
    /// <summary>Credential added.</summary>
    CredentialAdded = 0x00,
    /// <summary>Credential modified.</summary>
    CredentialModified = 0x01,
    /// <summary>Credential deleted.</summary>
    CredentialDeleted = 0x02,
    /// <summary>Credential unchanged.</summary>
    CredentialUnchanged = 0x03,
    /// <summary>Response to a Credential Get.</summary>
    ResponseToGet = 0x04,
    /// <summary>Add rejected: the location is occupied.</summary>
    CredentialAddRejectedLocationOccupied = 0x05,
    /// <summary>Modify rejected: the location is empty.</summary>
    CredentialModifyRejectedLocationEmpty = 0x06,
    /// <summary>Duplicate credential.</summary>
    DuplicateCredential = 0x07,
    /// <summary>Rejected by manufacturer security rules.</summary>
    ManufacturerSecurityRules = 0x08,
    /// <summary>Wrong user unique identifier.</summary>
    WrongUserUniqueIdentifier = 0x09,
    /// <summary>Duplicate of the admin PIN code.</summary>
    DuplicateAdminPINCode = 0x0A,
}

/// <summary>State of credential learning.</summary>
public enum UserCredentialLearnStatus : byte
{
    /// <summary>Started.</summary>
    Started = 0x00,
    /// <summary>Success.</summary>
    Success = 0x01,
    /// <summary>Already in progress.</summary>
    AlreadyInProgress = 0x02,
    /// <summary>Ended, not due to a timeout.</summary>
    EndedNotDueToTimeout = 0x03,
    /// <summary>Timeout.</summary>
    Timeout = 0x04,
    /// <summary>Retry the step.</summary>
    StepRetry = 0x05,
    /// <summary>Invalid add operation type.</summary>
    InvalidAddOperationType = 0xFE,
    /// <summary>Invalid modify operation type.</summary>
    InvalidModifyOperationType = 0xFF,
}

/// <summary>Who last modified a user or credential.</summary>
public enum UserCredentialModifierType : byte
{
    /// <summary>Does not exist.</summary>
    DoesNotExist = 0x00,
    /// <summary>Unknown.</summary>
    Unknown = 0x01,
    /// <summary>Over Z-Wave.</summary>
    ZWave = 0x02,
    /// <summary>Locally.</summary>
    Locally = 0x03,
    /// <summary>Other.</summary>
    Other = 0x04,
}

/// <summary>Encoding of a user name.</summary>
public enum UserCredentialNameEncoding : byte
{
    /// <summary>ASCII.</summary>
    ASCII = 0x00,
    /// <summary>Extended ASCII (ISO-8859-1).</summary>
    ExtendedASCII = 0x01,
    /// <summary>UTF-16BE.</summary>
    UTF16BE = 0x02,
}

/// <summary>Result of an admin PIN code operation.</summary>
public enum UserCredentialAdminCodeOperationResult : byte
{
    /// <summary>Modified.</summary>
    Modified = 0x01,
    /// <summary>Unmodified.</summary>
    Unmodified = 0x03,
    /// <summary>Response to a Get.</summary>
    ResponseToGet = 0x04,
    /// <summary>Failed: duplicate credential.</summary>
    FailDuplicateCredential = 0x07,
    /// <summary>Failed: manufacturer security rule.</summary>
    FailManufacturerSecurityRule = 0x08,
    /// <summary>Error: not supported.</summary>
    ErrorNotSupported = 0x0D,
    /// <summary>Error: disabling not supported.</summary>
    ErrorDisablingNotSupported = 0x0E,
    /// <summary>Unspecified node error.</summary>
    UnspecifiedNodeError = 0x0F,
}

/// <summary>Kinds of key locker entries (version 2).</summary>
public enum UserCredentialKeyLockerEntryType : byte
{
    /// <summary>DESFire application ID and key.</summary>
    DESFireApplicationIdAndKey = 0x01,
}

/// <summary>Capabilities of one credential type.</summary>
/// <param name="NumberOfCredentialSlots">Number of slots.</param>
/// <param name="MinCredentialLength">Shortest credential.</param>
/// <param name="MaxCredentialLength">Longest credential.</param>
/// <param name="MaxCredentialHashLength">Longest credential hash.</param>
/// <param name="SupportsCredentialLearn">Whether the credential can be learned at the device.</param>
/// <param name="CredentialLearnRecommendedTimeout">Recommended learn timeout in seconds (learn only).</param>
/// <param name="CredentialLearnNumberOfSteps">Number of learn steps (learn only).</param>
public sealed record UserCredentialCapability(int NumberOfCredentialSlots, int MinCredentialLength, int MaxCredentialLength,
    int MaxCredentialHashLength, bool SupportsCredentialLearn, int? CredentialLearnRecommendedTimeout = null, int? CredentialLearnNumberOfSteps = null);

/// <summary>Capabilities of one key locker entry type (version 2).</summary>
/// <param name="NumberOfEntrySlots">Number of slots.</param>
/// <param name="MinEntryDataLength">Shortest entry.</param>
/// <param name="MaxEntryDataLength">Longest entry.</param>
public sealed record UserCredentialKeyLockerEntryCapability(int NumberOfEntrySlots, int MinEntryDataLength, int MaxEntryDataLength);

/// <summary>User Credential CC (0x83): users and their credentials (PIN codes, RFID, biometrics, ...) on access control devices.</summary>
/// <remarks>
/// All values are internal in zwave-js (no metadata, not writeable): applications manage users and credentials
/// through the commands. Credentials and the admin PIN code are secrets.
/// </remarks>
public static class UserCredentialCc
{
    /// <summary>User Capabilities Get.</summary>
    public const byte UserCapabilitiesGet = 0x01;
    /// <summary>User Capabilities Report.</summary>
    public const byte UserCapabilitiesReport = 0x02;
    /// <summary>Credential Capabilities Get.</summary>
    public const byte CredentialCapabilitiesGet = 0x03;
    /// <summary>Credential Capabilities Report.</summary>
    public const byte CredentialCapabilitiesReport = 0x04;
    /// <summary>User Set.</summary>
    public const byte UserSet = 0x05;
    /// <summary>User Get.</summary>
    public const byte UserGet = 0x06;
    /// <summary>User Report.</summary>
    public const byte UserReport = 0x07;
    /// <summary>Credential Set.</summary>
    public const byte CredentialSet = 0x0A;
    /// <summary>Credential Get.</summary>
    public const byte CredentialGet = 0x0B;
    /// <summary>Credential Report.</summary>
    public const byte CredentialReport = 0x0C;
    /// <summary>Credential Learn Start.</summary>
    public const byte CredentialLearnStart = 0x0F;
    /// <summary>Credential Learn Cancel.</summary>
    public const byte CredentialLearnCancel = 0x10;
    /// <summary>Credential Learn Report.</summary>
    public const byte CredentialLearnReport = 0x11;
    /// <summary>User Credential Association Set.</summary>
    public const byte UserCredentialAssociationSet = 0x12;
    /// <summary>User Credential Association Report.</summary>
    public const byte UserCredentialAssociationReport = 0x13;
    /// <summary>All Users Checksum Get.</summary>
    public const byte AllUsersChecksumGet = 0x14;
    /// <summary>All Users Checksum Report.</summary>
    public const byte AllUsersChecksumReport = 0x15;
    /// <summary>User Checksum Get.</summary>
    public const byte UserChecksumGet = 0x16;
    /// <summary>User Checksum Report.</summary>
    public const byte UserChecksumReport = 0x17;
    /// <summary>Credential Checksum Get.</summary>
    public const byte CredentialChecksumGet = 0x18;
    /// <summary>Credential Checksum Report.</summary>
    public const byte CredentialChecksumReport = 0x19;
    /// <summary>Admin PIN Code Set.</summary>
    public const byte AdminPinCodeSet = 0x1A;
    /// <summary>Admin PIN Code Get.</summary>
    public const byte AdminPinCodeGet = 0x1B;
    /// <summary>Admin PIN Code Report.</summary>
    public const byte AdminPinCodeReport = 0x1C;
    /// <summary>Key Locker Capabilities Get (version 2).</summary>
    public const byte KeyLockerCapabilitiesGet = 0x1D;
    /// <summary>Key Locker Capabilities Report (version 2).</summary>
    public const byte KeyLockerCapabilitiesReport = 0x1E;
    /// <summary>Key Locker Entry Set (version 2).</summary>
    public const byte KeyLockerEntrySet = 0x1F;
    /// <summary>Key Locker Entry Get (version 2).</summary>
    public const byte KeyLockerEntryGet = 0x20;
    /// <summary>Key Locker Entry Report (version 2).</summary>
    public const byte KeyLockerEntryReport = 0x21;

    private static ValueId V(byte endpoint, string property, string? key = null) => new(CommandClasses.UserCredential, endpoint, property, key);
    private static string SlotKey(int type, int slot) => Cch.Key((type << 16) | slot);

    /// <summary>"supportedUsers" (number of supported users).</summary>
    public static ValueId SupportedUsers(byte endpoint = 0) => V(endpoint, "supportedUsers");
    /// <summary>"supportedCredentialRules" (int[] of <see cref="UserCredentialRule"/>).</summary>
    public static ValueId SupportedCredentialRules(byte endpoint = 0) => V(endpoint, "supportedCredentialRules");
    /// <summary>"maxUserNameLength".</summary>
    public static ValueId MaxUserNameLength(byte endpoint = 0) => V(endpoint, "maxUserNameLength");
    /// <summary>"supportsUserSchedule".</summary>
    public static ValueId SupportsUserSchedule(byte endpoint = 0) => V(endpoint, "supportsUserSchedule");
    /// <summary>"supportsAllUsersChecksum".</summary>
    public static ValueId SupportsAllUsersChecksum(byte endpoint = 0) => V(endpoint, "supportsAllUsersChecksum");
    /// <summary>"supportsUserChecksum".</summary>
    public static ValueId SupportsUserChecksum(byte endpoint = 0) => V(endpoint, "supportsUserChecksum");
    /// <summary>"supportedUserNameEncodings" (int[] of <see cref="UserCredentialNameEncoding"/>).</summary>
    public static ValueId SupportedUserNameEncodings(byte endpoint = 0) => V(endpoint, "supportedUserNameEncodings");
    /// <summary>"supportedUserTypes" (int[] of <see cref="UserCredentialUserType"/>).</summary>
    public static ValueId SupportedUserTypes(byte endpoint = 0) => V(endpoint, "supportedUserTypes");
    /// <summary>"supportsCredentialChecksum".</summary>
    public static ValueId SupportsCredentialChecksum(byte endpoint = 0) => V(endpoint, "supportsCredentialChecksum");
    /// <summary>"supportsAdminCode".</summary>
    public static ValueId SupportsAdminCode(byte endpoint = 0) => V(endpoint, "supportsAdminCode");
    /// <summary>"supportsAdminCodeDeactivation".</summary>
    public static ValueId SupportsAdminCodeDeactivation(byte endpoint = 0) => V(endpoint, "supportsAdminCodeDeactivation");
    /// <summary>"supportedCredentialTypes" (int[] of <see cref="UserCredentialType"/>).</summary>
    public static ValueId SupportedCredentialTypes(byte endpoint = 0) => V(endpoint, "supportedCredentialTypes");
    /// <summary>"credentialCapabilities"[type] (<see cref="UserCredentialCapability"/>).</summary>
    public static ValueId CredentialCapabilities(UserCredentialType type, byte endpoint = 0) => V(endpoint, "credentialCapabilities", Cch.Key((int)type));
    /// <summary>"allUsersChecksum".</summary>
    public static ValueId AllUsersChecksum(byte endpoint = 0) => V(endpoint, "allUsersChecksum");
    /// <summary>"supportedKeyLockerEntryTypes" (int[] of <see cref="UserCredentialKeyLockerEntryType"/>, version 2).</summary>
    public static ValueId SupportedKeyLockerEntryTypes(byte endpoint = 0) => V(endpoint, "supportedKeyLockerEntryTypes");
    /// <summary>"keyLockerCapabilities"[type] (<see cref="UserCredentialKeyLockerEntryCapability"/>, version 2).</summary>
    public static ValueId KeyLockerCapabilities(UserCredentialKeyLockerEntryType type, byte endpoint = 0) => V(endpoint, "keyLockerCapabilities", Cch.Key((int)type));
    /// <summary>"userType"[userId].</summary>
    public static ValueId UserType(int userId, byte endpoint = 0) => V(endpoint, "userType", Cch.Key(userId));
    /// <summary>"userActive"[userId].</summary>
    public static ValueId UserActive(int userId, byte endpoint = 0) => V(endpoint, "userActive", Cch.Key(userId));
    /// <summary>"credentialRule"[userId].</summary>
    public static ValueId CredentialRule(int userId, byte endpoint = 0) => V(endpoint, "credentialRule", Cch.Key(userId));
    /// <summary>"expiringTimeoutMinutes"[userId].</summary>
    public static ValueId ExpiringTimeoutMinutes(int userId, byte endpoint = 0) => V(endpoint, "expiringTimeoutMinutes", Cch.Key(userId));
    /// <summary>"userName"[userId].</summary>
    public static ValueId UserName(int userId, byte endpoint = 0) => V(endpoint, "userName", Cch.Key(userId));
    /// <summary>"userModifierType"[userId].</summary>
    public static ValueId UserModifierType(int userId, byte endpoint = 0) => V(endpoint, "userModifierType", Cch.Key(userId));
    /// <summary>"userModifierNodeId"[userId].</summary>
    public static ValueId UserModifierNodeId(int userId, byte endpoint = 0) => V(endpoint, "userModifierNodeId", Cch.Key(userId));
    /// <summary>"userChecksum"[userId].</summary>
    public static ValueId UserChecksum(int userId, byte endpoint = 0) => V(endpoint, "userChecksum", Cch.Key(userId));
    /// <summary>"credentialOwner"[type &lt;&lt; 16 | slot] (user ID).</summary>
    public static ValueId CredentialOwner(UserCredentialType type, int slot, byte endpoint = 0) => V(endpoint, "credentialOwner", SlotKey((int)type, slot));
    /// <summary>"credentialModifierType"[type &lt;&lt; 16 | slot].</summary>
    public static ValueId CredentialModifierType(UserCredentialType type, int slot, byte endpoint = 0) => V(endpoint, "credentialModifierType", SlotKey((int)type, slot));
    /// <summary>"credentialModifierNodeId"[type &lt;&lt; 16 | slot].</summary>
    public static ValueId CredentialModifierNodeId(UserCredentialType type, int slot, byte endpoint = 0) => V(endpoint, "credentialModifierNodeId", SlotKey((int)type, slot));
    /// <summary>"credential"[type &lt;&lt; 16 | slot] (secret: string for PIN codes/passwords, byte[] otherwise).</summary>
    public static ValueId Credential(UserCredentialType type, int slot, byte endpoint = 0) => V(endpoint, "credential", SlotKey((int)type, slot));
    /// <summary>"adminPinCode" (secret).</summary>
    public static ValueId AdminPinCode(byte endpoint = 0) => V(endpoint, "adminPinCode");
    /// <summary>"keyLockerEntry"[type &lt;&lt; 16 | slot] (occupied, version 2).</summary>
    public static ValueId KeyLockerEntry(UserCredentialKeyLockerEntryType type, int slot, byte endpoint = 0) => V(endpoint, "keyLockerEntry", SlotKey((int)type, slot));

    /// <summary>
    /// The canonical form of a credential: PIN codes (UTF-8) and passwords (UTF-16BE) as strings, everything else as bytes.
    /// </summary>
    public static object NormalizeCredentialData(UserCredentialType type, ReadOnlySpan<byte> data) => type switch
    {
        UserCredentialType.PINCode => Encoding.UTF8.GetString(data),
        UserCredentialType.Password => Encoding.BigEndianUnicode.GetString(data),
        _ => data.ToArray(),
    };

    /// <summary>Encodes a text credential for the wire (passwords as UTF-16BE, everything else as UTF-8).</summary>
    public static byte[] EncodeCredentialData(UserCredentialType type, string data) =>
        type == UserCredentialType.Password ? Encoding.BigEndianUnicode.GetBytes(data) : Encoding.UTF8.GetBytes(data);

    /// <summary>The most compact encoding out of <paramref name="supported"/> that can represent <paramref name="name"/> (null: none).</summary>
    public static UserCredentialNameEncoding? ChooseNameEncoding(string name, IReadOnlyCollection<UserCredentialNameEncoding> supported)
    {
        var max = 0;
        foreach (var c in name) max = Math.Max(max, c);
        if (max <= 0x7F && supported.Contains(UserCredentialNameEncoding.ASCII)) return UserCredentialNameEncoding.ASCII;
        if (max <= 0xFF && supported.Contains(UserCredentialNameEncoding.ExtendedASCII)) return UserCredentialNameEncoding.ExtendedASCII;
        if (supported.Contains(UserCredentialNameEncoding.UTF16BE)) return UserCredentialNameEncoding.UTF16BE;
        return null;
    }

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.UserCredential, 2, new Dictionary<byte, CcParser>
    {
        [UserCapabilitiesGet] = (_, _) => new UserCredentialUserCapabilitiesGet(),
        [UserCapabilitiesReport] = UserCredentialUserCapabilitiesReport.Parse,
        [CredentialCapabilitiesGet] = (_, _) => new UserCredentialCredentialCapabilitiesGet(),
        [CredentialCapabilitiesReport] = UserCredentialCredentialCapabilitiesReport.Parse,
        [UserSet] = UserCredentialUserSet.Parse,
        [UserGet] = UserCredentialUserGet.Parse,
        [UserReport] = UserCredentialUserReport.Parse,
        [CredentialSet] = UserCredentialCredentialSet.Parse,
        [CredentialGet] = UserCredentialCredentialGet.Parse,
        [CredentialReport] = UserCredentialCredentialReport.Parse,
        [CredentialLearnStart] = UserCredentialCredentialLearnStart.Parse,
        [CredentialLearnCancel] = (_, _) => new UserCredentialCredentialLearnCancel(),
        [CredentialLearnReport] = UserCredentialCredentialLearnReport.Parse,
        [UserCredentialAssociationSet] = global::CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.UserCredentialAssociationSet.Parse,
        [UserCredentialAssociationReport] = global::CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.UserCredentialAssociationReport.Parse,
        [AllUsersChecksumGet] = (_, _) => new UserCredentialAllUsersChecksumGet(),
        [AllUsersChecksumReport] = UserCredentialAllUsersChecksumReport.Parse,
        [UserChecksumGet] = UserCredentialUserChecksumGet.Parse,
        [UserChecksumReport] = UserCredentialUserChecksumReport.Parse,
        [CredentialChecksumGet] = UserCredentialCredentialChecksumGet.Parse,
        [CredentialChecksumReport] = UserCredentialCredentialChecksumReport.Parse,
        [AdminPinCodeSet] = UserCredentialAdminPinCodeSet.Parse,
        [AdminPinCodeGet] = (_, _) => new UserCredentialAdminPinCodeGet(),
        [AdminPinCodeReport] = UserCredentialAdminPinCodeReport.Parse,
        [KeyLockerCapabilitiesGet] = (_, _) => new UserCredentialKeyLockerCapabilitiesGet(),
        [KeyLockerCapabilitiesReport] = UserCredentialKeyLockerCapabilitiesReport.Parse,
        [KeyLockerEntrySet] = UserCredentialKeyLockerEntrySet.Parse,
        [KeyLockerEntryGet] = UserCredentialKeyLockerEntryGet.Parse,
        [KeyLockerEntryReport] = UserCredentialKeyLockerEntryReport.Parse,
    })
    {
        // zwave-js defines no SET_VALUE / POLL_VALUE for this CC: all its values are internal.
        Interviewer = new UserCredentialInterviewer(),
    };

    // ---- shared helpers ----

    internal static void Validate(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }

    /// <summary>zwave-js <c>stripControlCharacters</c>: cut at the first NUL, drop control and bidi characters.</summary>
    internal static string StripControlCharacters(string s)
    {
        var nul = s.IndexOf('\0');
        if (nul >= 0) s = s[..nul];
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            int v = c;
            if (v <= 0x1F || v is >= 0x7F and <= 0x9F || v is 0x061C or 0x200E or 0x200F or 0x2028 or 0x2029
                || v is >= 0x202A and <= 0x202E || v is >= 0x2066 and <= 0x2069) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    internal static string DecodeName(UserCredentialNameEncoding encoding, ReadOnlySpan<byte> data)
    {
        string name;
        if (encoding == UserCredentialNameEncoding.UTF16BE)
        {
            Validate(data.Length % 2 == 0, "A UTF-16BE user name must have an even length.");
            name = Encoding.BigEndianUnicode.GetString(data);
        }
        else
        {
            // ASCII and Extended ASCII use one byte per character, read as ISO-8859-1.
            name = Encoding.Latin1.GetString(data);
        }
        return StripControlCharacters(name);
    }

    internal static byte[] EncodeName(UserCredentialNameEncoding encoding, string name)
    {
        if (encoding == UserCredentialNameEncoding.UTF16BE) return Encoding.BigEndianUnicode.GetBytes(name);
        var max = encoding == UserCredentialNameEncoding.ExtendedASCII ? 0xFF : 0x7F;
        var ret = new byte[name.Length];
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] > max)
                throw new ArgumentException($"The user name cannot be encoded as {(encoding == UserCredentialNameEncoding.ExtendedASCII ? "Extended ASCII" : "ASCII")}.");
            ret[i] = (byte)name[i];
        }
        return ret;
    }

    internal static int[] ParseMask<T>(ReadOnlySpan<byte> mask) where T : struct, Enum =>
        [.. BitMask.Parse(mask, 0).Where(v => v <= byte.MaxValue && Enum.IsDefined(typeof(T), (byte)v))];

    /// <summary>The CC version a parsed command is evaluated with (zwave-js <c>getEffectiveCCVersion</c>: unknown → implemented).</summary>
    internal static byte EffectiveVersion(CcFrame frame, CcContext context)
    {
        var v = context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, CommandClasses.UserCredential);
        return v == 0 ? (byte)2 : v;
    }

    internal static int? AsInt(object? value) => value switch
    {
        null => null,
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => Cch.ToInt(value),
        Enum e => Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>The per-user values zwave-js removes when a user is deleted (credential values are not included).</summary>
    internal static IEnumerable<ValueId> UserValueIds(int userId, byte endpoint) =>
    [
        UserType(userId, endpoint), UserActive(userId, endpoint), CredentialRule(userId, endpoint), ExpiringTimeoutMinutes(userId, endpoint),
        UserName(userId, endpoint), UserModifierType(userId, endpoint), UserModifierNodeId(userId, endpoint), UserChecksum(userId, endpoint),
    ];

    /// <summary>The values zwave-js removes when a credential is deleted.</summary>
    internal static IEnumerable<ValueId> CredentialValueIds(UserCredentialType type, int slot, byte endpoint) =>
    [
        Credential(type, slot, endpoint), CredentialOwner(type, slot, endpoint),
        CredentialModifierType(type, slot, endpoint), CredentialModifierNodeId(type, slot, endpoint),
    ];

    /// <summary>
    /// The stored credentials with their owner. Stored values cannot be listed, so every slot of the supported types is
    /// looked up (all slots of all types while the capabilities are unknown).
    /// </summary>
    internal static IEnumerable<(UserCredentialType Type, int Slot, int Owner)> StoredCredentials(Func<ValueId, object?> storedValue, byte endpoint)
    {
        var types = Sg1.Enums<UserCredentialType>(storedValue(SupportedCredentialTypes(endpoint)))
            ?? [.. Enum.GetValues<UserCredentialType>().Where(t => t != UserCredentialType.None)];
        foreach (var type in types)
        {
            var slots = storedValue(CredentialCapabilities(type, endpoint)) is UserCredentialCapability c ? c.NumberOfCredentialSlots : ushort.MaxValue;
            for (var slot = 1; slot <= slots; slot++)
                if (AsInt(storedValue(CredentialOwner(type, slot, endpoint))) is { } owner) yield return (type, slot, owner);
        }
    }

    /// <summary>The stored user IDs, in ascending order (see <see cref="StoredCredentials"/>).</summary>
    internal static IEnumerable<int> StoredUsers(Func<ValueId, object?> storedValue, byte endpoint)
    {
        var users = AsInt(storedValue(SupportedUsers(endpoint))) ?? ushort.MaxValue;
        for (var userId = 1; userId <= users; userId++)
            if (storedValue(UserType(userId, endpoint)) is not null) yield return userId;
    }

    /// <summary>Ports zwave-js <c>UserCredentialCC.interview</c> and <c>refreshValues</c>.</summary>
    private sealed class UserCredentialInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying user capabilities...");
            var userCaps = await ctx.GetAsync(new UserCredentialUserCapabilitiesGet(), ct).ConfigureAwait(false);
            if (userCaps.IsFailure)
            {
                ctx.Log("User capabilities query timed out - skipping interview");
                return userCaps.Ok();
            }

            // CL:0083.01.21.00.4: with 0 supported users the node operates in User Code CC mode.
            if (userCaps.Value!.NumberOfSupportedUsers == 0)
            {
                ctx.Log("Node reports 0 supported users and operates in User Code CC mode, skipping the rest of the interview...");
                return Result.Success();
            }

            ctx.Log("querying credential capabilities...");
            var credCaps = await ctx.GetAsync(new UserCredentialCredentialCapabilitiesGet(), ct).ConfigureAwait(false);
            if (credCaps.IsFailure)
            {
                ctx.Log("Credential capabilities query timed out - skipping interview");
                return credCaps.Ok();
            }

            if (ctx.Version >= 2)
            {
                ctx.Log("querying key locker capabilities...");
                await ctx.GetAsync(new UserCredentialKeyLockerCapabilitiesGet(), ct).ConfigureAwait(false);
            }

            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var ep = ctx.EndpointIndex;
            var supportedUsers = AsInt(ctx.GetValue(SupportedUsers(ep)));
            // CL:0083.01.21.00.4: User Code CC is used instead.
            if (supportedUsers == 0) return Result.Success();

            var supportsAllUsersChecksum = ctx.GetValue(SupportsAllUsersChecksum(ep)) is true;
            var supportsUserChecksum = ctx.GetValue(SupportsUserChecksum(ep)) is true;
            var supportsAdminCode = ctx.GetValue(SupportsAdminCode(ep)) is true;
            var keyLockerTypes = ctx.GetValue(SupportedKeyLockerEntryTypes(ep)) is System.Collections.IEnumerable list
                ? list.Cast<object?>().Select(AsInt).Where(v => v is not null).Select(v => (UserCredentialKeyLockerEntryType)v!.Value).ToList()
                : [];

            var skipFullSync = false;
            int? allUsersChecksum = null;
            if (supportsAllUsersChecksum)
            {
                var r = await ctx.GetAsync(new UserCredentialAllUsersChecksumGet(), ct).ConfigureAwait(false);
                if (r.IsSuccess) allUsersChecksum = r.Value!.Checksum;
                var cached = AsInt(ctx.GetValue(AllUsersChecksum(ep)));
                if (allUsersChecksum is not null && cached is not null && allUsersChecksum == cached)
                {
                    ctx.Log("all-users checksum unchanged, skipping full sync");
                    skipFullSync = true;
                }
            }

            if (!skipFullSync)
            {
                var stored = StoredUsersWithCredentials(ctx);
                int nextUserId = 0, previousUserId = 0;
                var reachedEndOfList = false;
                do
                {
                    ctx.Log($"querying user with UUID {nextUserId}...");
                    var user = await ctx.GetAsync(new UserCredentialUserGet((ushort)nextUserId), ct).ConfigureAwait(false);
                    if (user.IsFailure) break;
                    if (user.Value!.UserId == 0)
                    {
                        // The device reports UUID 0 when it has no users.
                        reachedEndOfList = true;
                        break;
                    }
                    int currentUserId = user.Value.UserId;

                    // Purge cached data of users in the gap between the last reported user and this one.
                    foreach (var gap in stored.Keys.Where(u => u > previousUserId && u < currentUserId).ToList()) PurgeUser(ctx, gap, stored);

                    int? userChecksum = null;
                    var syncCredentials = true;
                    if (supportsUserChecksum)
                    {
                        var c = await ctx.GetAsync(new UserCredentialUserChecksumGet((ushort)currentUserId), ct).ConfigureAwait(false);
                        if (c.IsSuccess) userChecksum = c.Value!.Checksum;
                        var cachedUserChecksum = AsInt(ctx.GetValue(UserChecksum(currentUserId, ep)));
                        if (userChecksum is not null && cachedUserChecksum is not null && userChecksum == cachedUserChecksum)
                        {
                            ctx.Log($"user {currentUserId} checksum unchanged, skipping credential sync");
                            syncCredentials = false;
                        }
                    }

                    if (syncCredentials)
                    {
                        var complete = await QueryCredentialsForUserAsync(ctx, currentUserId, stored.GetValueOrDefault(currentUserId) ?? [], ct).ConfigureAwait(false);
                        // Only after a complete walk, so the next refresh repeats an incomplete one.
                        if (complete && userChecksum is not null) ctx.SetValue(UserChecksum(currentUserId, ep), userChecksum);
                    }

                    previousUserId = currentUserId;
                    nextUserId = user.Value.NextUserId ?? 0;
                    if (nextUserId == 0) reachedEndOfList = true;
                } while (nextUserId > 0);

                if (reachedEndOfList)
                {
                    foreach (var userId in stored.Keys.Where(u => u > previousUserId).ToList()) PurgeUser(ctx, userId, stored);
                    if (allUsersChecksum is not null) ctx.SetValue(AllUsersChecksum(ep), allUsersChecksum);
                }
            }

            if (supportsAdminCode)
            {
                ctx.Log("querying admin PIN code...");
                await ctx.GetAsync(new UserCredentialAdminPinCodeGet(), ct).ConfigureAwait(false);
            }

            if (ctx.Version >= 2 && keyLockerTypes.Count > 0)
            {
                foreach (var entryType in keyLockerTypes)
                {
                    if (ctx.GetValue(KeyLockerCapabilities(entryType, ep)) is not UserCredentialKeyLockerEntryCapability entry) continue;
                    for (var slot = 1; slot <= entry.NumberOfEntrySlots; slot++)
                    {
                        ctx.Log($"querying key locker entry type {(int)entryType}, slot {slot}...");
                        await ctx.GetAsync(new UserCredentialKeyLockerEntryGet(entryType, (ushort)slot), ct).ConfigureAwait(false);
                    }
                }
            }

            return Result.Success();
        }

        // zwave-js getCachedUsersAndCredentials: the stored users and owners of credentials, with their credentials.
        private static SortedDictionary<int, List<(UserCredentialType Type, int Slot)>> StoredUsersWithCredentials(ICcInterviewContext ctx)
        {
            var ret = new SortedDictionary<int, List<(UserCredentialType Type, int Slot)>>();
            foreach (var userId in StoredUsers(ctx.GetValue, ctx.EndpointIndex)) ret[userId] = [];
            foreach (var (type, slot, owner) in StoredCredentials(ctx.GetValue, ctx.EndpointIndex))
            {
                if (owner == 0) continue; // no user
                if (!ret.TryGetValue(owner, out var credentials)) ret[owner] = credentials = [];
                credentials.Add((type, slot));
            }
            return ret;
        }

        private static void Clear(ICcInterviewContext ctx, IEnumerable<ValueId> ids)
        {
            foreach (var update in Sg1.Clear(ids, ctx.GetValue)) ctx.SetValue(update.Id, null);
        }

        private static void PurgeUser(ICcInterviewContext ctx, int userId, SortedDictionary<int, List<(UserCredentialType Type, int Slot)>> stored)
        {
            Clear(ctx, UserValueIds(userId, ctx.EndpointIndex));
            foreach (var (type, slot) in stored[userId]) PurgeCredential(ctx, userId, type, slot);
            stored.Remove(userId);
        }

        private static void PurgeCredential(ICcInterviewContext ctx, int userId, UserCredentialType type, int slot)
        {
            // Keep the credential if it moved to another user since the walk started.
            if (AsInt(ctx.GetValue(CredentialOwner(type, slot, ctx.EndpointIndex))) != userId) return;
            Clear(ctx, CredentialValueIds(type, slot, ctx.EndpointIndex));
        }

        /// <summary>
        /// Reads all credentials of a user and purges the stored ones the node no longer reports. Returns whether the walk
        /// reached the end of the list.
        /// </summary>
        private static async Task<bool> QueryCredentialsForUserAsync(ICcInterviewContext ctx, int userId,
            List<(UserCredentialType Type, int Slot)> storedCredentials, CancellationToken ct)
        {
            var nextType = UserCredentialType.None;
            var nextSlot = 0;
            var reported = new HashSet<(UserCredentialType Type, int Slot)>();
            (UserCredentialType Type, int Slot) last = default;
            var reachedEndOfList = false;
            do
            {
                ctx.Log($"querying credential for user {userId}, type {(int)nextType}, slot {nextSlot}...");
                var cred = await ctx.GetAsync(new UserCredentialCredentialGet((ushort)userId, nextType, (ushort)nextSlot), ct).ConfigureAwait(false);
                if (cred.IsFailure) break;
                if (cred.Value!.CredentialSlot == 0)
                {
                    // The node reports slot 0 when the user has no credentials.
                    reachedEndOfList = true;
                    break;
                }
                last = (cred.Value.CredentialType, cred.Value.CredentialSlot);
                reported.Add(last);
                nextType = cred.Value.NextCredentialType ?? UserCredentialType.None;
                nextSlot = cred.Value.NextCredentialSlot ?? 0;
                if (nextType == UserCredentialType.None && nextSlot == 0) reachedEndOfList = true;
            } while (nextType != UserCredentialType.None || nextSlot != 0);

            // Credentials after the last reported one are only purged when the walk reached the end.
            foreach (var key in storedCredentials)
            {
                if (reported.Contains(key) || (!reachedEndOfList && key.CompareTo(last) > 0)) continue;
                PurgeCredential(ctx, userId, key.Type, key.Slot);
            }
            return reachedEndOfList;
        }
    }
}

// ============================================================
// Capabilities
// ============================================================

/// <summary>Asks for the user capabilities.</summary>
public sealed class UserCredentialUserCapabilitiesGet : CcGet<UserCredentialUserCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserCapabilitiesGet;
}

/// <summary>The user capabilities.</summary>
/// <param name="numberOfSupportedUsers">Number of users (0: the node uses User Code CC instead).</param>
/// <param name="supportedCredentialRules">Supported credential rules.</param>
/// <param name="maxUserNameLength">Longest user name.</param>
/// <param name="supportsUserSchedule">Whether user schedules are supported.</param>
/// <param name="supportsAllUsersChecksum">Whether the all-users checksum is supported.</param>
/// <param name="supportsUserChecksum">Whether per-user checksums are supported.</param>
/// <param name="supportedUserNameEncodings">Supported name encodings.</param>
/// <param name="supportedUserTypes">Supported user types.</param>
public sealed class UserCredentialUserCapabilitiesReport(ushort numberOfSupportedUsers, IReadOnlyList<UserCredentialRule> supportedCredentialRules,
    byte maxUserNameLength, bool supportsUserSchedule, bool supportsAllUsersChecksum, bool supportsUserChecksum,
    IReadOnlyList<UserCredentialNameEncoding> supportedUserNameEncodings, IReadOnlyList<UserCredentialUserType> supportedUserTypes) : CommandClass
{
    /// <summary>Number of users.</summary>
    public ushort NumberOfSupportedUsers => numberOfSupportedUsers;
    /// <summary>Supported credential rules.</summary>
    public IReadOnlyList<UserCredentialRule> SupportedCredentialRules => supportedCredentialRules;
    /// <summary>Longest user name.</summary>
    public byte MaxUserNameLength => maxUserNameLength;
    /// <summary>Whether user schedules are supported.</summary>
    public bool SupportsUserSchedule => supportsUserSchedule;
    /// <summary>Whether the all-users checksum is supported.</summary>
    public bool SupportsAllUsersChecksum => supportsAllUsersChecksum;
    /// <summary>Whether per-user checksums are supported.</summary>
    public bool SupportsUserChecksum => supportsUserChecksum;
    /// <summary>Supported name encodings.</summary>
    public IReadOnlyList<UserCredentialNameEncoding> SupportedUserNameEncodings => supportedUserNameEncodings;
    /// <summary>Supported user types.</summary>
    public IReadOnlyList<UserCredentialUserType> SupportedUserTypes => supportedUserTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserCapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var rules = BitMask.Encode(supportedCredentialRules.Select(r => (int)r), (int)UserCredentialRule.Triple, 0);
        var encodings = BitMask.Encode(supportedUserNameEncodings.Select(e => (int)e), (int)UserCredentialNameEncoding.UTF16BE, 0);
        var flags = (supportsUserSchedule ? 0x80 : 0) | (supportsAllUsersChecksum ? 0x40 : 0) | (supportsUserChecksum ? 0x20 : 0)
            | ((encodings[0] & 0b111) << 2);
        var types = BitMask.Encode(supportedUserTypes.Select(t => (int)t), (int)UserCredentialUserType.RemoteOnly, 0);
        writer.UInt16(numberOfSupportedUsers).Byte(rules[0]).Byte(maxUserNameLength).Byte((byte)flags).Byte((byte)types.Length).Bytes(types);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() =>
    [
        new(Value("supportedUsers"), (int)numberOfSupportedUsers),
        new(Value("supportedCredentialRules"), supportedCredentialRules.Select(r => (int)r).ToArray()),
        new(Value("maxUserNameLength"), (int)maxUserNameLength),
        new(Value("supportsUserSchedule"), supportsUserSchedule),
        new(Value("supportsAllUsersChecksum"), supportsAllUsersChecksum),
        new(Value("supportsUserChecksum"), supportsUserChecksum),
        new(Value("supportedUserNameEncodings"), supportedUserNameEncodings.Select(e => (int)e).ToArray()),
        new(Value("supportedUserTypes"), supportedUserTypes.Select(t => (int)t).ToArray()),
    ];

    internal static UserCredentialUserCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var users = r.ReadUInt16();
        var rules = UserCredentialCc.ParseMask<UserCredentialRule>([r.ReadByte()]).Select(v => (UserCredentialRule)v).ToArray();
        var maxName = r.ReadByte();
        var flags = r.ReadByte();
        var encodingMask = (byte)((flags >> 2) & 0b111);
        UserCredentialNameEncoding[] encodings = encodingMask == 0
            ? [UserCredentialNameEncoding.ASCII, UserCredentialNameEncoding.ExtendedASCII, UserCredentialNameEncoding.UTF16BE] // all, per spec
            : [.. UserCredentialCc.ParseMask<UserCredentialNameEncoding>([encodingMask]).Select(v => (UserCredentialNameEncoding)v)];
        var typesLength = r.ReadByte();
        var types = UserCredentialCc.ParseMask<UserCredentialUserType>(r.ReadBytes(typesLength)).Select(v => (UserCredentialUserType)v).ToArray();
        return new UserCredentialUserCapabilitiesReport(users, rules, maxName, (flags & 0x80) != 0, (flags & 0x40) != 0, (flags & 0x20) != 0, encodings, types);
    }
}

/// <summary>Asks for the credential capabilities.</summary>
public sealed class UserCredentialCredentialCapabilitiesGet : CcGet<UserCredentialCredentialCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialCapabilitiesGet;
}

/// <summary>The credential capabilities.</summary>
/// <param name="supportsCredentialChecksum">Whether credential checksums are supported.</param>
/// <param name="supportsAdminCode">Whether an admin code is supported.</param>
/// <param name="supportsAdminCodeDeactivation">Whether the admin code can be deactivated.</param>
/// <param name="credentialTypes">Capabilities per credential type, in wire order.</param>
public sealed class UserCredentialCredentialCapabilitiesReport(bool supportsCredentialChecksum, bool supportsAdminCode, bool supportsAdminCodeDeactivation,
    IReadOnlyList<KeyValuePair<UserCredentialType, UserCredentialCapability>> credentialTypes) : CommandClass
{
    /// <summary>Whether credential checksums are supported.</summary>
    public bool SupportsCredentialChecksum => supportsCredentialChecksum;
    /// <summary>Whether an admin code is supported.</summary>
    public bool SupportsAdminCode => supportsAdminCode;
    /// <summary>Whether the admin code can be deactivated.</summary>
    public bool SupportsAdminCodeDeactivation => supportsAdminCodeDeactivation;
    /// <summary>Capabilities per credential type.</summary>
    public IReadOnlyList<KeyValuePair<UserCredentialType, UserCredentialCapability>> CredentialTypes => credentialTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialCapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)((supportsCredentialChecksum ? 0x80 : 0) | (supportsAdminCode ? 0x40 : 0) | (supportsAdminCodeDeactivation ? 0x20 : 0)));
        writer.Byte((byte)credentialTypes.Count);
        foreach (var (t, _) in credentialTypes) writer.Byte((byte)t);
        foreach (var (_, c) in credentialTypes) writer.Byte(c.SupportsCredentialLearn ? (byte)0x80 : (byte)0);
        foreach (var (_, c) in credentialTypes) writer.UInt16((ushort)c.NumberOfCredentialSlots);
        foreach (var (_, c) in credentialTypes) writer.Byte((byte)c.MinCredentialLength);
        foreach (var (_, c) in credentialTypes) writer.Byte((byte)c.MaxCredentialLength);
        foreach (var (_, c) in credentialTypes) writer.Byte((byte)(c.CredentialLearnRecommendedTimeout ?? 0));
        foreach (var (_, c) in credentialTypes) writer.Byte((byte)(c.CredentialLearnNumberOfSteps ?? 0));
        foreach (var (_, c) in credentialTypes) writer.Byte((byte)c.MaxCredentialHashLength);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new(Value("supportsCredentialChecksum"), supportsCredentialChecksum);
        yield return new(Value("supportsAdminCode"), supportsAdminCode);
        yield return new(Value("supportsAdminCodeDeactivation"), supportsAdminCodeDeactivation);
        yield return new(Value("supportedCredentialTypes"), credentialTypes.Select(t => (int)t.Key).ToArray());
        foreach (var (t, c) in credentialTypes) yield return new(Value("credentialCapabilities", Cch.Key((int)t)), c);
    }

    internal static UserCredentialCredentialCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var flags = p[0];
        int n = p[1];
        if (p.Length < 2 + n * 9) throw new PayloadTooShortException(2 + n * 9, p.Length);
        int typeOff = 2, learnOff = typeOff + n, slotsOff = learnOff + n, minOff = slotsOff + n * 2, maxOff = minOff + n,
            timeoutOff = maxOff + n, stepsOff = timeoutOff + n, hashOff = stepsOff + n;
        var types = new List<KeyValuePair<UserCredentialType, UserCredentialCapability>>(n);
        for (var i = 0; i < n; i++)
        {
            var learn = (p[learnOff + i] & 0x80) != 0;
            int slots = (p[slotsOff + i * 2] << 8) | p[slotsOff + i * 2 + 1];
            int timeout = p[timeoutOff + i], steps = p[stepsOff + i];
            if (learn)
            {
                UserCredentialCc.Validate(timeout > 0 && steps > 0, "Credential learn needs a timeout and steps.");
                types.Add(new((UserCredentialType)p[typeOff + i], new(slots, p[minOff + i], p[maxOff + i], p[hashOff + i], true, timeout, steps)));
            }
            else
            {
                UserCredentialCc.Validate(timeout == 0 && steps == 0, "Learn timeout and steps must be 0 without credential learn.");
                types.Add(new((UserCredentialType)p[typeOff + i], new(slots, p[minOff + i], p[maxOff + i], p[hashOff + i], false)));
            }
        }
        return new UserCredentialCredentialCapabilitiesReport((flags & 0x80) != 0, (flags & 0x40) != 0, (flags & 0x20) != 0, types);
    }
}

/// <summary>Asks for the key locker capabilities (version 2).</summary>
public sealed class UserCredentialKeyLockerCapabilitiesGet : CcGet<UserCredentialKeyLockerCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.KeyLockerCapabilitiesGet;
}

/// <summary>The key locker capabilities (version 2).</summary>
/// <param name="keyLockerCapabilities">Capabilities per entry type, in wire order.</param>
public sealed class UserCredentialKeyLockerCapabilitiesReport(
    IReadOnlyList<KeyValuePair<UserCredentialKeyLockerEntryType, UserCredentialKeyLockerEntryCapability>> keyLockerCapabilities) : CommandClass
{
    private byte _effectiveVersion = 2;

    /// <summary>Capabilities per entry type.</summary>
    public IReadOnlyList<KeyValuePair<UserCredentialKeyLockerEntryType, UserCredentialKeyLockerEntryCapability>> KeyLockerCapabilities => keyLockerCapabilities;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.KeyLockerCapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)keyLockerCapabilities.Count);
        foreach (var (t, _) in keyLockerCapabilities) writer.Byte((byte)t);
        foreach (var (_, c) in keyLockerCapabilities) writer.UInt16((ushort)c.NumberOfEntrySlots);
        foreach (var (_, c) in keyLockerCapabilities) writer.UInt16((ushort)c.MinEntryDataLength);
        foreach (var (_, c) in keyLockerCapabilities) writer.UInt16((ushort)c.MaxEntryDataLength);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        // This command only exists in version 2: ignored when the node advertises a lower version.
        if (_effectiveVersion < 2) yield break;
        yield return new(Value("supportedKeyLockerEntryTypes"), keyLockerCapabilities.Select(t => (int)t.Key).ToArray());
        foreach (var (t, c) in keyLockerCapabilities) yield return new(Value("keyLockerCapabilities", Cch.Key((int)t)), c);
    }

    internal static UserCredentialKeyLockerCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        int n = p[0];
        if (p.Length < 1 + n * 7) throw new PayloadTooShortException(1 + n * 7, p.Length);
        int typeOff = 1, slotsOff = typeOff + n, minOff = slotsOff + n * 2, maxOff = minOff + n * 2;
        var caps = new List<KeyValuePair<UserCredentialKeyLockerEntryType, UserCredentialKeyLockerEntryCapability>>(n);
        for (var i = 0; i < n; i++)
        {
            caps.Add(new((UserCredentialKeyLockerEntryType)p[typeOff + i], new(
                (p[slotsOff + i * 2] << 8) | p[slotsOff + i * 2 + 1],
                (p[minOff + i * 2] << 8) | p[minOff + i * 2 + 1],
                (p[maxOff + i * 2] << 8) | p[maxOff + i * 2 + 1])));
        }
        return new UserCredentialKeyLockerCapabilitiesReport(caps) { _effectiveVersion = UserCredentialCc.EffectiveVersion(frame, context) };
    }
}

// ============================================================
// Users
// ============================================================

/// <summary>Adds, modifies or deletes a user (user ID 0 with Delete: all users). Answered by a User Report.</summary>
/// <param name="operationType">Add, modify or delete.</param>
/// <param name="userId">The user.</param>
/// <param name="userType">User type (required for add/modify).</param>
/// <param name="active">Whether the user is active (required for add/modify).</param>
/// <param name="credentialRule">Credential rule (default single).</param>
/// <param name="expiringTimeoutMinutes">Timeout for expiring users (required for them).</param>
/// <param name="nameEncoding">Name encoding (required for add/modify; see <see cref="UserCredentialCc.ChooseNameEncoding"/>).</param>
/// <param name="userName">User name.</param>
public sealed class UserCredentialUserSet(UserCredentialOperationType operationType, ushort userId, UserCredentialUserType? userType = null,
    bool? active = null, UserCredentialRule? credentialRule = null, ushort? expiringTimeoutMinutes = null,
    UserCredentialNameEncoding? nameEncoding = null, string? userName = null) : CcGet<UserCredentialUserReport>
{
    private readonly bool _delete = operationType == UserCredentialOperationType.Delete;

    /// <summary>Add, modify or delete.</summary>
    public UserCredentialOperationType OperationType => operationType;
    /// <summary>The user.</summary>
    public ushort UserId => userId;
    /// <summary>User type.</summary>
    public UserCredentialUserType? UserType => _delete ? null : userType;
    /// <summary>Whether the user is active.</summary>
    public bool? Active => _delete ? null : active;
    /// <summary>Credential rule.</summary>
    public UserCredentialRule? CredentialRule => _delete ? null : credentialRule;
    /// <summary>Timeout for expiring users.</summary>
    public ushort? ExpiringTimeoutMinutes => _delete ? null : expiringTimeoutMinutes;
    /// <summary>Name encoding.</summary>
    public UserCredentialNameEncoding? NameEncoding => _delete ? null : nameEncoding;
    /// <summary>User name.</summary>
    public string? UserName => _delete ? null : userName;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserSet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialUserReport report) =>
        report.ReportType != UserCredentialUserReportType.ResponseToGet && report.UserId == userId;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (_delete)
        {
            writer.Byte((byte)((byte)operationType & 0b11)).UInt16(userId);
            return;
        }
        if (UserType is not { } type) throw new ArgumentException("User type must be set for Add/Modify operations.");
        if (Active is not { } isActive) throw new ArgumentException("The active flag must be set for Add/Modify operations.");
        if (NameEncoding is not { } encoding) throw new ArgumentException("Name encoding must be set for Add/Modify operations.");
        ushort timeout = 0;
        if (type == UserCredentialUserType.Expiring)
            timeout = ExpiringTimeoutMinutes ?? throw new ArgumentException("Expiring timeout minutes must be set for the Expiring user type.");
        var name = UserCredentialCc.EncodeName(encoding, UserName ?? "");
        writer.Byte((byte)((byte)operationType & 0b11)).UInt16(userId).Byte((byte)type).Byte(isActive ? (byte)1 : (byte)0)
            .Byte((byte)(CredentialRule ?? UserCredentialRule.Single)).UInt16(timeout).Byte((byte)((byte)encoding & 0b111))
            .Byte((byte)name.Length).Bytes(name);
    }

    internal static UserCredentialUserSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        var r = frame.Reader();
        var op = (UserCredentialOperationType)(r.ReadByte() & 0b11);
        var userId = r.ReadUInt16();
        if (op == UserCredentialOperationType.Delete || p.Length < 10) return new UserCredentialUserSet(op, userId);
        var type = (UserCredentialUserType)r.ReadByte();
        var active = (r.ReadByte() & 1) != 0;
        var rule = (UserCredentialRule)r.ReadByte();
        var timeout = r.ReadUInt16();
        var encoding = (UserCredentialNameEncoding)(r.ReadByte() & 0b111);
        var nameLength = r.ReadByte();
        var name = UserCredentialCc.DecodeName(encoding, r.ReadBytes(nameLength));
        return new UserCredentialUserSet(op, userId, type, active, rule, type == UserCredentialUserType.Expiring ? timeout : null, encoding, name);
    }
}

/// <summary>Asks for a user (0: the first one).</summary>
/// <param name="userId">The user.</param>
public sealed class UserCredentialUserGet(ushort userId) : CcGet<UserCredentialUserReport>
{
    /// <summary>The user.</summary>
    public ushort UserId => userId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserGet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialUserReport report) => report.ReportType == UserCredentialUserReportType.ResponseToGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16(userId);

    internal static UserCredentialUserGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadUInt16());
}

/// <summary>A user, or the result of a User Set.</summary>
/// <param name="reportType">Why it was sent.</param>
/// <param name="modifierType">Who last modified the user.</param>
/// <param name="modifierNodeId">Node that last modified the user.</param>
/// <param name="userId">The user.</param>
/// <param name="userType">User type.</param>
/// <param name="active">Whether the user is active.</param>
/// <param name="credentialRule">Credential rule.</param>
/// <param name="expiringTimeoutMinutes">Timeout for expiring users.</param>
/// <param name="nameEncoding">Name encoding.</param>
/// <param name="userName">User name.</param>
/// <param name="nextUserId">Next user (only for <see cref="UserCredentialUserReportType.ResponseToGet"/>).</param>
public sealed class UserCredentialUserReport(UserCredentialUserReportType reportType, UserCredentialModifierType modifierType, ushort modifierNodeId,
    ushort userId, UserCredentialUserType userType, bool active, UserCredentialRule credentialRule, ushort expiringTimeoutMinutes,
    UserCredentialNameEncoding nameEncoding, string userName, ushort? nextUserId = null) : CommandClass
{
    /// <summary>Why it was sent.</summary>
    public UserCredentialUserReportType ReportType => reportType;
    /// <summary>Next user (only in responses to a Get).</summary>
    public ushort? NextUserId => reportType == UserCredentialUserReportType.ResponseToGet ? nextUserId : null;
    /// <summary>Who last modified the user.</summary>
    public UserCredentialModifierType ModifierType => modifierType;
    /// <summary>Node that last modified the user.</summary>
    public ushort ModifierNodeId => modifierNodeId;
    /// <summary>The user.</summary>
    public ushort UserId => userId;
    /// <summary>User type.</summary>
    public UserCredentialUserType UserType => userType;
    /// <summary>Whether the user is active.</summary>
    public bool Active => active;
    /// <summary>Credential rule.</summary>
    public UserCredentialRule CredentialRule => credentialRule;
    /// <summary>Timeout for expiring users.</summary>
    public ushort ExpiringTimeoutMinutes => expiringTimeoutMinutes;
    /// <summary>Name encoding.</summary>
    public UserCredentialNameEncoding NameEncoding => nameEncoding;
    /// <summary>User name.</summary>
    public string UserName => userName;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var name = UserCredentialCc.EncodeName(nameEncoding, userName);
        writer.Byte((byte)reportType).UInt16(NextUserId ?? 0).Byte((byte)modifierType).UInt16(modifierNodeId).UInt16(userId).Byte((byte)userType)
            .Byte(active ? (byte)1 : (byte)0).Byte((byte)credentialRule).UInt16(expiringTimeoutMinutes).Byte((byte)((byte)nameEncoding & 0b111))
            .Byte((byte)name.Length).Bytes(name);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Deletions are reported as null values. Without stored values the credentials of a deleted user are not known; see
    /// <see cref="GetValues(Func{ValueId, object?})"/>.
    /// </remarks>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (userId == 0)
        {
            if (reportType == UserCredentialUserReportType.UserDeleted) yield return new(Value("allUsersChecksum"), null);
            yield break;
        }
        if (IsGone)
        {
            foreach (var id in UserCredentialCc.UserValueIds(userId, EndpointIndex)) yield return new(id, null);
            yield return new(Value("allUsersChecksum"), null);
            yield break;
        }
        if (reportType is not (UserCredentialUserReportType.ResponseToGet or UserCredentialUserReportType.UserAdded
            or UserCredentialUserReportType.UserModified or UserCredentialUserReportType.UserAddRejectedLocationOccupied)) yield break;

        var key = Cch.Key(userId);
        var meta = new ValueMetadata();
        yield return new(Value("userType", key), (int)userType, meta);
        yield return new(Value("userActive", key), active, meta);
        yield return new(Value("credentialRule", key), (int)credentialRule, meta);
        yield return new(Value("expiringTimeoutMinutes", key), (int)expiringTimeoutMinutes, meta);
        yield return new(Value("userName", key), userName, meta);
        yield return new(Value("userModifierType", key), (int)modifierType);
        yield return new(Value("userModifierNodeId", key), (int)modifierNodeId);
    }

    // The user does not exist (any more): deleted, a modify hit an empty location, or a User Get was answered with
    // modifier type "does not exist".
    private bool IsGone => reportType is UserCredentialUserReportType.UserDeleted or UserCredentialUserReportType.UserModifyRejectedLocationEmpty
        || (reportType == UserCredentialUserReportType.ResponseToGet && modifierType == UserCredentialModifierType.DoesNotExist);

    /// <summary>
    /// The values as zwave-js <c>persistValues</c> stores them: a deleted user also loses its credentials, and "all users
    /// deleted" clears every stored user and credential. Cleared values are null.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        var deleteAll = userId == 0 && reportType == UserCredentialUserReportType.UserDeleted;
        if (!deleteAll && (userId == 0 || !IsGone)) return GetValues();

        var ep = EndpointIndex;
        IEnumerable<int> users = deleteAll ? UserCredentialCc.StoredUsers(storedValue, ep) : [userId];
        return Sg1.Clear(
        [
            .. users.SelectMany(u => UserCredentialCc.UserValueIds(u, ep)),
            .. UserCredentialCc.StoredCredentials(storedValue, ep).Where(c => deleteAll || c.Owner == userId)
                .SelectMany(c => UserCredentialCc.CredentialValueIds(c.Type, c.Slot, ep)),
            Value("allUsersChecksum"),
        ], storedValue);
    }

    internal static UserCredentialUserReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 13) throw new PayloadTooShortException(13, p.Length);
        var r = frame.Reader();
        var reportType = (UserCredentialUserReportType)r.ReadByte();
        var next = r.ReadUInt16();
        var modifierType = (UserCredentialModifierType)r.ReadByte();
        var modifierNodeId = r.ReadUInt16();
        var userId = r.ReadUInt16();
        var userType = (UserCredentialUserType)r.ReadByte();
        var active = (r.ReadByte() & 1) != 0;
        var rule = (UserCredentialRule)r.ReadByte();
        var timeout = r.ReadUInt16();
        var encoding = (UserCredentialNameEncoding)(r.ReadByte() & 0b111);
        var nameLength = r.ReadByte();
        var name = UserCredentialCc.DecodeName(encoding, r.ReadBytes(nameLength));
        return new UserCredentialUserReport(reportType, modifierType, modifierNodeId, userId, userType, active, rule, timeout, encoding, name,
            reportType == UserCredentialUserReportType.ResponseToGet ? next : null);
    }
}

// ============================================================
// Credentials
// ============================================================

/// <summary>Adds, modifies or deletes a credential. Answered by a Credential Report.</summary>
/// <param name="userId">The owning user.</param>
/// <param name="credentialType">Credential type.</param>
/// <param name="credentialSlot">Credential slot.</param>
/// <param name="operationType">Add, modify or delete.</param>
/// <param name="credentialData">The credential (required for add/modify; see <see cref="UserCredentialCc.EncodeCredentialData"/>). Secret.</param>
public sealed class UserCredentialCredentialSet(ushort userId, UserCredentialType credentialType, ushort credentialSlot,
    UserCredentialOperationType operationType, byte[]? credentialData = null) : CcGet<UserCredentialCredentialReport>
{
    /// <summary>The owning user.</summary>
    public ushort UserId => userId;
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>Credential slot.</summary>
    public ushort CredentialSlot => credentialSlot;
    /// <summary>Add, modify or delete.</summary>
    public UserCredentialOperationType OperationType => operationType;
    /// <summary>The credential (secret).</summary>
    public byte[]? CredentialData => operationType == UserCredentialOperationType.Delete ? null : credentialData;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialSet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialCredentialReport report)
    {
        if (report.ReportType == UserCredentialCredentialReportType.ResponseToGet) return false;
        if (report.CredentialType != credentialType) return false;
        if (report.ReportType is UserCredentialCredentialReportType.DuplicateCredential or UserCredentialCredentialReportType.DuplicateAdminPINCode)
            return true;
        return report.CredentialSlot == credentialSlot;
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.UInt16(userId).Byte((byte)credentialType).UInt16(credentialSlot).Byte((byte)((byte)operationType & 0b11));
        if (operationType == UserCredentialOperationType.Delete) return;
        var data = CredentialData ?? throw new ArgumentException("Credential data must be set for Add/Modify operations.");
        writer.Byte((byte)data.Length).Bytes(data);
    }

    internal static UserCredentialCredentialSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 6) throw new PayloadTooShortException(6, p.Length);
        var r = frame.Reader();
        var userId = r.ReadUInt16();
        var type = (UserCredentialType)r.ReadByte();
        var slot = r.ReadUInt16();
        var op = (UserCredentialOperationType)(r.ReadByte() & 0b11);
        if (op == UserCredentialOperationType.Delete) return new UserCredentialCredentialSet(userId, type, slot, op);
        byte[] data = [];
        if (r.HasMore)
        {
            var length = r.ReadByte();
            data = r.ReadBytes(length).ToArray();
            UserCredentialCc.Validate(type != UserCredentialType.Password || length % 2 == 0, "Password credentials must have an even length.");
        }
        return new UserCredentialCredentialSet(userId, type, slot, op, data);
    }
}

/// <summary>Asks for a credential (type None / slot 0: the first one of the user).</summary>
/// <param name="userId">The owning user.</param>
/// <param name="credentialType">Credential type.</param>
/// <param name="credentialSlot">Credential slot.</param>
public sealed class UserCredentialCredentialGet(ushort userId, UserCredentialType credentialType, ushort credentialSlot) : CcGet<UserCredentialCredentialReport>
{
    /// <summary>The owning user.</summary>
    public ushort UserId => userId;
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>Credential slot.</summary>
    public ushort CredentialSlot => credentialSlot;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialGet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialCredentialReport report) => report.ReportType == UserCredentialCredentialReportType.ResponseToGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt16(userId).Byte((byte)credentialType).UInt16(credentialSlot);

    internal static UserCredentialCredentialGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialCredentialGet(r.ReadUInt16(), (UserCredentialType)r.ReadByte(), r.ReadUInt16());
    }
}

/// <summary>A credential, or the result of a Credential Set.</summary>
/// <param name="reportType">Why it was sent.</param>
/// <param name="userId">The owning user.</param>
/// <param name="credentialType">Credential type.</param>
/// <param name="credentialSlot">Credential slot.</param>
/// <param name="credentialReadBack">Whether the credential data is included.</param>
/// <param name="credentialData">The credential when read back (secret).</param>
/// <param name="modifierType">Who last modified the credential.</param>
/// <param name="modifierNodeId">Node that last modified the credential.</param>
/// <param name="nextCredentialType">Next credential type (only for <see cref="UserCredentialCredentialReportType.ResponseToGet"/>).</param>
/// <param name="nextCredentialSlot">Next credential slot (only for <see cref="UserCredentialCredentialReportType.ResponseToGet"/>).</param>
public sealed class UserCredentialCredentialReport(UserCredentialCredentialReportType reportType, ushort userId, UserCredentialType credentialType,
    ushort credentialSlot, bool credentialReadBack, byte[]? credentialData, UserCredentialModifierType modifierType, ushort modifierNodeId,
    UserCredentialType? nextCredentialType = null, ushort? nextCredentialSlot = null) : CommandClass
{
    private readonly bool _isResponseToGet = reportType == UserCredentialCredentialReportType.ResponseToGet;

    /// <summary>Why it was sent.</summary>
    public UserCredentialCredentialReportType ReportType => reportType;
    /// <summary>The owning user.</summary>
    public ushort UserId => userId;
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>Credential slot.</summary>
    public ushort CredentialSlot => credentialSlot;
    /// <summary>Whether the credential data is included.</summary>
    public bool CredentialReadBack => credentialReadBack;
    /// <summary>The credential when read back (secret).</summary>
    public byte[]? CredentialData => credentialReadBack ? credentialData : null;
    /// <summary>Who last modified the credential.</summary>
    public UserCredentialModifierType ModifierType => modifierType;
    /// <summary>Node that last modified the credential.</summary>
    public ushort ModifierNodeId => modifierNodeId;
    /// <summary>Next credential type (only in responses to a Get).</summary>
    public UserCredentialType? NextCredentialType => _isResponseToGet ? nextCredentialType : null;
    /// <summary>Next credential slot (only in responses to a Get).</summary>
    public ushort? NextCredentialSlot => _isResponseToGet ? nextCredentialSlot : null;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var data = CredentialData ?? [];
        writer.Byte((byte)reportType).UInt16(userId).Byte((byte)credentialType).UInt16(credentialSlot).Byte(credentialReadBack ? (byte)0x80 : (byte)0)
            .Byte((byte)data.Length).Bytes(data).Byte((byte)modifierType).UInt16(modifierNodeId)
            .Byte((byte)(NextCredentialType ?? UserCredentialType.None)).UInt16(NextCredentialSlot ?? 0);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Deletions are reported as null values. Without stored values the credentials of a wildcard delete (type None or
    /// slot 0) are not known; see <see cref="GetValues(Func{ValueId, object?})"/>.
    /// </remarks>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (reportType is UserCredentialCredentialReportType.CredentialDeleted or UserCredentialCredentialReportType.CredentialModifyRejectedLocationEmpty)
        {
            if (credentialType != UserCredentialType.None && credentialSlot != 0)
                foreach (var id in UserCredentialCc.CredentialValueIds(credentialType, credentialSlot, EndpointIndex)) yield return new(id, null);
            yield break;
        }
        if (credentialType == UserCredentialType.None || credentialSlot == 0) yield break;
        if (IsEmptySlot)
        {
            // With a user ID the report only says that this user has no credential there; another one may.
            if (userId == 0)
                foreach (var id in UserCredentialCc.CredentialValueIds(credentialType, credentialSlot, EndpointIndex)) yield return new(id, null);
            yield break;
        }
        var rejectionWithReadBack = reportType == UserCredentialCredentialReportType.CredentialAddRejectedLocationOccupied && credentialReadBack;
        if (reportType is not (UserCredentialCredentialReportType.ResponseToGet or UserCredentialCredentialReportType.CredentialAdded
            or UserCredentialCredentialReportType.CredentialModified) && !rejectionWithReadBack) yield break;

        var ep = EndpointIndex;
        if (CredentialData is { } data)
            yield return new(UserCredentialCc.Credential(credentialType, credentialSlot, ep), UserCredentialCc.NormalizeCredentialData(credentialType, data), new ValueMetadata());
        yield return new(UserCredentialCc.CredentialOwner(credentialType, credentialSlot, ep), (int)userId);
        yield return new(UserCredentialCc.CredentialModifierType(credentialType, credentialSlot, ep), (int)modifierType);
        yield return new(UserCredentialCc.CredentialModifierNodeId(credentialType, credentialSlot, ep), (int)modifierNodeId);
    }

    // A Credential Get for an empty slot is answered with modifier type "does not exist".
    private bool IsEmptySlot => _isResponseToGet && modifierType == UserCredentialModifierType.DoesNotExist;

    /// <summary>
    /// The values as zwave-js <c>persistValues</c> stores them: a wildcard delete clears every matching stored credential,
    /// and an empty slot clears a credential stored for the same user. Cleared values are null.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        var ep = EndpointIndex;
        var single = credentialType != UserCredentialType.None && credentialSlot != 0;
        if (reportType is UserCredentialCredentialReportType.CredentialDeleted or UserCredentialCredentialReportType.CredentialModifyRejectedLocationEmpty)
        {
            return Sg1.Clear(single
                ? UserCredentialCc.CredentialValueIds(credentialType, credentialSlot, ep)
                : [.. UserCredentialCc.StoredCredentials(storedValue, ep)
                    .Where(c => (userId == 0 || c.Owner == userId) && (credentialType == UserCredentialType.None || c.Type == credentialType))
                    .SelectMany(c => UserCredentialCc.CredentialValueIds(c.Type, c.Slot, ep))], storedValue);
        }
        if (!single || !IsEmptySlot) return GetValues();
        var owner = UserCredentialCc.AsInt(storedValue(UserCredentialCc.CredentialOwner(credentialType, credentialSlot, ep)));
        return userId == 0 || owner == userId
            ? Sg1.Clear(UserCredentialCc.CredentialValueIds(credentialType, credentialSlot, ep), storedValue)
            : [];
    }

    internal static UserCredentialCredentialReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 8) throw new PayloadTooShortException(8, p.Length);
        var reportType = (UserCredentialCredentialReportType)p[0];
        var userId = (ushort)((p[1] << 8) | p[2]);
        var type = (UserCredentialType)p[3];
        var slot = (ushort)((p[4] << 8) | p[5]);
        var readBack = (p[6] & 0x80) != 0;
        int length = p[7];
        if (p.Length < 8 + length + 6) throw new PayloadTooShortException(8 + length + 6, p.Length);
        if (type == UserCredentialType.Password && length % 2 != 0 && readBack)
            throw new ArgumentException("Password credentials must have an even length.");
        var offset = 8 + length;
        var modifierType = (UserCredentialModifierType)p[offset];
        var modifierNodeId = (ushort)((p[offset + 1] << 8) | p[offset + 2]);
        var data = readBack ? p.Slice(8, length).ToArray() : null;
        if (reportType == UserCredentialCredentialReportType.ResponseToGet)
            return new UserCredentialCredentialReport(reportType, userId, type, slot, readBack, data, modifierType, modifierNodeId,
                (UserCredentialType)p[offset + 3], (ushort)((p[offset + 4] << 8) | p[offset + 5]));
        return new UserCredentialCredentialReport(reportType, userId, type, slot, readBack, data, modifierType, modifierNodeId);
    }
}

/// <summary>Starts learning a credential at the device (sent with supervision).</summary>
/// <param name="userId">The owning user.</param>
/// <param name="credentialType">Credential type.</param>
/// <param name="credentialSlot">Credential slot.</param>
/// <param name="operationType">Add or modify.</param>
/// <param name="learnTimeout">Timeout in seconds.</param>
public sealed class UserCredentialCredentialLearnStart(ushort userId, UserCredentialType credentialType, ushort credentialSlot,
    UserCredentialOperationType operationType, byte learnTimeout) : CommandClass
{
    /// <summary>The owning user.</summary>
    public ushort UserId => userId;
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>Credential slot.</summary>
    public ushort CredentialSlot => credentialSlot;
    /// <summary>Add or modify.</summary>
    public UserCredentialOperationType OperationType => operationType;
    /// <summary>Timeout in seconds.</summary>
    public byte LearnTimeout => learnTimeout;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialLearnStart;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt16(userId).Byte((byte)credentialType).UInt16(credentialSlot).Byte((byte)((byte)operationType & 0b11)).Byte(learnTimeout);

    internal static UserCredentialCredentialLearnStart Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialCredentialLearnStart(r.ReadUInt16(), (UserCredentialType)r.ReadByte(), r.ReadUInt16(),
            (UserCredentialOperationType)(r.ReadByte() & 0b11), r.ReadByte());
    }
}

/// <summary>Cancels credential learning (sent with supervision).</summary>
public sealed class UserCredentialCredentialLearnCancel : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialLearnCancel;
}

/// <summary>Progress of credential learning.</summary>
/// <param name="learnStatus">Status.</param>
/// <param name="userId">The owning user.</param>
/// <param name="credentialType">Credential type.</param>
/// <param name="credentialSlot">Credential slot.</param>
/// <param name="stepsRemaining">Steps left.</param>
public sealed class UserCredentialCredentialLearnReport(UserCredentialLearnStatus learnStatus, ushort userId, UserCredentialType credentialType,
    ushort credentialSlot, byte stepsRemaining) : CommandClass
{
    /// <summary>Status.</summary>
    public UserCredentialLearnStatus LearnStatus => learnStatus;
    /// <summary>The owning user.</summary>
    public ushort UserId => userId;
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>Credential slot.</summary>
    public ushort CredentialSlot => credentialSlot;
    /// <summary>Steps left.</summary>
    public byte StepsRemaining => stepsRemaining;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialLearnReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)learnStatus).UInt16(userId).Byte((byte)credentialType).UInt16(credentialSlot).Byte(stepsRemaining);

    internal static UserCredentialCredentialLearnReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialCredentialLearnReport((UserCredentialLearnStatus)r.ReadByte(), r.ReadUInt16(), (UserCredentialType)r.ReadByte(),
            r.ReadUInt16(), r.ReadByte());
    }
}

/// <summary>Moves a credential to another user. Answered by an association report.</summary>
/// <param name="credentialType">Credential type.</param>
/// <param name="credentialSlot">Credential slot.</param>
/// <param name="destinationUserId">The new owner.</param>
public sealed class UserCredentialAssociationSet(UserCredentialType credentialType, ushort credentialSlot, ushort destinationUserId)
    : CcGet<UserCredentialAssociationReport>
{
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>Credential slot.</summary>
    public ushort CredentialSlot => credentialSlot;
    /// <summary>The new owner.</summary>
    public ushort DestinationUserId => destinationUserId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserCredentialAssociationSet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialAssociationReport report) =>
        report.CredentialType == credentialType && report.CredentialSlot == credentialSlot;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)credentialType).UInt16(credentialSlot).UInt16(destinationUserId);

    internal static UserCredentialAssociationSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialAssociationSet((UserCredentialType)r.ReadByte(), r.ReadUInt16(), r.ReadUInt16());
    }
}

/// <summary>The result of moving a credential to another user.</summary>
/// <param name="credentialType">Credential type.</param>
/// <param name="credentialSlot">Credential slot.</param>
/// <param name="destinationUserId">The new owner.</param>
/// <param name="status">0 on success.</param>
public sealed class UserCredentialAssociationReport(UserCredentialType credentialType, ushort credentialSlot, ushort destinationUserId, byte status)
    : CommandClass
{
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>Credential slot.</summary>
    public ushort CredentialSlot => credentialSlot;
    /// <summary>The new owner.</summary>
    public ushort DestinationUserId => destinationUserId;
    /// <summary>0 on success.</summary>
    public byte Status => status;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserCredentialAssociationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)credentialType).UInt16(credentialSlot).UInt16(destinationUserId).Byte(status);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (status != 0 || credentialType == UserCredentialType.None || credentialSlot == 0) return [];
        return [new(UserCredentialCc.CredentialOwner(credentialType, credentialSlot, EndpointIndex), (int)destinationUserId)];
    }

    internal static UserCredentialAssociationReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialAssociationReport((UserCredentialType)r.ReadByte(), r.ReadUInt16(), r.ReadUInt16(), r.ReadByte());
    }
}

// ============================================================
// Checksums
// ============================================================

/// <summary>Asks for the checksum over all users.</summary>
public sealed class UserCredentialAllUsersChecksumGet : CcGet<UserCredentialAllUsersChecksumReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.AllUsersChecksumGet;
}

/// <summary>The checksum over all users.</summary>
/// <param name="checksum">The checksum.</param>
public sealed class UserCredentialAllUsersChecksumReport(ushort checksum) : CommandClass
{
    /// <summary>The checksum.</summary>
    public ushort Checksum => checksum;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.AllUsersChecksumReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16(checksum);

    internal static UserCredentialAllUsersChecksumReport Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadUInt16());
}

/// <summary>Asks for the checksum of one user.</summary>
/// <param name="userId">The user.</param>
public sealed class UserCredentialUserChecksumGet(ushort userId) : CcGet<UserCredentialUserChecksumReport>
{
    /// <summary>The user.</summary>
    public ushort UserId => userId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserChecksumGet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialUserChecksumReport report) => report.UserId == userId;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16(userId);

    internal static UserCredentialUserChecksumGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadUInt16());
}

/// <summary>The checksum of one user.</summary>
/// <param name="userId">The user.</param>
/// <param name="checksum">The checksum.</param>
public sealed class UserCredentialUserChecksumReport(ushort userId, ushort checksum) : CommandClass
{
    /// <summary>The user.</summary>
    public ushort UserId => userId;
    /// <summary>The checksum.</summary>
    public ushort Checksum => checksum;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.UserChecksumReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16(userId).UInt16(checksum);

    internal static UserCredentialUserChecksumReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialUserChecksumReport(r.ReadUInt16(), r.ReadUInt16());
    }
}

/// <summary>Asks for the checksum of all credentials of one type.</summary>
/// <param name="credentialType">Credential type.</param>
public sealed class UserCredentialCredentialChecksumGet(UserCredentialType credentialType) : CcGet<UserCredentialCredentialChecksumReport>
{
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialChecksumGet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialCredentialChecksumReport report) => report.CredentialType == credentialType;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)credentialType);

    internal static UserCredentialCredentialChecksumGet Parse(CcFrame frame, CcContext context) => new((UserCredentialType)frame.Reader().ReadByte());
}

/// <summary>The checksum of all credentials of one type.</summary>
/// <param name="credentialType">Credential type.</param>
/// <param name="checksum">The checksum.</param>
public sealed class UserCredentialCredentialChecksumReport(UserCredentialType credentialType, ushort checksum) : CommandClass
{
    /// <summary>Credential type.</summary>
    public UserCredentialType CredentialType => credentialType;
    /// <summary>The checksum.</summary>
    public ushort Checksum => checksum;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.CredentialChecksumReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)credentialType).UInt16(checksum);

    internal static UserCredentialCredentialChecksumReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialCredentialChecksumReport((UserCredentialType)r.ReadByte(), r.ReadUInt16());
    }
}

// ============================================================
// Admin PIN code
// ============================================================

/// <summary>Sets the admin PIN code (empty: deactivate; at most 15 characters). Sent with supervision.</summary>
/// <param name="pinCode">The PIN code (secret).</param>
public sealed class UserCredentialAdminPinCodeSet(string pinCode) : CommandClass
{
    /// <summary>The PIN code (secret).</summary>
    public string PinCode => pinCode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.AdminPinCodeSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var code = Encoding.ASCII.GetBytes(pinCode.Length > 15 ? pinCode[..15] : pinCode);
        writer.Byte((byte)(code.Length & 0b1111)).Bytes(code);
    }

    internal static UserCredentialAdminPinCodeSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var length = r.ReadByte() & 0b1111;
        return new UserCredentialAdminPinCodeSet(Encoding.ASCII.GetString(r.ReadBytes(length)));
    }
}

/// <summary>Asks for the admin PIN code.</summary>
public sealed class UserCredentialAdminPinCodeGet : CcGet<UserCredentialAdminPinCodeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.AdminPinCodeGet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialAdminPinCodeReport report) =>
        report.OperationResult == UserCredentialAdminCodeOperationResult.ResponseToGet;
}

/// <summary>The admin PIN code, or the result of setting it.</summary>
/// <param name="operationResult">Result.</param>
/// <param name="pinCode">The PIN code (secret).</param>
public sealed class UserCredentialAdminPinCodeReport(UserCredentialAdminCodeOperationResult operationResult, string pinCode) : CommandClass
{
    /// <summary>Result.</summary>
    public UserCredentialAdminCodeOperationResult OperationResult => operationResult;
    /// <summary>The PIN code (secret).</summary>
    public string PinCode => pinCode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.AdminPinCodeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var code = Encoding.ASCII.GetBytes(pinCode);
        writer.Byte((byte)((((byte)operationResult & 0b1111) << 4) | (code.Length & 0b1111))).Bytes(code);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() =>
        operationResult is UserCredentialAdminCodeOperationResult.Modified or UserCredentialAdminCodeOperationResult.ResponseToGet
            ? [new(Value("adminPinCode"), pinCode)]
            : [];

    internal static UserCredentialAdminPinCodeReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var b = r.ReadByte();
        return new UserCredentialAdminPinCodeReport((UserCredentialAdminCodeOperationResult)((b >> 4) & 0b1111),
            Encoding.ASCII.GetString(r.ReadBytes(b & 0b1111)));
    }
}

// ============================================================
// Key locker (version 2)
// ============================================================

/// <summary>Adds, modifies or deletes a key locker entry (version 2, sent with supervision).</summary>
/// <param name="entryType">Entry type.</param>
/// <param name="entrySlot">Entry slot.</param>
/// <param name="operationType">Add, modify or delete.</param>
/// <param name="entryData">The entry data (required for add/modify). Secret.</param>
public sealed class UserCredentialKeyLockerEntrySet(UserCredentialKeyLockerEntryType entryType, ushort entrySlot,
    UserCredentialOperationType operationType, byte[]? entryData = null) : CommandClass
{
    /// <summary>Entry type.</summary>
    public UserCredentialKeyLockerEntryType EntryType => entryType;
    /// <summary>Entry slot.</summary>
    public ushort EntrySlot => entrySlot;
    /// <summary>Add, modify or delete.</summary>
    public UserCredentialOperationType OperationType => operationType;
    /// <summary>The entry data (secret).</summary>
    public byte[]? EntryData => operationType == UserCredentialOperationType.Delete ? null : entryData;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.KeyLockerEntrySet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)entryType).UInt16(entrySlot).Byte((byte)((byte)operationType & 0b11));
        if (operationType == UserCredentialOperationType.Delete) return;
        var data = EntryData ?? throw new ArgumentException("Entry data must be set for Add/Modify operations.");
        writer.UInt16((ushort)data.Length).Bytes(data);
    }

    internal static UserCredentialKeyLockerEntrySet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = (UserCredentialKeyLockerEntryType)r.ReadByte();
        var slot = r.ReadUInt16();
        var op = (UserCredentialOperationType)(r.ReadByte() & 0b11);
        if (op == UserCredentialOperationType.Delete) return new UserCredentialKeyLockerEntrySet(type, slot, op);
        byte[] data = [];
        if (r.Remaining >= 2) data = r.ReadBytes(r.ReadUInt16()).ToArray();
        return new UserCredentialKeyLockerEntrySet(type, slot, op, data);
    }
}

/// <summary>Asks whether a key locker entry is occupied (version 2).</summary>
/// <param name="entryType">Entry type.</param>
/// <param name="entrySlot">Entry slot.</param>
public sealed class UserCredentialKeyLockerEntryGet(UserCredentialKeyLockerEntryType entryType, ushort entrySlot) : CcGet<UserCredentialKeyLockerEntryReport>
{
    /// <summary>Entry type.</summary>
    public UserCredentialKeyLockerEntryType EntryType => entryType;
    /// <summary>Entry slot.</summary>
    public ushort EntrySlot => entrySlot;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.KeyLockerEntryGet;

    /// <inheritdoc/>
    protected override bool Matches(UserCredentialKeyLockerEntryReport report) => report.EntryType == entryType && report.EntrySlot == entrySlot;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)entryType).UInt16(entrySlot);

    internal static UserCredentialKeyLockerEntryGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialKeyLockerEntryGet((UserCredentialKeyLockerEntryType)r.ReadByte(), r.ReadUInt16());
    }
}

/// <summary>Whether a key locker entry is occupied (version 2).</summary>
/// <param name="occupied">Whether the entry is occupied.</param>
/// <param name="entryType">Entry type.</param>
/// <param name="entrySlot">Entry slot.</param>
public sealed class UserCredentialKeyLockerEntryReport(bool occupied, UserCredentialKeyLockerEntryType entryType, ushort entrySlot) : CommandClass
{
    private byte _effectiveVersion = 2;

    /// <summary>Whether the entry is occupied.</summary>
    public bool Occupied => occupied;
    /// <summary>Entry type.</summary>
    public UserCredentialKeyLockerEntryType EntryType => entryType;
    /// <summary>Entry slot.</summary>
    public ushort EntrySlot => entrySlot;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCredential;

    /// <inheritdoc/>
    public override byte Command => UserCredentialCc.KeyLockerEntryReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(occupied ? (byte)1 : (byte)0).Byte((byte)entryType).UInt16(entrySlot);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() =>
        _effectiveVersion < 2 ? [] : [new(UserCredentialCc.KeyLockerEntry(entryType, entrySlot, EndpointIndex), occupied)];

    internal static UserCredentialKeyLockerEntryReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCredentialKeyLockerEntryReport((r.ReadByte() & 1) != 0, (UserCredentialKeyLockerEntryType)r.ReadByte(), r.ReadUInt16())
        {
            _effectiveVersion = UserCredentialCc.EffectiveVersion(frame, context),
        };
    }
}
