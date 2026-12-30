using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/UserCodeCC.ts (implemented version 2).

/// <summary>Status of a user ID.</summary>
public enum UserIdStatus : byte
{
    /// <summary>Available (no code set).</summary>
    Available = 0x00,
    /// <summary>Enabled (grants access).</summary>
    Enabled = 0x01,
    /// <summary>Disabled.</summary>
    Disabled = 0x02,
    /// <summary>Messaging (version 2).</summary>
    Messaging = 0x03,
    /// <summary>Passage mode (version 2).</summary>
    PassageMode = 0x04,
    /// <summary>The user ID is not supported.</summary>
    StatusNotAvailable = 0xFE,
}

/// <summary>Keypad modes (version 2).</summary>
public enum KeypadMode : byte
{
    /// <summary>Normal.</summary>
    Normal = 0x00,
    /// <summary>Vacation.</summary>
    Vacation = 0x01,
    /// <summary>Privacy.</summary>
    Privacy = 0x02,
    /// <summary>Locked out.</summary>
    LockedOut = 0x03,
}

/// <summary>One user code: ID, status and code.</summary>
/// <remarks>The code is a secret: <see cref="ToString"/> masks it.</remarks>
/// <param name="userId">The user ID (0 in a set: all users).</param>
/// <param name="userIdStatus">The status.</param>
/// <param name="userCode">The code: a <see cref="string"/> or the raw bytes (<c>byte[]</c>); null when the slot is cleared.</param>
public sealed class UserCodeEntry(int userId, UserIdStatus userIdStatus, object? userCode = null)
{
    /// <summary>The user ID.</summary>
    public int UserId => userId;

    /// <summary>The status.</summary>
    public UserIdStatus UserIdStatus => userIdStatus;

    /// <summary>The code: a <see cref="string"/> or <c>byte[]</c>; null when cleared.</summary>
    public object? UserCode => userCode;

    /// <inheritdoc/>
    public override string ToString() => $"#{userId}: {UserCodes.ToLogString(userCode)} (status: {userIdStatus})";
}

/// <summary>User code helpers: decoding, encoding and log-safe formatting.</summary>
public static class UserCodes
{
    /// <summary>Whether text is printable ASCII (0x20–0x7E) only (zwave-js <c>isPrintableASCII</c>).</summary>
    public static bool IsPrintableAscii(string text)
    {
        foreach (var c in text)
            if (c is < ' ' or > '~') return false;
        return true;
    }

    /// <summary>Decodes code bytes as UTF-8 text when that is printable ASCII, else returns the bytes.</summary>
    public static object Decode(ReadOnlySpan<byte> bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        return IsPrintableAscii(text) ? text : bytes.ToArray();
    }

    /// <summary>The bytes of a code (string as ASCII, or <c>byte[]</c>); empty for null.</summary>
    public static byte[] ToBytes(object? code) => code switch
    {
        null => [],
        string s => Encoding.ASCII.GetBytes(s),
        byte[] b => b,
        ReadOnlyMemory<byte> m => m.ToArray(),
        IEnumerable<byte> e => [.. e],
        _ => throw new ArgumentException($"A user code must be a string or bytes, got {code.GetType().Name}."),
    };

    /// <summary>The length of a code in characters or bytes.</summary>
    public static int Length(object? code) => code switch
    {
        null => 0,
        string s => s.Length,
        _ => ToBytes(code).Length,
    };

    /// <summary>A code in a form that is safe for logs: one <c>*</c> per character, or "(empty)".</summary>
    public static string ToLogString(object? code)
    {
        var length = Length(code);
        return length == 0 ? "(empty)" : new string('*', length);
    }

    /// <summary>Node.js "ascii" decoding: every byte with its top bit cleared.</summary>
    internal static string Ascii(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++) chars[i] = (char)(bytes[i] & 0x7F);
        return new string(chars);
    }

    /// <summary>Whether a code has 4–10 characters, all of them in <paramref name="supportedChars"/> (zwave-js <c>validateCode</c>).</summary>
    public static bool Validate(string code, string supportedChars) =>
        code.Length is >= 4 and <= 10 && code.All(supportedChars.Contains);
}

