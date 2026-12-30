using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class UserCredentialCcTests
{
    // "ab" in UTF-16BE, and the same with its last byte cut off (zwave-js UserCredentialCC.test.ts)
    private const string Utf16Ab = "00610062";
    private const string Utf16Odd = "006100";

    private static string UserSetHex(string name) =>
        "8305" + "00" + "0001" + "00" + "01" + "01" + "0000" + "02" + $"{name.Length / 2:X2}" + name;

    private static string UserReportHex(string name) =>
        "8307" + "04" + "0000" + "02" + "0001" + "0001" + "00" + "01" + "01" + "0000" + "02" + $"{name.Length / 2:X2}" + name;

    private static string CredentialSetHex(string data) => "830A" + "0001" + "02" + "0001" + "00" + $"{data.Length / 2:X2}" + data;

    private static string CredentialReportHex(string data, bool readBack = true) =>
        "830C" + "04" + "0001" + "02" + "0001" + (readBack ? "80" : "00") + $"{data.Length / 2:X2}" + data + "02" + "0001" + "00" + "0000";

    // "José Müller" in ISO-8859-1 (zwave-js UserCredentialCCUserName.test.ts)
    private static readonly string ExtendedAsciiName = "Jos" + (char)0xE9 + " M" + (char)0xFC + "ller";
    private const string ExtendedAsciiBytes = "4A6F73E9204DFC6C6C6572";

    [Fact]
    public void Utf16_user_names_are_decoded_and_odd_lengths_rejected()
    {
        Assert.Equal("ab", CcTest.Parse<UserCredentialUserSet>(UserSetHex(Utf16Ab)).UserName);
        Assert.NotNull(CcTest.Parse<UnknownCommand>(UserSetHex(Utf16Odd)).Reason);

        var report = CcTest.Parse<UserCredentialUserReport>(UserReportHex(Utf16Ab));
        Assert.Equal("ab", report.UserName);
        Assert.Equal((ushort)0, report.NextUserId);
        Assert.Equal(UserCredentialModifierType.ZWave, report.ModifierType);
        Assert.NotNull(CcTest.Parse<UnknownCommand>(UserReportHex(Utf16Odd)).Reason);
    }

    [Fact]
    public void Passwords_are_kept_as_received_and_odd_lengths_rejected()
    {
        Assert.Equal(Convert.FromHexString(Utf16Ab), CcTest.Parse<UserCredentialCredentialSet>(CredentialSetHex(Utf16Ab)).CredentialData);
        CcTest.Parse<UnknownCommand>(CredentialSetHex(Utf16Odd));

        Assert.Equal(Convert.FromHexString(Utf16Ab), CcTest.Parse<UserCredentialCredentialReport>(CredentialReportHex(Utf16Ab)).CredentialData);
        CcTest.Parse<UnknownCommand>(CredentialReportHex(Utf16Odd));

        // Without read-back the length is not checked.
        var noReadBack = CcTest.Parse<UserCredentialCredentialReport>(CredentialReportHex(Utf16Odd, readBack: false));
        Assert.False(noReadBack.CredentialReadBack);
        Assert.Null(noReadBack.CredentialData);
    }

    [Fact]
    public void Extended_ascii_names_use_one_byte_per_character()
    {
        var set = new UserCredentialUserSet(UserCredentialOperationType.Add, 1, UserCredentialUserType.General, true, UserCredentialRule.Single,
            nameEncoding: UserCredentialNameEncoding.ExtendedASCII, userName: ExtendedAsciiName);
        var hex = CcTest.Hex(set);
        Assert.Equal("83050000010001010000010B" + ExtendedAsciiBytes, hex);
        Assert.Equal(ExtendedAsciiName, CcTest.Parse<UserCredentialUserSet>(hex).UserName);

        var report = new UserCredentialUserReport(UserCredentialUserReportType.UserAdded, UserCredentialModifierType.ZWave, 1, 1,
            UserCredentialUserType.General, true, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ExtendedASCII, ExtendedAsciiName);
        var reportHex = CcTest.Hex(report);
        Assert.EndsWith(ExtendedAsciiBytes, reportHex);
        Assert.Equal(ExtendedAsciiName, CcTest.Parse<UserCredentialUserReport>(reportHex).UserName);

        // ASCII names are decoded byte by byte as well.
        var bytes = Convert.FromHexString(reportHex);
        bytes[15] = (byte)UserCredentialNameEncoding.ASCII;
        Assert.Equal(ExtendedAsciiName, CcTest.Parse<UserCredentialUserReport>(Convert.ToHexString(bytes)).UserName);
    }

    [Fact]
    public void User_set_refuses_names_it_cannot_encode_and_missing_fields()
    {
        UserCredentialUserSet Make(UserCredentialNameEncoding? enc, string name) =>
            new(UserCredentialOperationType.Add, 1, UserCredentialUserType.General, true, UserCredentialRule.Single, nameEncoding: enc, userName: name);
        Assert.Throws<ArgumentException>(() => CcTest.Hex(Make(UserCredentialNameEncoding.ExtendedASCII, "日本")));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(Make(UserCredentialNameEncoding.ASCII, ExtendedAsciiName)));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(Make(null, "John Doe")));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new UserCredentialUserSet(UserCredentialOperationType.Add, 1,
            UserCredentialUserType.Expiring, true, nameEncoding: UserCredentialNameEncoding.ASCII)));
    }

    [Fact]
    public void User_set_delete_and_expiring_users()
    {
        Assert.Equal("8305020005", CcTest.Hex(new UserCredentialUserSet(UserCredentialOperationType.Delete, 5, UserCredentialUserType.General, true)));
        var del = CcTest.Parse<UserCredentialUserSet>("8305020005");
        Assert.Equal(UserCredentialOperationType.Delete, del.OperationType);
        Assert.Null(del.UserType);

        var expiring = new UserCredentialUserSet(UserCredentialOperationType.Modify, 2, UserCredentialUserType.Expiring, false,
            UserCredentialRule.Dual, 90, UserCredentialNameEncoding.ASCII, "Bob");
        var hex = CcTest.Hex(expiring);
        Assert.Equal("830501000207000200 5A0003426F62".Replace(" ", ""), hex);
        var parsed = CcTest.Parse<UserCredentialUserSet>(hex);
        Assert.Equal((ushort)90, parsed.ExpiringTimeoutMinutes);
        Assert.Equal(UserCredentialRule.Dual, parsed.CredentialRule);
        Assert.False(parsed.Active);
    }

    [Fact]
    public void Credential_data_encoding()
    {
        var password = UserCredentialCc.EncodeCredentialData(UserCredentialType.Password, "zwavenodepassword");
        Assert.Equal(34, password.Length);
        Assert.Equal(new byte[] { 0x00, 0x7A, 0x00, 0x77 }, password[..4]);
        Assert.Equal(new byte[] { 0x31, 0x32, 0x33, 0x34 }, UserCredentialCc.EncodeCredentialData(UserCredentialType.PINCode, "1234"));

        Assert.Equal("abc", UserCredentialCc.NormalizeCredentialData(UserCredentialType.Password, [0x00, 0x61, 0x00, 0x62, 0x00, 0x63]));
        Assert.Equal("Front door 42!", UserCredentialCc.NormalizeCredentialData(UserCredentialType.Password,
            UserCredentialCc.EncodeCredentialData(UserCredentialType.Password, "Front door 42!")));
        Assert.Equal("1234", UserCredentialCc.NormalizeCredentialData(UserCredentialType.PINCode, "1234"u8));
        Assert.Equal(new byte[] { 0xDE, 0xAD }, UserCredentialCc.NormalizeCredentialData(UserCredentialType.RFIDCode, [0xDE, 0xAD]));
    }

    [Fact]
    public void Choose_name_encoding_picks_the_most_compact()
    {
        UserCredentialNameEncoding[] all = [UserCredentialNameEncoding.ASCII, UserCredentialNameEncoding.ExtendedASCII, UserCredentialNameEncoding.UTF16BE];
        Assert.Equal(UserCredentialNameEncoding.ASCII, UserCredentialCc.ChooseNameEncoding("John", all));
        Assert.Equal(UserCredentialNameEncoding.ExtendedASCII, UserCredentialCc.ChooseNameEncoding(ExtendedAsciiName, all));
        Assert.Equal(UserCredentialNameEncoding.UTF16BE, UserCredentialCc.ChooseNameEncoding("日", all));
        Assert.Null(UserCredentialCc.ChooseNameEncoding("日", [UserCredentialNameEncoding.ASCII]));
    }

    [Fact]
    public void User_names_are_stripped_of_control_characters()
    {
        // "a\u0007b\0junk" in ASCII
        var hex = "8307" + "04" + "0000" + "02" + "0001" + "0001" + "00" + "01" + "01" + "0000" + "00" + "07" + "61076200414243";
        Assert.Equal("ab", CcTest.Parse<UserCredentialUserReport>(hex).UserName);
    }

    [Fact]
    public void User_capabilities_report()
    {
        // 300 users, rules single+dual, max name 32, schedule + all-users checksum, encodings ASCII + UTF-16 (0b101 << 2),
        // user types General, Expiring, RemoteOnly
        var hex = "8302" + "012C" + "06" + "20" + (0x80 | 0x40 | (0b101 << 2)).ToString("X2") + "02" + "8102";
        var r = CcTest.Parse<UserCredentialUserCapabilitiesReport>(hex);
        Assert.Equal((ushort)300, r.NumberOfSupportedUsers);
        Assert.Equal([UserCredentialRule.Single, UserCredentialRule.Dual], r.SupportedCredentialRules);
        Assert.True(r.SupportsUserSchedule);
        Assert.True(r.SupportsAllUsersChecksum);
        Assert.False(r.SupportsUserChecksum);
        Assert.Equal([UserCredentialNameEncoding.ASCII, UserCredentialNameEncoding.UTF16BE], r.SupportedUserNameEncodings);
        Assert.Equal([UserCredentialUserType.General, UserCredentialUserType.Expiring, UserCredentialUserType.RemoteOnly], r.SupportedUserTypes);
        Assert.Equal(hex, CcTest.Hex(r));

        var values = CcTest.Values(r);
        Assert.Equal(300, values[UserCredentialCc.SupportedUsers()]);
        Assert.Equal(new[] { 1, 2 }, values[UserCredentialCc.SupportedCredentialRules()]);
        Assert.Equal(true, values[UserCredentialCc.SupportsAllUsersChecksum()]);

        // No encoding bits: all encodings are supported.
        var all = CcTest.Parse<UserCredentialUserCapabilitiesReport>("8302000102200000");
        Assert.Equal(3, all.SupportedUserNameEncodings.Count);
        Assert.Empty(all.SupportedUserTypes);
        Assert.IsType<UnknownCommand>(CcTest.Parse<UnknownCommand>("83020001022000"));
    }

    [Fact]
    public void Credential_capabilities_report()
    {
        // flags: checksum + admin code; 2 types: PIN (no learn), finger (learn, 30 s, 3 steps)
        var hex = "8304" + "C0" + "02" + "0109" + "0080" + "000A" + "0005" + "04" + "00" + "08" + "FF" + "00" + "1E" + "00" + "03" + "00" + "20";
        var r = CcTest.Parse<UserCredentialCredentialCapabilitiesReport>(hex);
        Assert.True(r.SupportsCredentialChecksum);
        Assert.True(r.SupportsAdminCode);
        Assert.False(r.SupportsAdminCodeDeactivation);
        Assert.Equal(2, r.CredentialTypes.Count);
        Assert.Equal(new UserCredentialCapability(10, 4, 8, 0, false), r.CredentialTypes[0].Value);
        Assert.Equal(new UserCredentialCapability(5, 0, 255, 32, true, 30, 3), r.CredentialTypes[1].Value);
        Assert.Equal(hex, CcTest.Hex(r));

        var values = CcTest.Values(r);
        Assert.Equal(new[] { 1, 9 }, values[UserCredentialCc.SupportedCredentialTypes()]);
        Assert.Equal(r.CredentialTypes[1].Value, values[UserCredentialCc.CredentialCapabilities(UserCredentialType.FingerBiometric)]);
        Assert.Equal(true, values[UserCredentialCc.SupportsAdminCode()]);

        // Learn without timeout is invalid.
        CcTest.Parse<UnknownCommand>("8304" + "00" + "01" + "09" + "80" + "0005" + "00" + "FF" + "00" + "03" + "20");
    }

    [Fact]
    public void Key_locker_capabilities_values_need_version_2()
    {
        var hex = "831E" + "01" + "01" + "0004" + "0010" + "0020";
        var v2 = CcTest.Parse<UserCredentialKeyLockerCapabilitiesReport>(hex, version: 2);
        Assert.Equal(new UserCredentialKeyLockerEntryCapability(4, 16, 32), v2.KeyLockerCapabilities[0].Value);
        Assert.Equal(hex, CcTest.Hex(v2));
        var values = CcTest.Values(v2);
        Assert.Equal(new[] { 1 }, values[UserCredentialCc.SupportedKeyLockerEntryTypes()]);
        Assert.Equal(v2.KeyLockerCapabilities[0].Value, values[UserCredentialCc.KeyLockerCapabilities(UserCredentialKeyLockerEntryType.DESFireApplicationIdAndKey)]);

        Assert.Empty(CcTest.Parse<UserCredentialKeyLockerCapabilitiesReport>(hex, version: 1).GetValues());
        Assert.Empty(CcTest.Parse<UserCredentialKeyLockerEntryReport>("832101010002", version: 1).GetValues());

        var entry = CcTest.Parse<UserCredentialKeyLockerEntryReport>("832101010002", version: 2);
        Assert.True(entry.Occupied);
        Assert.Equal((ushort)2, entry.EntrySlot);
        Assert.Equal(true, CcTest.Values(entry)[UserCredentialCc.KeyLockerEntry(UserCredentialKeyLockerEntryType.DESFireApplicationIdAndKey, 2)]);
        Assert.Equal("832101010002", CcTest.Hex(entry));
    }

    [Fact]
    public void User_report_values()
    {
        var r = CcTest.Parse<UserCredentialUserReport>(UserReportHex(Utf16Ab));
        var values = CcTest.Values(r);
        Assert.Equal(0, values[UserCredentialCc.UserType(1)]);
        Assert.Equal(true, values[UserCredentialCc.UserActive(1)]);
        Assert.Equal(1, values[UserCredentialCc.CredentialRule(1)]);
        Assert.Equal(0, values[UserCredentialCc.ExpiringTimeoutMinutes(1)]);
        Assert.Equal("ab", values[UserCredentialCc.UserName(1)]);
        Assert.Equal(2, values[UserCredentialCc.UserModifierType(1)]);
        Assert.Equal(1, values[UserCredentialCc.UserModifierNodeId(1)]);
        Assert.Equal("userType", UserCredentialCc.UserType(1).Property);
        Assert.Equal("1", UserCredentialCc.UserType(1).PropertyKey);

        // Deleted: the user's values are cleared, as is the all-users checksum.
        var deleted = new UserCredentialUserReport(UserCredentialUserReportType.UserDeleted, UserCredentialModifierType.ZWave, 1, 3,
            UserCredentialUserType.General, false, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, "");
        var dv = CcTest.Values(deleted);
        Assert.Null(dv[UserCredentialCc.UserName(3)]);
        Assert.Null(dv[UserCredentialCc.UserChecksum(3)]);
        Assert.True(dv.ContainsKey(UserCredentialCc.AllUsersChecksum()));

        // Unchanged: nothing.
        var unchanged = new UserCredentialUserReport(UserCredentialUserReportType.UserUnchanged, UserCredentialModifierType.ZWave, 1, 3,
            UserCredentialUserType.General, false, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, "");
        Assert.Empty(unchanged.GetValues());
    }

    [Fact]
    public void Credential_report_values()
    {
        var r = CcTest.Parse<UserCredentialCredentialReport>(CredentialReportHex(Utf16Ab));
        Assert.Equal(UserCredentialType.None, r.NextCredentialType);
        Assert.Equal((ushort)0, r.NextCredentialSlot);
        Assert.Equal(CredentialReportHex(Utf16Ab), CcTest.Hex(r));
        var values = CcTest.Values(r);
        var key = (2 << 16 | 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(key, UserCredentialCc.Credential(UserCredentialType.Password, 1).PropertyKey);
        Assert.Equal("ab", values[UserCredentialCc.Credential(UserCredentialType.Password, 1)]);
        Assert.Equal(1, values[UserCredentialCc.CredentialOwner(UserCredentialType.Password, 1)]);
        Assert.Equal(2, values[UserCredentialCc.CredentialModifierType(UserCredentialType.Password, 1)]);
        Assert.Equal(1, values[UserCredentialCc.CredentialModifierNodeId(UserCredentialType.Password, 1)]);

        // Deleted: cleared. Not part of a response to a Get: no next credential.
        var deleted = CcTest.Parse<UserCredentialCredentialReport>("830C" + "02" + "0001" + "01" + "0003" + "00" + "00" + "02" + "0001" + "00" + "0000");
        Assert.Null(deleted.NextCredentialType);
        Assert.All(deleted.GetValues(), v => Assert.Null(v.Value));
        Assert.Equal(4, deleted.GetValues().Count());

        // A secret never shows up in ToString.
        Assert.DoesNotContain("ab", r.ToString().Replace("Credential", ""));
    }

    [Fact]
    public void Credential_set_serializes_and_matches_its_report()
    {
        var set = new UserCredentialCredentialSet(1, UserCredentialType.PINCode, 2, UserCredentialOperationType.Add,
            UserCredentialCc.EncodeCredentialData(UserCredentialType.PINCode, "1234"));
        Assert.Equal("830A0001010002000431323334", CcTest.Hex(set));
        Assert.Equal("830A000101000202", CcTest.Hex(new UserCredentialCredentialSet(1, UserCredentialType.PINCode, 2, UserCredentialOperationType.Delete)));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new UserCredentialCredentialSet(1, UserCredentialType.PINCode, 2, UserCredentialOperationType.Add)));

        UserCredentialCredentialReport Report(UserCredentialCredentialReportType type, ushort slot) =>
            new(type, 1, UserCredentialType.PINCode, slot, false, null, UserCredentialModifierType.ZWave, 1);
        Assert.True(set.IsExpectedReport(Report(UserCredentialCredentialReportType.CredentialAdded, 2)));
        Assert.False(set.IsExpectedReport(Report(UserCredentialCredentialReportType.CredentialAdded, 3)));
        Assert.True(set.IsExpectedReport(Report(UserCredentialCredentialReportType.DuplicateCredential, 3)));
        Assert.False(set.IsExpectedReport(Report(UserCredentialCredentialReportType.ResponseToGet, 2)));

        var get = new UserCredentialCredentialGet(1, UserCredentialType.None, 0);
        Assert.Equal("830B0001000000", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(Report(UserCredentialCredentialReportType.ResponseToGet, 2)));
        Assert.False(get.IsExpectedReport(Report(UserCredentialCredentialReportType.CredentialAdded, 2)));
    }

    [Fact]
    public void User_get_and_set_match_their_reports()
    {
        UserCredentialUserReport Report(UserCredentialUserReportType type, ushort user) =>
            new(type, UserCredentialModifierType.ZWave, 1, user, UserCredentialUserType.General, true, UserCredentialRule.Single, 0,
                UserCredentialNameEncoding.ASCII, "", type == UserCredentialUserReportType.ResponseToGet ? (ushort)0 : null);
        var get = new UserCredentialUserGet(7);
        Assert.Equal("83060007", CcTest.Hex(get));
        Assert.Equal((ushort)7, CcTest.Parse<UserCredentialUserGet>("83060007").UserId);
        Assert.True(get.IsExpectedReport(Report(UserCredentialUserReportType.ResponseToGet, 1)));
        Assert.False(get.IsExpectedReport(Report(UserCredentialUserReportType.UserAdded, 7)));

        var set = new UserCredentialUserSet(UserCredentialOperationType.Delete, 7);
        Assert.True(set.IsExpectedReport(Report(UserCredentialUserReportType.UserDeleted, 7)));
        Assert.False(set.IsExpectedReport(Report(UserCredentialUserReportType.UserDeleted, 8)));
        Assert.False(set.IsExpectedReport(Report(UserCredentialUserReportType.ResponseToGet, 7)));
    }

    [Fact]
    public void Learn_commands()
    {
        var start = new UserCredentialCredentialLearnStart(1, UserCredentialType.FingerBiometric, 2, UserCredentialOperationType.Add, 30);
        Assert.Equal("830F000109000200 1E".Replace(" ", ""), CcTest.Hex(start));
        Assert.Equal((byte)30, CcTest.Parse<UserCredentialCredentialLearnStart>("830F0001090002001E").LearnTimeout);
        Assert.Equal("8310", CcTest.Hex(new UserCredentialCredentialLearnCancel()));
        CcTest.Parse<UserCredentialCredentialLearnCancel>("8310");

        var report = CcTest.Parse<UserCredentialCredentialLearnReport>("8311050001090002 02".Replace(" ", ""));
        Assert.Equal(UserCredentialLearnStatus.StepRetry, report.LearnStatus);
        Assert.Equal((byte)2, report.StepsRemaining);
        Assert.Empty(report.GetValues());
        Assert.Equal("831105000109000202", CcTest.Hex(report));
    }

    [Fact]
    public void Association_set_and_report()
    {
        var set = new UserCredentialAssociationSet(UserCredentialType.PINCode, 3, 9);
        Assert.Equal("831201000300 09".Replace(" ", ""), CcTest.Hex(set));
        Assert.Equal((ushort)9, CcTest.Parse<UserCredentialAssociationSet>("83120100030009").DestinationUserId);

        var report = CcTest.Parse<UserCredentialAssociationReport>("8313010003000900");
        Assert.True(set.IsExpectedReport(report));
        Assert.False(set.IsExpectedReport(new UserCredentialAssociationReport(UserCredentialType.PINCode, 4, 9, 0)));
        Assert.Equal(9, CcTest.Values(report)[UserCredentialCc.CredentialOwner(UserCredentialType.PINCode, 3)]);
        Assert.Empty(CcTest.Parse<UserCredentialAssociationReport>("8313010003000901").GetValues());
        Assert.Equal("8313010003000900", CcTest.Hex(report));
    }

    [Fact]
    public void Checksums()
    {
        Assert.Equal("8314", CcTest.Hex(new UserCredentialAllUsersChecksumGet()));
        var all = CcTest.Parse<UserCredentialAllUsersChecksumReport>("8315BEEF");
        Assert.Equal((ushort)0xBEEF, all.Checksum);
        Assert.Empty(all.GetValues());
        Assert.True(new UserCredentialAllUsersChecksumGet().IsExpectedReport(all));

        var userGet = new UserCredentialUserChecksumGet(5);
        Assert.Equal("83160005", CcTest.Hex(userGet));
        Assert.True(userGet.IsExpectedReport(CcTest.Parse<UserCredentialUserChecksumReport>("831700051234")));
        Assert.False(userGet.IsExpectedReport(CcTest.Parse<UserCredentialUserChecksumReport>("831700061234")));
        Assert.Equal("831700051234", CcTest.Hex(new UserCredentialUserChecksumReport(5, 0x1234)));

        var credGet = new UserCredentialCredentialChecksumGet(UserCredentialType.RFIDCode);
        Assert.Equal("831803", CcTest.Hex(credGet));
        Assert.Equal(UserCredentialType.RFIDCode, CcTest.Parse<UserCredentialCredentialChecksumGet>("831803").CredentialType);
        Assert.True(credGet.IsExpectedReport(CcTest.Parse<UserCredentialCredentialChecksumReport>("8319030102")));
        Assert.False(credGet.IsExpectedReport(CcTest.Parse<UserCredentialCredentialChecksumReport>("8319010102")));
    }

    [Fact]
    public void Admin_pin_code()
    {
        Assert.Equal("831A0431323334", CcTest.Hex(new UserCredentialAdminPinCodeSet("1234")));
        Assert.Equal("831A00", CcTest.Hex(new UserCredentialAdminPinCodeSet("")));
        Assert.Equal("1234", CcTest.Parse<UserCredentialAdminPinCodeSet>("831A0431323334").PinCode);

        var get = new UserCredentialAdminPinCodeGet();
        Assert.Equal("831B", CcTest.Hex(get));
        var report = CcTest.Parse<UserCredentialAdminPinCodeReport>("831C4431323334");
        Assert.Equal(UserCredentialAdminCodeOperationResult.ResponseToGet, report.OperationResult);
        Assert.Equal("1234", report.PinCode);
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal("1234", CcTest.Values(report)[UserCredentialCc.AdminPinCode()]);
        Assert.Equal("831C4431323334", CcTest.Hex(report));
        Assert.DoesNotContain("1234", report.ToString());

        var failed = CcTest.Parse<UserCredentialAdminPinCodeReport>("831C70");
        Assert.False(get.IsExpectedReport(failed));
        Assert.Empty(failed.GetValues());
    }

    [Fact]
    public void Key_locker_entry_commands()
    {
        Assert.Equal("831D", CcTest.Hex(new UserCredentialKeyLockerCapabilitiesGet()));
        var set = new UserCredentialKeyLockerEntrySet(UserCredentialKeyLockerEntryType.DESFireApplicationIdAndKey, 1, UserCredentialOperationType.Add, [0xAA, 0xBB]);
        Assert.Equal("831F010001000002AABB", CcTest.Hex(set));
        Assert.Equal(new byte[] { 0xAA, 0xBB }, CcTest.Parse<UserCredentialKeyLockerEntrySet>("831F010001000002AABB").EntryData);
        Assert.Equal("831F01000102", CcTest.Hex(new UserCredentialKeyLockerEntrySet(UserCredentialKeyLockerEntryType.DESFireApplicationIdAndKey, 1, UserCredentialOperationType.Delete)));

        var get = new UserCredentialKeyLockerEntryGet(UserCredentialKeyLockerEntryType.DESFireApplicationIdAndKey, 2);
        Assert.Equal("8320010002", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(new UserCredentialKeyLockerEntryReport(true, UserCredentialKeyLockerEntryType.DESFireApplicationIdAndKey, 2)));
        Assert.False(get.IsExpectedReport(new UserCredentialKeyLockerEntryReport(true, UserCredentialKeyLockerEntryType.DESFireApplicationIdAndKey, 3)));
    }

    [Fact]
    public void Definition_has_no_set_or_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.UserCredential)!;
        Assert.Equal(2, def.ImplementedVersion);
        Assert.NotNull(def.Interviewer);
        Assert.Null(def.SetValue);
        Assert.Null(def.PollValue);
        Assert.Equal("8301", CcTest.Hex(new UserCredentialUserCapabilitiesGet()));
        Assert.Equal("8303", CcTest.Hex(new UserCredentialCredentialCapabilitiesGet()));
        CcTest.Parse<UserCredentialUserCapabilitiesGet>("8301");
    }

    // ---- interview and refresh against a small lock ----

    private sealed class Lock
    {
        public SortedDictionary<ushort, List<(UserCredentialType Type, ushort Slot, string Pin)>> Users { get; } = [];
        public bool Checksums { get; init; }
        public ushort AllUsersChecksum { get; set; } = 1;
        public ushort UserChecksum { get; set; } = 1;
        /// <summary>Gets that are not answered.</summary>
        public Func<CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass, bool> Silent { get; set; } = _ => false;

        public string? Respond(CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass get)
        {
            if (Silent(get)) return null;
            CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass? report = get switch
            {
                UserCredentialUserCapabilitiesGet => new UserCredentialUserCapabilitiesReport(ushort.MaxValue, [UserCredentialRule.Single], 32, false, Checksums, Checksums,
                    [UserCredentialNameEncoding.ASCII], [UserCredentialUserType.General]),
                UserCredentialCredentialCapabilitiesGet => new UserCredentialCredentialCapabilitiesReport(false, false, false,
                    [new(UserCredentialType.PINCode, new(ushort.MaxValue, 4, 10, 0, false))]),
                UserCredentialAllUsersChecksumGet => new UserCredentialAllUsersChecksumReport(AllUsersChecksum),
                UserCredentialUserChecksumGet g => new UserCredentialUserChecksumReport(g.UserId, UserChecksum),
                UserCredentialUserGet g => User(g.UserId),
                UserCredentialCredentialGet g => Credential(g),
                _ => null,
            };
            return report is null ? null : CcTest.Hex(report, 1);
        }

        private UserCredentialUserReport User(ushort userId)
        {
            var id = userId == 0 ? Users.Keys.FirstOrDefault() : userId;
            return new(UserCredentialUserReportType.ResponseToGet, id == 0 ? UserCredentialModifierType.DoesNotExist : UserCredentialModifierType.ZWave, 1, id,
                UserCredentialUserType.General, true, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, "", Users.Keys.FirstOrDefault(u => u > id));
        }

        private UserCredentialCredentialReport Credential(UserCredentialCredentialGet g)
        {
            var list = Users[g.UserId];
            var index = g.CredentialSlot == 0 ? 0 : list.FindIndex(c => c.Slot == g.CredentialSlot);
            if (list.Count == 0)
                return new(UserCredentialCredentialReportType.ResponseToGet, g.UserId, UserCredentialType.None, 0, false, null, UserCredentialModifierType.DoesNotExist, 0);
            var next = index + 1 < list.Count ? list[index + 1] : default;
            return new(UserCredentialCredentialReportType.ResponseToGet, g.UserId, list[index].Type, list[index].Slot, true,
                UserCredentialCc.EncodeCredentialData(list[index].Type, list[index].Pin), UserCredentialModifierType.ZWave, 1, next.Type, next.Slot);
        }
    }

    private static (UserCredentialType, ushort, string) Pin(ushort slot, string pin) => (UserCredentialType.PINCode, slot, pin);

    private static SpecializedGroup1InterviewContext Context(Lock device) => new(CommandClasses.UserCredential, 1, device.Respond);

    private static async Task Interview(SpecializedGroup1InterviewContext ctx) =>
        Assert.True((await CcRegistry.Get(CommandClasses.UserCredential)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);

    private static async Task Refresh(SpecializedGroup1InterviewContext ctx)
    {
        ctx.Sent.Clear();
        await CcRegistry.Get(CommandClasses.UserCredential)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None);
    }

    private static int[] StoredUsers(SpecializedGroup1InterviewContext ctx) =>
        [.. ctx.Values.Where(v => v.Key.Property == "userType" && v.Value is not null).Select(v => v.Key.KeyAsInt()!.Value).Order()];

    private static int[] StoredSlots(SpecializedGroup1InterviewContext ctx) =>
        [.. ctx.Values.Where(v => v.Key.Property == "credentialOwner" && v.Value is not null).Select(v => v.Key.KeyAsInt()!.Value & 0xFFFF).Order()];

    [Fact]
    public async Task Interview_walks_users_and_credentials_up_to_id_65535()
    {
        var device = new Lock { Users = { [2] = [Pin(1, "1111"), Pin(65535, "2222")], [65535] = [Pin(7, "3333")] } };
        var ctx = Context(device);
        await Interview(ctx);
        Assert.Equal([2, 65535], StoredUsers(ctx));
        Assert.Equal([1, 7, 65535], StoredSlots(ctx));
        Assert.Equal("2222", ctx.Values[UserCredentialCc.Credential(UserCredentialType.PINCode, 65535)]);
        // The gaps between the users are not filled with null values.
        Assert.DoesNotContain(ctx.Values, v => v.Value is null);
        Assert.Equal(2, ctx.Sent.OfType<UserCredentialUserGet>().Count());
        Assert.Equal(3, ctx.Sent.OfType<UserCredentialCredentialGet>().Count());
    }

    [Fact]
    public async Task Refresh_purges_users_and_credentials_the_lock_no_longer_has()
    {
        var device = new Lock
        {
            Users = { [1] = [Pin(1, "1111"), Pin(2, "2222"), Pin(3, "3333"), Pin(4, "4444")], [2] = [Pin(5, "5555")], [3] = [Pin(6, "6666")], [4] = [Pin(7, "7777")] },
        };
        var ctx = Context(device);
        await Interview(ctx);

        device.Users.Remove(2); // in the middle; its credential moved to user 3
        device.Users.Remove(4); // the last one
        device.Users[1] = [Pin(2, "2222")];
        device.Users[3] = [Pin(5, "5555"), Pin(6, "6666")];
        await Refresh(ctx);
        Assert.Equal([1, 3], StoredUsers(ctx));
        Assert.Equal([2, 5, 6], StoredSlots(ctx));
        Assert.Equal(3, ctx.Values[UserCredentialCc.CredentialOwner(UserCredentialType.PINCode, 5)]);
        Assert.Null(ctx.Values[UserCredentialCc.Credential(UserCredentialType.PINCode, 7)]);

        device.Users.Clear();
        await Refresh(ctx);
        Assert.Empty(StoredUsers(ctx));
        Assert.Empty(StoredSlots(ctx));
    }

    [Fact]
    public async Task Unanswered_gets_keep_the_rest_and_do_not_store_the_checksums()
    {
        var device = new Lock { Checksums = true, Users = { [1] = [Pin(1, "1111"), Pin(2, "2222"), Pin(3, "3333")], [2] = [Pin(4, "4444")], [3] = [] } };
        var ctx = Context(device);
        await Interview(ctx);
        Assert.Equal(1, ctx.Values[UserCredentialCc.AllUsersChecksum()]);
        Assert.Equal(1, ctx.Values[UserCredentialCc.UserChecksum(1)]);
        await Refresh(ctx);
        Assert.IsType<UserCredentialAllUsersChecksumGet>(Assert.Single(ctx.Sent)); // unchanged

        device.AllUsersChecksum = device.UserChecksum = 2;
        device.Silent = c => c is UserCredentialCredentialGet { UserId: 1, CredentialSlot: 2 } or UserCredentialUserGet { UserId: 2 };
        await Refresh(ctx);
        Assert.Equal([1, 2, 3], StoredUsers(ctx));
        Assert.Equal([1, 2, 3, 4], StoredSlots(ctx));
        Assert.Equal(1, ctx.Values[UserCredentialCc.AllUsersChecksum()]);
        Assert.Equal(1, ctx.Values[UserCredentialCc.UserChecksum(1)]);

        device.Silent = _ => false; // the next refresh repeats the walk
        await Refresh(ctx);
        Assert.Equal(2, ctx.Values[UserCredentialCc.AllUsersChecksum()]);
        Assert.Equal(2, ctx.Values[UserCredentialCc.UserChecksum(1)]);
    }

    private static UserCredentialUserReport UserReport(UserCredentialUserReportType type, ushort userId,
        UserCredentialModifierType modifier = UserCredentialModifierType.ZWave) =>
        new(type, modifier, 1, userId, UserCredentialUserType.General, false, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, "");

    private static UserCredentialCredentialReport CredentialReport(UserCredentialCredentialReportType type, ushort userId, UserCredentialType credentialType,
        ushort slot, UserCredentialModifierType modifier = UserCredentialModifierType.ZWave) =>
        new(type, userId, credentialType, slot, false, null, modifier, 1);

    // Stores a report the way the driver does.
    private static void Receive(SpecializedGroup1InterviewContext ctx, CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass report)
    {
        foreach (var update in SpecializedGroup1InterviewContext.Persist(report, ctx.GetValue).ToList()) ctx.Values[update.Id] = update.Value;
    }

    [Fact]
    public async Task A_deleted_user_loses_its_credentials()
    {
        var device = new Lock { Checksums = true, Users = { [1] = [Pin(1, "1111")], [2] = [Pin(2, "2222")], [3] = [Pin(3, "3333")], [4] = [] } };
        var ctx = Context(device);
        await Interview(ctx);

        Receive(ctx, UserReport(UserCredentialUserReportType.UserDeleted, 1));
        Assert.Equal([2, 3, 4], StoredUsers(ctx));
        Assert.Equal([2, 3], StoredSlots(ctx));
        Assert.Null(ctx.Values[UserCredentialCc.Credential(UserCredentialType.PINCode, 1)]);
        Assert.Null(ctx.Values[UserCredentialCc.AllUsersChecksum()]);

        // A User Get for a user that does not exist is answered with modifier type "does not exist".
        Receive(ctx, UserReport(UserCredentialUserReportType.ResponseToGet, 2, UserCredentialModifierType.DoesNotExist));
        Assert.Equal([3, 4], StoredUsers(ctx));
        Assert.Equal([3], StoredSlots(ctx));
        Receive(ctx, UserReport(UserCredentialUserReportType.ResponseToGet, 9, UserCredentialModifierType.DoesNotExist));
        Assert.False(ctx.Values.ContainsKey(UserCredentialCc.UserType(9)));

        Receive(ctx, UserReport(UserCredentialUserReportType.UserDeleted, 0)); // all of them
        Assert.Empty(StoredUsers(ctx));
        Assert.Empty(StoredSlots(ctx));
        Assert.Null(ctx.Values[UserCredentialCc.UserChecksum(3)]);
    }

    [Fact]
    public async Task Wildcard_deletes_and_empty_slots_clear_the_matching_credentials()
    {
        var device = new Lock { Users = { [1] = [Pin(1, "1111"), Pin(2, "2222")], [2] = [Pin(3, "3333")], [3] = [Pin(4, "4444")] } };
        var ctx = Context(device);
        await Interview(ctx);

        Receive(ctx, CredentialReport(UserCredentialCredentialReportType.CredentialDeleted, 0, UserCredentialType.Password, 0));
        Assert.Equal([1, 2, 3, 4], StoredSlots(ctx));
        Receive(ctx, CredentialReport(UserCredentialCredentialReportType.CredentialDeleted, 1, UserCredentialType.PINCode, 0));
        Assert.Equal([3, 4], StoredSlots(ctx));

        // User 1 has no credential in slot 3, but user 2 has.
        Receive(ctx, CredentialReport(UserCredentialCredentialReportType.ResponseToGet, 1, UserCredentialType.PINCode, 3, UserCredentialModifierType.DoesNotExist));
        Assert.Equal([3, 4], StoredSlots(ctx));
        Receive(ctx, CredentialReport(UserCredentialCredentialReportType.ResponseToGet, 2, UserCredentialType.PINCode, 3, UserCredentialModifierType.DoesNotExist));
        Assert.Equal([4], StoredSlots(ctx));
        Receive(ctx, CredentialReport(UserCredentialCredentialReportType.ResponseToGet, 0, UserCredentialType.PINCode, 9, UserCredentialModifierType.DoesNotExist));
        Assert.False(ctx.Values.ContainsKey(UserCredentialCc.CredentialOwner(UserCredentialType.PINCode, 9)));

        Receive(ctx, CredentialReport(UserCredentialCredentialReportType.CredentialDeleted, 0, UserCredentialType.None, 0));
        Assert.Empty(StoredSlots(ctx));
    }
}