/// <summary>User Code CC (0x63): user codes, keypad mode and admin code of locks and keypads.</summary>
public static class UserCodeCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Users Number Get.</summary>
    public const byte UsersNumberGet = 0x04;
    /// <summary>Users Number Report.</summary>
    public const byte UsersNumberReport = 0x05;
    /// <summary>Capabilities Get (version 2).</summary>
    public const byte CapabilitiesGet = 0x06;
    /// <summary>Capabilities Report (version 2).</summary>
    public const byte CapabilitiesReport = 0x07;
    /// <summary>Keypad Mode Set (version 2).</summary>
    public const byte KeypadModeSet = 0x08;
    /// <summary>Keypad Mode Get (version 2).</summary>
    public const byte KeypadModeGet = 0x09;
    /// <summary>Keypad Mode Report (version 2).</summary>
    public const byte KeypadModeReport = 0x0A;
    /// <summary>Extended User Code Set (version 2).</summary>
    public const byte ExtendedUserCodeSet = 0x0B;
    /// <summary>Extended User Code Get (version 2).</summary>
    public const byte ExtendedUserCodeGet = 0x0C;
    /// <summary>Extended User Code Report (version 2).</summary>
    public const byte ExtendedUserCodeReport = 0x0D;
    /// <summary>Admin Code Set (version 2).</summary>
    public const byte AdminCodeSet = 0x0E;
    /// <summary>Admin Code Get (version 2).</summary>
    public const byte AdminCodeGet = 0x0F;
    /// <summary>Admin Code Report (version 2).</summary>
    public const byte AdminCodeReport = 0x10;
    /// <summary>User Code Checksum Get (version 2).</summary>
    public const byte UserCodeChecksumGet = 0x11;
    /// <summary>User Code Checksum Report (version 2).</summary>
    public const byte UserCodeChecksumReport = 0x12;

    /// <summary>
    /// Whether the interview queries every user code (zwave-js interview option <c>queryAllUserCodes</c>). When false,
    /// the codes are not read during the interview (see <see cref="ClearUserCodesOnFirstInterview"/>).
    /// </summary>
    public static bool QueryAllUserCodes { get; set; }

    /// <summary>
    /// Whether the first interview of a node deletes every user code on the device, as zwave-js does when
    /// <see cref="QueryAllUserCodes"/> is off. <b>Off by default</b>: the first interview is also what runs when a
    /// network is taken over from another controller, and deleting would wipe the codes of its locks and keypads.
    /// </summary>
    public static bool ClearUserCodesOnFirstInterview { get; set; }

    /// <summary>A value ID of this CC.</summary>
    public static ValueId Value(string property, byte endpoint = 0, string? propertyKey = null) => new(CommandClasses.UserCode, endpoint, property, propertyKey);

    /// <summary>"supportedUsers" (internal).</summary>
    public static ValueId SupportedUsers(byte endpoint = 0) => Value("supportedUsers", endpoint);
    /// <summary>"supportsAdminCode" (internal).</summary>
    public static ValueId SupportsAdminCode(byte endpoint = 0) => Value("supportsAdminCode", endpoint);
    /// <summary>"supportsAdminCodeDeactivation" (internal).</summary>
    public static ValueId SupportsAdminCodeDeactivation(byte endpoint = 0) => Value("supportsAdminCodeDeactivation", endpoint);
    /// <summary>"supportsUserCodeChecksum" (internal).</summary>
    public static ValueId SupportsUserCodeChecksum(byte endpoint = 0) => Value("supportsUserCodeChecksum", endpoint);
    /// <summary>"supportsMultipleUserCodeReport" (internal).</summary>
    public static ValueId SupportsMultipleUserCodeReport(byte endpoint = 0) => Value("supportsMultipleUserCodeReport", endpoint);
    /// <summary>"supportsMultipleUserCodeSet" (internal).</summary>
    public static ValueId SupportsMultipleUserCodeSet(byte endpoint = 0) => Value("supportsMultipleUserCodeSet", endpoint);
    /// <summary>"supportedUserIDStatuses" (internal, int[] of <see cref="UserIdStatus"/>).</summary>
    public static ValueId SupportedUserIdStatuses(byte endpoint = 0) => Value("supportedUserIDStatuses", endpoint);
    /// <summary>"supportedKeypadModes" (internal, int[] of <see cref="KeypadMode"/>).</summary>
    public static ValueId SupportedKeypadModes(byte endpoint = 0) => Value("supportedKeypadModes", endpoint);
    /// <summary>"supportedASCIIChars" (internal).</summary>
    public static ValueId SupportedAsciiChars(byte endpoint = 0) => Value("supportedASCIIChars", endpoint);
    /// <summary>"userCodeChecksum" (internal).</summary>
    public static ValueId UserCodeChecksum(byte endpoint = 0) => Value("userCodeChecksum", endpoint);
    /// <summary>"keypadMode".</summary>
    public static ValueId KeypadModeValue(byte endpoint = 0) => Value("keypadMode", endpoint);
    /// <summary>"adminCode" (secret).</summary>
    public static ValueId AdminCode(byte endpoint = 0) => Value("adminCode", endpoint);
    /// <summary>"userIdStatus" of a user.</summary>
    public static ValueId UserIdStatusValue(int userId, byte endpoint = 0) => Value("userIdStatus", endpoint, Cch.Key(userId));
    /// <summary>"userCode" of a user (secret).</summary>
    public static ValueId UserCode(int userId, byte endpoint = 0) => Value("userCode", endpoint, Cch.Key(userId));

    /// <summary>Metadata of "keypadMode" (states of the given modes, or none).</summary>
    public static ValueMetadata KeypadModeMetadata(IEnumerable<KeypadMode>? supported = null) =>
        ValueMetadata.ReadOnlyNumber("Keypad Mode") with { States = supported?.Distinct().ToDictionary(m => (long)m, m => Name(m)) };

    /// <summary>Metadata of "adminCode".</summary>
    public static ValueMetadata AdminCodeMetadata { get; } = new() { Kind = ValueKind.String, Writeable = true, Label = "Admin Code", MinLength = 4, MaxLength = 10 };

    /// <summary>The user ID statuses assumed when the node did not report them.</summary>
    public static IReadOnlyList<UserIdStatus> DefaultUserIdStatuses(byte version) => version <= 1
        ? [UserIdStatus.Available, UserIdStatus.Enabled, UserIdStatus.Disabled]
        : [UserIdStatus.Available, UserIdStatus.Enabled, UserIdStatus.Disabled, UserIdStatus.Messaging, UserIdStatus.PassageMode];

    /// <summary>Metadata of "userIdStatus" of a user.</summary>
    public static ValueMetadata UserIdStatusMetadata(int userId, IEnumerable<UserIdStatus> supported) =>
        ValueMetadata.Number($"User ID status ({userId})") with { States = supported.Distinct().ToDictionary(s => (long)s, s => Name(s)) };

    /// <summary>Metadata of "userCode" of a user (string or buffer, depending on the code).</summary>
    public static ValueMetadata UserCodeMetadata(int userId, object? userCode = null) =>
        new() { Kind = userCode is string or null ? ValueKind.String : ValueKind.Buffer, Writeable = true, Label = $"User Code ({userId})", MinLength = 4, MaxLength = 10 };

    private static string Name<T>(T value) where T : struct, Enum => Enum.IsDefined(value) ? value.ToString() : $"unknown ({Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)})";

    /// <summary>
    /// Builds the command for setting a value, with the zwave-js SET_VALUE rules that need stored values: a status
    /// change resends the stored code, a code change keeps the stored status (Enabled when available or unknown), and on
    /// version 2 codes are checked against the stored capabilities.
    /// </summary>
    /// <param name="id">The value.</param>
    /// <param name="value">The new value.</param>
    /// <param name="getStoredValue">Reads a stored value of the node.</param>
    /// <param name="version">The supported User Code version of the endpoint.</param>
    /// <returns>The command, or null when the property is not writeable.</returns>
    public static CommandClass? CreateSetValueCommand(ValueId id, object? value, Func<ValueId, object?> getStoredValue, byte version)
    {
        var ep = id.Endpoint;
        switch (id.Property)
        {
            case "keypadMode":
            {
                var mode = Sg1.ToEnum<KeypadMode>(value, "keypad mode");
                if (Sg1.Enums<KeypadMode>(getStoredValue(SupportedKeypadModes(ep))) is { } modes && !modes.Contains(mode))
                    throw new ArgumentException($"The keypad mode {Name(mode)} is not supported by the node!");
                return new UserCodeKeypadModeSet(mode);
            }
            case "adminCode" or "masterCode":
            {
                if (value is not string code) throw new ArgumentException($"Expected a string, got {value?.GetType().Name ?? "null"}.");
                if (getStoredValue(SupportedAsciiChars(ep)) is string chars)
                {
                    if (code.Length == 0)
                    {
                        if (getStoredValue(SupportsAdminCodeDeactivation(ep)) is not true)
                            throw new ArgumentException("The node does not support deactivating the admin code!");
                    }
                    else if (!UserCodes.Validate(code, chars))
                    {
                        throw new ArgumentException($"The admin code must consist of 4 to 10 of the following characters: {chars}");
                    }
                }
                return new UserCodeAdminCodeSet(code);
            }
            case "userIdStatus":
            {
                var userId = id.KeyAsInt() ?? throw new ArgumentException("User Code userIdStatus needs a user ID as property key.");
                var status = Sg1.ToEnum<UserIdStatus>(value, "user ID status");
                if (status == UserIdStatus.StatusNotAvailable) throw new ArgumentException("The status \"not available\" cannot be set.");
                if (status == UserIdStatus.Available) return SetCode(userId, status, null, getStoredValue, version, ep);
                var code = getStoredValue(UserCode(userId, ep))
                    ?? throw new ArgumentException($"The code of user {userId} is not known; set the userCode value instead.");
                return SetCode(userId, status, code, getStoredValue, version, ep);
            }
            case "userCode":
            {
                var userId = id.KeyAsInt() ?? throw new ArgumentException("User Code userCode needs a user ID as property key.");
                if (value is not (string or byte[])) throw new ArgumentException($"Expected a string or bytes, got {value?.GetType().Name ?? "null"}.");
                var stored = getStoredValue(UserIdStatusValue(userId, ep));
                var status = stored is null ? UserIdStatus.Available : (UserIdStatus)Cch.ToInt(stored);
                if (status == UserIdStatus.Available) status = UserIdStatus.Enabled;
                return SetCode(userId, status, value, getStoredValue, version, ep);
            }
            default:
                return null;
        }
    }

    // zwave-js UserCodeCCAPI.set / clear / setMany for a single code.
    internal static CommandClass SetCode(int userId, UserIdStatus status, object? code, Func<ValueId, object?> getStoredValue, byte version, byte ep)
    {
        var numUsers = getStoredValue(SupportedUsers(ep)) is { } n ? Cch.ToInt(n) : (int?)null;
        if (version < 2 && userId <= 255)
        {
            if (numUsers is { } max && userId > max)
                throw new ArgumentException($"The user ID must be between 0 and the number of supported users {max}.");
            return new UserCodeSet(userId, status, code);
        }

        if (numUsers is { } m && (userId < 0 || userId > m))
            throw new ArgumentException($"All User IDs must be between 0 and the number of supported users {m}.");
        if (userId < 0) throw new ArgumentException("All User IDs must be greater than 0.");
        if (userId == 0 && status != UserIdStatus.Available) throw new ArgumentException("User ID 0 may only be used to clear all user codes");
        if (Sg1.Enums<UserIdStatus>(getStoredValue(SupportedUserIdStatuses(ep))) is { } statuses && !statuses.Contains(status))
            throw new ArgumentException($"The user ID status {Name(status)} is not supported by the node");
        if (status == UserIdStatus.Available) code = null;
        else if (getStoredValue(SupportedAsciiChars(ep)) is string chars)
        {
            var text = code as string ?? Encoding.UTF8.GetString(UserCodes.ToBytes(code));
            if (!UserCodes.Validate(text, chars))
                throw new ArgumentException($"The user code must consist of 4 to 10 of the following characters: {chars}");
        }
        return new UserCodeExtendedUserCodeSet([new UserCodeEntry(userId, status, code)]);
    }

    private static CommandClass? SetStoredValue(ValueId id, object? value, ValueSetOptions options)
    {
        var stored = Sg1.Stored(options);
        var ep = id.Endpoint;
        // zwave-js refuses these while the capabilities are unknown. Without any stored values there is nothing to check.
        if (options.StoredValues is not null)
        {
            if (id.Property == "keypadMode" && stored(SupportedKeypadModes(ep)) is null)
                throw new ArgumentException("The keypad mode can only be set after the interview is complete!");
            if (id.Property is "adminCode" or "masterCode")
            {
                if (stored(SupportsAdminCode(ep)) is not true) throw new ArgumentException("The node does not support an admin code!");
                if (stored(SupportedAsciiChars(ep)) is not string) throw new ArgumentException("The admin code can only be set after the interview is complete!");
            }
        }
        // The hook does not get the node's version; only version 2 nodes report capabilities, and their interview needs them.
        // Version 2 nodes must be set with Extended User Code Set (CL:0063.01.31.02.1).
        var version = stored(SupportsMultipleUserCodeSet(ep)) is not null ? (byte)2 : (byte)1;
        return CreateSetValueCommand(id, value, stored, version);
    }

    /// <summary>The Get for one user: Extended User Code Get above ID 255, else Get.</summary>
    public static CommandClass GetUserCode(int userId) => userId > 255 ? new UserCodeExtendedUserCodeGet(userId) : new UserCodeGet((byte)userId);

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.UserCode, 2, new Dictionary<byte, CcParser>
    {
        [Set] = UserCodeSet.Parse,
        [Get] = UserCodeGet.Parse,
        [Report] = UserCodeReport.Parse,
        [UsersNumberGet] = (_, _) => new UserCodeUsersNumberGet(),
        [UsersNumberReport] = UserCodeUsersNumberReport.Parse,
        [CapabilitiesGet] = (_, _) => new UserCodeCapabilitiesGet(),
        [CapabilitiesReport] = UserCodeCapabilitiesReport.Parse,
        [KeypadModeSet] = UserCodeKeypadModeSet.Parse,
        [KeypadModeGet] = (_, _) => new UserCodeKeypadModeGet(),
        [KeypadModeReport] = UserCodeKeypadModeReport.Parse,
        [ExtendedUserCodeSet] = UserCodeExtendedUserCodeSet.Parse,
        [ExtendedUserCodeGet] = UserCodeExtendedUserCodeGet.Parse,
        [ExtendedUserCodeReport] = UserCodeExtendedUserCodeReport.Parse,
        [AdminCodeSet] = UserCodeAdminCodeSet.Parse,
        [AdminCodeGet] = (_, _) => new UserCodeAdminCodeGet(),
        [AdminCodeReport] = UserCodeAdminCodeReport.Parse,
        [UserCodeChecksumGet] = (_, _) => new UserCodeUserCodeChecksumGet(),
        [UserCodeChecksumReport] = UserCodeUserCodeChecksumReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = SetStoredValue,
        PollValue = id => id.Property switch
        {
            "keypadMode" => new UserCodeKeypadModeGet(),
            "adminCode" => new UserCodeAdminCodeGet(),
            "userIdStatus" or "userCode" => id.KeyAsInt() is { } userId
                ? GetUserCode(userId)
                : throw new ArgumentException($"User Code {id.Property} needs a user ID as property key."),
            _ => null,
        },
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public IReadOnlyList<CommandClasses> DependsOn { get; } = [CommandClasses.UserCredential];

        private static ValueId UserCredentialUsers(byte endpoint) => new(CommandClasses.UserCredential, endpoint, "supportedUsers");

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var ep = ctx.EndpointIndex;
            if (ctx.Supports(CommandClasses.UserCredential))
            {
                var u3cUsers = ctx.GetValue(UserCredentialUsers(ep));
                if (u3cUsers is null)
                {
                    ctx.Log("Could not determine if the node uses User Credential CC for user management, continuing with User Code CC interview...");
                }
                else if (Cch.ToInt(u3cUsers) > 0)
                {
                    ctx.Log("Node uses User Credential CC for user management, skipping User Code CC interview...");
                    return Result.Success();
                }
            }

            // zwave-js clears the codes only on the initial interview (node not yet bootstrapped). The interview context
            // has no such flag, so a node whose user count is already stored counts as bootstrapped.
            var bootstrapped = ctx.GetValue(SupportedUsers(ep)) is not null;

            var statuses = DefaultUserIdStatuses(ctx.Version);
            if (ctx.Version >= 2)
            {
                ctx.Log("querying capabilities...");
                var caps = await ctx.GetAsync(new UserCodeCapabilitiesGet(), ct).ConfigureAwait(false);
                if (caps.IsFailure)
                {
                    ctx.Log("User Code capabilities query timed out, skipping interview...");
                    return Result.Success();
                }
                statuses = caps.Value!.SupportedUserIdStatuses;
                // zwave-js derives the keypad mode states from the stored capabilities when a keypad mode report is stored.
                ctx.SetMetadata(KeypadModeValue(ep), KeypadModeMetadata(caps.Value.SupportedKeypadModes));
            }

            ctx.Log("querying number of user codes...");
            var users = await ctx.GetAsync(new UserCodeUsersNumberGet(), ct).ConfigureAwait(false);
            if (users.IsFailure)
            {
                ctx.Log("Querying number of user codes timed out, skipping interview...");
                return Result.Success();
            }

            for (var userId = 1; userId <= users.Value!.SupportedUsers; userId++)
            {
                ctx.SetMetadata(UserIdStatusValue(userId, ep), UserIdStatusMetadata(userId, statuses));
                ctx.SetMetadata(UserCode(userId, ep), UserCodeMetadata(userId));
            }

            var action = ctx.Device?.UserCodes;
            var queryAll = action == UserCodeAction.Query || (action is null && QueryAllUserCodes);
            var clear = action == UserCodeAction.Clear || (action is null && ClearUserCodesOnFirstInterview);
            await RefreshAsync(ctx, queryAll, bootstrapped, clear, ct).ConfigureAwait(false);
            return Result.Success();
        }

        // Calling refreshValues directly means the user wants the codes queried.
        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            await RefreshAsync(ctx, true, true, false, ct).ConfigureAwait(false);
            return Result.Success();
        }

        private static async Task RefreshAsync(ICcInterviewContext ctx, bool queryAllUserCodes, bool bootstrapped, bool clearOnFirst, CancellationToken ct)
        {
            var ep = ctx.EndpointIndex;
            if (ctx.Supports(CommandClasses.UserCredential) && !(ctx.GetValue(UserCredentialUsers(ep)) is { } u && Cch.ToInt(u) == 0)) return;

            var supportsAdminCode = ctx.GetValue(SupportsAdminCode(ep)) is true;
            var supportsChecksum = ctx.GetValue(SupportsUserCodeChecksum(ep)) is true;
            var keypadModes = Sg1.Enums<KeypadMode>(ctx.GetValue(SupportedKeypadModes(ep))) ?? [];
            var supportedUsers = ctx.GetValue(SupportedUsers(ep)) is { } n ? Cch.ToInt(n) : 0;
            var multipleReport = ctx.GetValue(SupportsMultipleUserCodeReport(ep)) is true;
            var firstWithoutQuery = !bootstrapped && !queryAllUserCodes;
            var delete = firstWithoutQuery && clearOnFirst;

            if (ctx.Version >= 2)
            {
                if (supportsAdminCode)
                {
                    ctx.Log("querying admin code...");
                    await ctx.GetAsync(new UserCodeAdminCodeGet(), ct).ConfigureAwait(false);
                }
                if (keypadModes.Count > 1)
                {
                    ctx.Log("querying active keypad mode...");
                    await ctx.GetAsync(new UserCodeKeypadModeGet(), ct).ConfigureAwait(false);
                }

                var storedChecksum = ctx.GetValue(UserCodeChecksum(ep)) is { } c ? Cch.ToInt(c) : 0;
                int? currentChecksum = 0;
                // Reading the checksum stores it. When the codes are left unread it must stay unknown, or a later refresh
                // would find it unchanged and never read them.
                if (supportsChecksum && (delete || !firstWithoutQuery))
                {
                    ctx.Log("retrieving current user code checksum...");
                    var checksum = await ctx.GetAsync(new UserCodeUserCodeChecksumGet(), ct).ConfigureAwait(false);
                    currentChecksum = checksum.IsSuccess ? checksum.Value!.UserCodeChecksum : null;
                }

                if (firstWithoutQuery && !delete)
                {
                    ctx.Log("Initial interview, user codes are left on the device and not queried");
                }
                else if (delete)
                {
                    ctx.Log("Initial interview, clearing all user codes...");
                    await ctx.SendAsync(new UserCodeExtendedUserCodeSet([new UserCodeEntry(0, UserIdStatus.Available)]), ct).ConfigureAwait(false);
                }
                else if (!supportsChecksum || currentChecksum != storedChecksum || (currentChecksum != 0 && !AnyUserKnown(ctx, supportedUsers)))
                {
                    ctx.Log("checksum changed or is not supported, querying all user codes...");
                    if (multipleReport)
                    {
                        var nextUserId = 1;
                        while (nextUserId > 0 && nextUserId <= supportedUsers)
                        {
                            var response = await ctx.GetAsync(new UserCodeExtendedUserCodeGet(nextUserId, reportMore: true), ct).ConfigureAwait(false);
                            if (response.IsFailure)
                            {
                                ctx.Log($"Querying user code #{nextUserId} timed out, skipping the remaining interview...");
                                break;
                            }
                            nextUserId = response.Value!.NextUserId;
                        }
                    }
                    else
                    {
                        for (var userId = 1; userId <= supportedUsers; userId++) await GetOneAsync(ctx, userId, ct).ConfigureAwait(false);
                    }
                }
            }
            else if (delete)
            {
                ctx.Log("Initial interview, clearing all user codes...");
                await ctx.SendAsync(new UserCodeSet(0, UserIdStatus.Available), ct).ConfigureAwait(false);
            }
            else if (firstWithoutQuery)
            {
                ctx.Log("Initial interview, user codes are left on the device and not queried");
            }
            else
            {
                ctx.Log("querying all user codes...");
                for (var userId = 1; userId <= supportedUsers; userId++) await GetOneAsync(ctx, userId, ct).ConfigureAwait(false);
            }
        }

        // A checksum other than 0 means codes are set. When none was ever read, the stored checksum says nothing about them.
        private static bool AnyUserKnown(ICcInterviewContext ctx, int supportedUsers)
        {
            for (var userId = 1; userId <= supportedUsers; userId++)
                if (ctx.GetValue(UserIdStatusValue(userId, ctx.EndpointIndex)) is not null) return true;
            return false;
        }

        private static async Task GetOneAsync(ICcInterviewContext ctx, int userId, CancellationToken ct)
        {
            if (userId > 255) await ctx.GetAsync(new UserCodeExtendedUserCodeGet(userId), ct).ConfigureAwait(false);
            else await ctx.GetAsync(new UserCodeGet((byte)userId), ct).ConfigureAwait(false);
        }
    }

    /// <summary>The values zwave-js stores for one user code (<c>persistUserCode</c>).</summary>
    /// <remarks>
    /// For <see cref="UserIdStatus.StatusNotAvailable"/> zwave-js removes both values; here they are set to null. The status
    /// carries no metadata, so a report does not replace the states the interview derived from the capabilities.
    /// </remarks>
    internal static IEnumerable<ValueUpdate> PersistUserCode(byte endpoint, int userId, UserIdStatus status, object? userCode)
    {
        if (status == UserIdStatus.StatusNotAvailable)
        {
            yield return new ValueUpdate(UserIdStatusValue(userId, endpoint), null);
            yield return new ValueUpdate(UserCode(userId, endpoint), null);
            yield break;
        }
        yield return new ValueUpdate(UserIdStatusValue(userId, endpoint), (int)status);
        yield return new ValueUpdate(UserCode(userId, endpoint), userCode, UserCodeMetadata(userId, userCode));
    }

    /// <summary>
    /// <see cref="PersistUserCode(byte, int, UserIdStatus, object?)"/> with the stored values: the status gets the states the
    /// node supports, and an unsupported user only clears what is stored.
    /// </summary>
    internal static IEnumerable<ValueUpdate> PersistUserCode(byte endpoint, int userId, UserIdStatus status, object? userCode, byte version,
        Func<ValueId, object?> storedValue)
    {
        if (status == UserIdStatus.StatusNotAvailable)
            return Sg1.Clear([UserIdStatusValue(userId, endpoint), UserCode(userId, endpoint)], storedValue);
        var statuses = Sg1.Enums<UserIdStatus>(storedValue(SupportedUserIdStatuses(endpoint))) ?? DefaultUserIdStatuses(version);
        return PersistUserCode(endpoint, userId, status, userCode)
            .Select(u => u.Id.Property == "userIdStatus" ? u with { Metadata = UserIdStatusMetadata(userId, statuses) } : u);
    }

    /// <summary>The CC version a parsed command is evaluated with (zwave-js <c>getEffectiveCCVersion</c>: unknown → implemented).</summary>
    internal static byte EffectiveVersion(CcFrame frame, CcContext context)
    {
        var v = context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, CommandClasses.UserCode);
        return v == 0 ? (byte)2 : v;
    }
}

/// <summary>Sets or clears one user code (user ID 0 with <see cref="UserIdStatus.Available"/> clears all).</summary>
public sealed class UserCodeSet : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="userId">The user ID (1–255; 0 clears all).</param>
    /// <param name="userIdStatus">The status; <see cref="UserIdStatus.Available"/> clears the code.</param>
    /// <param name="userCode">The code (4–10 characters or bytes; a <see cref="string"/> or <c>byte[]</c>), unless clearing.</param>
    public UserCodeSet(int userId, UserIdStatus userIdStatus, object? userCode = null)
    {
        if (userId < 0) throw new ArgumentException("UserCodeSet: The user ID must be between greater than 0.", nameof(userId));
        if (userId == 0 && userIdStatus != UserIdStatus.Available)
            throw new ArgumentException("UserCodeSet: User ID 0 may only be used to clear all user codes", nameof(userId));
        UserId = userId;
        UserIdStatus = userIdStatus;
        if (userIdStatus == UserIdStatus.Available)
        {
            UserCode = "\0\0\0\0";
        }
        else
        {
            var length = UserCodes.Length(userCode);
            if (length is < 4 or > 10)
                throw new ArgumentException($"UserCodeSet: The user code must have a length of 4 to 10 {(userCode is string ? "characters" : "bytes")}", nameof(userCode));
            UserCode = userCode!;
        }
    }

    private UserCodeSet(int userId, UserIdStatus userIdStatus, byte[] rawCode)
    {
        UserId = userId;
        UserIdStatus = userIdStatus;
        UserCode = rawCode;
    }

    /// <summary>
    /// A Set with exactly these code bytes and no checks on status or length, for devices that need a non-standard
    /// payload (e.g. RFID keypads that store raw tag IDs, or clear a slot with ten zero bytes).
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="userIdStatus">The status.</param>
    /// <param name="code">The code bytes, sent as they are.</param>
    public static UserCodeSet Raw(int userId, UserIdStatus userIdStatus, byte[] code)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (userId is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(userId), "The user ID must be between 0 and 255.");
        return new UserCodeSet(userId, userIdStatus, (byte[])code.Clone());
    }

    /// <summary>The user ID.</summary>
    public int UserId { get; }

    /// <summary>The status.</summary>
    public UserIdStatus UserIdStatus { get; }

    /// <summary>The code (a <see cref="string"/> or <c>byte[]</c>; four NUL characters when clearing).</summary>
    public object UserCode { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)UserId).Byte((byte)UserIdStatus).Bytes(UserCodes.ToBytes(UserCode));

    /// <inheritdoc/>
    public override string ToString() => $"{base.ToString()}: user {UserId}, status {UserIdStatus}, code {UserCodes.ToLogString(UserCode)}";

    internal static UserCodeSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var userId = r.ReadByte();
        var status = (UserIdStatus)r.ReadByte();
        if (status == UserIdStatus.StatusNotAvailable) throw new ArgumentException("Invalid user ID status");
        return status == UserIdStatus.Available ? new UserCodeSet(userId, status) : new UserCodeSet(userId, status, r.ReadRest().ToArray());
    }
}

/// <summary>Asks for one user code (user IDs up to 255).</summary>
/// <param name="userId">The user ID.</param>
public sealed class UserCodeGet(byte userId) : CcGet<UserCodeReport>
{
    /// <summary>The user ID.</summary>
    public byte UserId => userId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(userId);

    internal static UserCodeGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>One user code.</summary>
/// <param name="userId">The user ID.</param>
/// <param name="userIdStatus">The status.</param>
/// <param name="userCode">The code: a <see cref="string"/> or <c>byte[]</c>; "" when empty.</param>
public sealed class UserCodeReport(int userId, UserIdStatus userIdStatus, object? userCode = null) : CommandClass
{
    /// <summary>The user ID.</summary>
    public int UserId => userId;

    /// <summary>The status.</summary>
    public UserIdStatus UserIdStatus => userIdStatus;

    /// <summary>The code: a <see cref="string"/> or <c>byte[]</c>; "" when empty.</summary>
    public object UserCode { get; } = userCode ?? "";

    /// <summary>
    /// The code bytes exactly as received (trailing zeros kept), or null when the report was created in code. Devices
    /// that store raw tag IDs need these, because <see cref="UserCode"/> drops trailing zero bytes.
    /// </summary>
    public byte[]? RawCode { get; init; }

    private byte _version = 2;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)userId).Byte((byte)userIdStatus).Bytes(UserCodes.ToBytes(UserCode));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => UserCodeCc.PersistUserCode(EndpointIndex, userId, userIdStatus, UserCode);

    /// <summary>The values as zwave-js <c>persistValues</c> stores them, with the status states the node supports.</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue) =>
        UserCodeCc.PersistUserCode(EndpointIndex, userId, userIdStatus, UserCode, _version, storedValue);

    /// <inheritdoc/>
    public override string ToString() => $"{base.ToString()}: user {userId}, status {userIdStatus}, code {UserCodes.ToLogString(UserCode)}";

    internal static UserCodeReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var userId = p[0];
        var status = (UserIdStatus)p[1];
        if (p.Length == 2 && status is UserIdStatus.Available or UserIdStatus.StatusNotAvailable)
            return new UserCodeReport(userId, status, "") { _version = UserCodeCc.EffectiveVersion(frame, context) };
        if (p.Length < 6) throw new PayloadTooShortException(6, p.Length);

        var code = p[2..];
        while (code.Length > 0 && code[^1] == 0) code = code[..^1];
        var text = Encoding.UTF8.GetString(code);
        object userCode = UserCodes.IsPrintableAscii(text) ? text
            : UserCodes.IsPrintableAscii(text.Trim()) ? text.Trim()
            : code.ToArray();
        return new UserCodeReport(userId, status, userCode) { RawCode = p[2..].ToArray(), _version = UserCodeCc.EffectiveVersion(frame, context) };
    }
}

/// <summary>Asks for the number of supported users.</summary>
public sealed class UserCodeUsersNumberGet : CcGet<UserCodeUsersNumberReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.UsersNumberGet;
}

/// <summary>The number of supported users.</summary>
/// <param name="supportedUsers">Number of users (version 2: up to 65535).</param>
public sealed class UserCodeUsersNumberReport(int supportedUsers) : CommandClass
{
    /// <summary>Number of users.</summary>
    public int SupportedUsers => supportedUsers;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.UsersNumberReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)Math.Min(255, supportedUsers)).UInt16((ushort)supportedUsers);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedUsers"), supportedUsers);
    }

    internal static UserCodeUsersNumberReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var users = r.ReadByte();
        return new UserCodeUsersNumberReport(r.Remaining >= 2 ? r.ReadUInt16() : users);
    }
}

/// <summary>Asks for the capabilities (version 2).</summary>
public sealed class UserCodeCapabilitiesGet : CcGet<UserCodeCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.CapabilitiesGet;
}

/// <summary>The capabilities (version 2).</summary>
public sealed class UserCodeCapabilitiesReport : CommandClass
{
    /// <summary>Supports the admin code.</summary>
    public bool SupportsAdminCode { get; init; }

    /// <summary>Supports deactivating the admin code.</summary>
    public bool SupportsAdminCodeDeactivation { get; init; }

    /// <summary>Supports the user code checksum.</summary>
    public bool SupportsUserCodeChecksum { get; init; }

    /// <summary>Supports several codes per Extended User Code Report.</summary>
    public bool SupportsMultipleUserCodeReport { get; init; }

    /// <summary>Supports several codes per Extended User Code Set.</summary>
    public bool SupportsMultipleUserCodeSet { get; init; }

    /// <summary>Supported user ID statuses.</summary>
    public required IReadOnlyList<UserIdStatus> SupportedUserIdStatuses { get; init; }

    /// <summary>Supported keypad modes.</summary>
    public required IReadOnlyList<KeypadMode> SupportedKeypadModes { get; init; }

    /// <summary>The characters codes may contain.</summary>
    public required string SupportedAsciiChars { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.CapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        static byte[] Mask(IEnumerable<int> values, int start)
        {
            var list = values.ToList();
            return BitMask.Encode(list, list.Count == 0 ? start : list.Max(), start);
        }
        var statuses = Mask(SupportedUserIdStatuses.Select(s => (int)s), 0);
        var modes = Mask(SupportedKeypadModes.Select(m => (int)m), 0);
        var keys = Mask(SupportedAsciiChars.Select(c => (int)c), 0);
        writer.Byte((byte)((SupportsAdminCode ? 0x80 : 0) | (SupportsAdminCodeDeactivation ? 0x40 : 0) | (statuses.Length & 0x1F))).Bytes(statuses);
        writer.Byte((byte)((SupportsUserCodeChecksum ? 0x80 : 0) | (SupportsMultipleUserCodeReport ? 0x40 : 0) | (SupportsMultipleUserCodeSet ? 0x20 : 0)
            | (modes.Length & 0x1F))).Bytes(modes);
        writer.Byte((byte)(keys.Length & 0x1F)).Bytes(keys);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportsAdminCode"), SupportsAdminCode);
        yield return new ValueUpdate(Value("supportsAdminCodeDeactivation"), SupportsAdminCodeDeactivation);
        yield return new ValueUpdate(Value("supportsUserCodeChecksum"), SupportsUserCodeChecksum);
        yield return new ValueUpdate(Value("supportsMultipleUserCodeReport"), SupportsMultipleUserCodeReport);
        yield return new ValueUpdate(Value("supportsMultipleUserCodeSet"), SupportsMultipleUserCodeSet);
        yield return new ValueUpdate(Value("supportedUserIDStatuses"), Sg1.Ints(SupportedUserIdStatuses));
        yield return new ValueUpdate(Value("supportedKeypadModes"), Sg1.Ints(SupportedKeypadModes));
        yield return new ValueUpdate(Value("supportedASCIIChars"), SupportedAsciiChars);
    }

    internal static UserCodeCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var b1 = r.ReadByte();
        var statuses = BitMask.Parse(r.ReadBytes(b1 & 0x1F), 0).Select(s => (UserIdStatus)s).ToList();
        var b2 = r.ReadByte();
        var modes = BitMask.Parse(r.ReadBytes(b2 & 0x1F), 0).Select(m => (KeypadMode)m).ToList();
        var b3 = r.ReadByte();
        var keys = BitMask.Parse(r.ReadBytes(b3 & 0x1F), 0);
        return new UserCodeCapabilitiesReport
        {
            SupportsAdminCode = (b1 & 0x80) != 0,
            SupportsAdminCodeDeactivation = (b1 & 0x40) != 0,
            SupportedUserIdStatuses = statuses,
            SupportsUserCodeChecksum = (b2 & 0x80) != 0,
            SupportsMultipleUserCodeReport = (b2 & 0x40) != 0,
            SupportsMultipleUserCodeSet = (b2 & 0x20) != 0,
            SupportedKeypadModes = modes,
            SupportedAsciiChars = UserCodes.Ascii([.. keys.Select(k => (byte)k)]),
        };
    }
}

/// <summary>Sets the keypad mode (version 2).</summary>
/// <param name="keypadMode">The mode.</param>
public sealed class UserCodeKeypadModeSet(KeypadMode keypadMode) : CommandClass
{
    /// <summary>The mode.</summary>
    public KeypadMode KeypadMode => keypadMode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.KeypadModeSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)keypadMode);

    internal static UserCodeKeypadModeSet Parse(CcFrame frame, CcContext context) => new((KeypadMode)frame.Reader().ReadByte());
}

/// <summary>Asks for the keypad mode (version 2).</summary>
public sealed class UserCodeKeypadModeGet : CcGet<UserCodeKeypadModeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.KeypadModeGet;
}

/// <summary>The keypad mode (version 2).</summary>
/// <param name="keypadMode">The mode.</param>
public sealed class UserCodeKeypadModeReport(KeypadMode keypadMode) : CommandClass
{
    /// <summary>The mode.</summary>
    public KeypadMode KeypadMode => keypadMode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.KeypadModeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)keypadMode);

    /// <inheritdoc/>
    /// <remarks>No metadata: the states come from the stored supported modes, see <see cref="GetValues(Func{ValueId, object?})"/>.</remarks>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("keypadMode"), (int)keypadMode);
    }

    /// <summary>The keypad mode with the modes the node supports as states (zwave-js <c>persistValues</c>).</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        var modes = Sg1.Enums<KeypadMode>(storedValue(Value("supportedKeypadModes"))) ?? [keypadMode];
        yield return new ValueUpdate(Value("keypadMode"), (int)keypadMode, UserCodeCc.KeypadModeMetadata(modes));
    }

    internal static UserCodeKeypadModeReport Parse(CcFrame frame, CcContext context) => new((KeypadMode)frame.Reader().ReadByte());
}

/// <summary>Sets (or with an empty code, deactivates) the admin code (version 2).</summary>
/// <param name="adminCode">The admin code (a secret).</param>
public sealed class UserCodeAdminCodeSet(string adminCode) : CommandClass
{
    /// <summary>The admin code.</summary>
    public string AdminCode => adminCode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.AdminCodeSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(adminCode.Length & 0x0F)).Bytes(Encoding.ASCII.GetBytes(adminCode));

    /// <inheritdoc/>
    public override string ToString() => $"{base.ToString()}: admin code {UserCodes.ToLogString(adminCode)}";

    internal static UserCodeAdminCodeSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCodeAdminCodeSet(UserCodes.Ascii(r.ReadBytes(r.ReadByte() & 0x0F)));
    }
}

/// <summary>Asks for the admin code (version 2).</summary>
public sealed class UserCodeAdminCodeGet : CcGet<UserCodeAdminCodeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.AdminCodeGet;
}

/// <summary>The admin code (version 2).</summary>
/// <param name="adminCode">The admin code (a secret; empty: deactivated).</param>
public sealed class UserCodeAdminCodeReport(string adminCode) : CommandClass
{
    /// <summary>The admin code.</summary>
    public string AdminCode => adminCode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.AdminCodeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(adminCode.Length & 0x0F)).Bytes(Encoding.ASCII.GetBytes(adminCode));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("adminCode"), adminCode, UserCodeCc.AdminCodeMetadata);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{base.ToString()}: admin code {UserCodes.ToLogString(adminCode)}";

    internal static UserCodeAdminCodeReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new UserCodeAdminCodeReport(UserCodes.Ascii(r.ReadBytes(r.ReadByte() & 0x0F)));
    }
}

/// <summary>Asks for the user code checksum (version 2).</summary>
public sealed class UserCodeUserCodeChecksumGet : CcGet<UserCodeUserCodeChecksumReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.UserCodeChecksumGet;
}

/// <summary>The checksum over all user codes (version 2).</summary>
/// <param name="userCodeChecksum">The CRC-16.</param>
public sealed class UserCodeUserCodeChecksumReport(ushort userCodeChecksum) : CommandClass
{
    /// <summary>The checksum.</summary>
    public ushort UserCodeChecksum => userCodeChecksum;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.UserCodeChecksumReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16(userCodeChecksum);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("userCodeChecksum"), (int)userCodeChecksum);
    }

    internal static UserCodeUserCodeChecksumReport Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadUInt16());
}

/// <summary>Sets or clears one or more user codes, with 16-bit user IDs (version 2).</summary>
/// <param name="userCodes">The codes; user ID 0 with <see cref="UserIdStatus.Available"/> clears all.</param>
public sealed class UserCodeExtendedUserCodeSet(IReadOnlyList<UserCodeEntry> userCodes) : CommandClass
{
    /// <summary>The codes.</summary>
    public IReadOnlyList<UserCodeEntry> UserCodes => userCodes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.ExtendedUserCodeSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)userCodes.Count);
        foreach (var code in userCodes)
        {
            var bytes = Specialized.UserCodes.ToBytes(code.UserCode);
            writer.UInt16((ushort)code.UserId).Byte((byte)code.UserIdStatus).Byte((byte)bytes.Length).Bytes(bytes);
        }
    }

    /// <inheritdoc/>
    public override string ToString() => $"{base.ToString()}: {string.Join(", ", userCodes)}";

    internal static UserCodeExtendedUserCodeSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var count = r.ReadByte();
        var codes = new List<UserCodeEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var userId = r.ReadUInt16();
            var status = (UserIdStatus)r.ReadByte();
            var code = r.ReadBytes(r.ReadByte());
            codes.Add(status == UserIdStatus.Available ? new UserCodeEntry(userId, status) : new UserCodeEntry(userId, status, Specialized.UserCodes.Decode(code)));
        }
        return new UserCodeExtendedUserCodeSet(codes);
    }
}

/// <summary>Asks for one user code, or for it and the following ones (version 2).</summary>
/// <param name="userId">The (first) user ID.</param>
/// <param name="reportMore">Ask for as many codes as fit into the report.</param>
public sealed class UserCodeExtendedUserCodeGet(int userId, bool reportMore = false) : CcGet<UserCodeExtendedUserCodeReport>
{
    /// <summary>The (first) user ID.</summary>
    public int UserId => userId;

    /// <summary>Ask for more codes.</summary>
    public bool ReportMore => reportMore;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.ExtendedUserCodeGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16((ushort)userId).Byte(reportMore ? (byte)1 : (byte)0);

    internal static UserCodeExtendedUserCodeGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var userId = r.ReadUInt16();
        return new UserCodeExtendedUserCodeGet(userId, (r.ReadByte() & 1) != 0);
    }
}

/// <summary>One or more user codes and the next user ID that has one (version 2).</summary>
/// <param name="userCodes">The codes (as ASCII strings).</param>
/// <param name="nextUserId">The next user ID with a code (0: none).</param>
public sealed class UserCodeExtendedUserCodeReport(IReadOnlyList<UserCodeEntry> userCodes, int nextUserId) : CommandClass
{
    /// <summary>The codes.</summary>
    public IReadOnlyList<UserCodeEntry> UserCodes => userCodes;

    /// <summary>The next user ID with a code (0: none).</summary>
    public int NextUserId => nextUserId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.UserCode;

    /// <inheritdoc/>
    public override byte Command => UserCodeCc.ExtendedUserCodeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (userCodes.Count > 255) throw new ArgumentException("An extended user code report can contain at most 255 codes");
        writer.Byte((byte)userCodes.Count);
        foreach (var code in userCodes)
        {
            var bytes = Specialized.UserCodes.ToBytes(code.UserCode);
            if (bytes.Length > 15) throw new ArgumentException("User codes must not be longer than 15 characters");
            writer.UInt16((ushort)code.UserId).Byte((byte)code.UserIdStatus).Byte((byte)bytes.Length).Bytes(bytes);
        }
        writer.UInt16((ushort)nextUserId);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() =>
        userCodes.SelectMany(c => UserCodeCc.PersistUserCode(EndpointIndex, c.UserId, c.UserIdStatus, c.UserCode));

    /// <summary>The values as zwave-js <c>persistValues</c> stores them, with the status states the node supports.</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue) =>
        userCodes.SelectMany(c => UserCodeCc.PersistUserCode(EndpointIndex, c.UserId, c.UserIdStatus, c.UserCode, 2, storedValue));

    /// <inheritdoc/>
    public override string ToString() => $"{base.ToString()}: {string.Join(", ", userCodes)}, next user {nextUserId}";

    internal static UserCodeExtendedUserCodeReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var count = r.ReadByte();
        var codes = new List<UserCodeEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var userId = r.ReadUInt16();
            var status = (UserIdStatus)r.ReadByte();
            var length = r.ReadByte() & 0x0F;
            codes.Add(new UserCodeEntry(userId, status, Specialized.UserCodes.Ascii(r.ReadBytes(length))));
        }
        return new UserCodeExtendedUserCodeReport(codes, r.ReadUInt16());
    }
}
