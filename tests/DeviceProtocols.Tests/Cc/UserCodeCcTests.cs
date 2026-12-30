using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class UserCodeCcTests
{
    [Fact]
    public void Set_serializes_codes_and_clears()
    {
        Assert.Equal("6301050131323334", CcTest.Hex(new UserCodeSet(5, UserIdStatus.Enabled, "1234")));
        Assert.Equal("630105020102030405", CcTest.Hex(new UserCodeSet(5, UserIdStatus.Disabled, new byte[] { 1, 2, 3, 4, 5 })));
        Assert.Equal("6301050000000000", CcTest.Hex(new UserCodeSet(5, UserIdStatus.Available)));
        Assert.Equal("6301000000000000", CcTest.Hex(new UserCodeSet(0, UserIdStatus.Available)));
    }

    [Fact]
    public void Set_validates_its_arguments()
    {
        Assert.Throws<ArgumentException>(() => new UserCodeSet(-1, UserIdStatus.Available));
        Assert.Throws<ArgumentException>(() => new UserCodeSet(0, UserIdStatus.Enabled, "1234"));
        Assert.Throws<ArgumentException>(() => new UserCodeSet(1, UserIdStatus.Enabled, "123"));
        Assert.Throws<ArgumentException>(() => new UserCodeSet(1, UserIdStatus.Enabled, "12345678901"));
        Assert.Throws<ArgumentException>(() => new UserCodeSet(1, UserIdStatus.Enabled));
    }

    [Fact]
    public void Set_parses()
    {
        var set = CcTest.Parse<UserCodeSet>("6301050131323334");
        Assert.Equal(5, set.UserId);
        Assert.Equal(UserIdStatus.Enabled, set.UserIdStatus);
        Assert.Equal("31323334", Convert.ToHexString((byte[])set.UserCode));
        Assert.Equal(UserIdStatus.Available, CcTest.Parse<UserCodeSet>("63010500").UserIdStatus);
        CcTest.Parse<UnknownCommand>("630105FE31323334");
    }

    [Fact]
    public void Get_and_report()
    {
        var get = new UserCodeGet(5);
        Assert.Equal("630205", CcTest.Hex(get));
        Assert.Equal(5, CcTest.Parse<UserCodeGet>("630205").UserId);

        var report = CcTest.Parse<UserCodeReport>("63030501313233340000");
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal(5, report.UserId);
        Assert.Equal(UserIdStatus.Enabled, report.UserIdStatus);
        Assert.Equal("1234", report.UserCode);
        Assert.Equal("630305013132333400", CcTest.Hex(new UserCodeReport(5, UserIdStatus.Enabled, "12340"[..4] + "\0")));
        Assert.DoesNotContain("1234", report.ToString());
        Assert.Contains("****", report.ToString());

        var values = report.GetValues().ToDictionary(v => v.Id);
        Assert.Equal(1, values[UserCodeCc.UserIdStatusValue(5)].Value);
        Assert.Null(values[UserCodeCc.UserIdStatusValue(5)].Metadata);
        Assert.Equal("1234", values[UserCodeCc.UserCode(5)].Value);
        Assert.Equal(ValueKind.String, values[UserCodeCc.UserCode(5)].Metadata!.Kind);
        Assert.Equal("User Code (5)", values[UserCodeCc.UserCode(5)].Metadata!.Label);
        Assert.Equal("5", UserCodeCc.UserCode(5).PropertyKey);
    }

    [Fact]
    public void Report_code_decoding()
    {
        Assert.Equal(" 1234", CcTest.Parse<UserCodeReport>("630305012031323334").UserCode);
        Assert.Equal("1234", CcTest.Parse<UserCodeReport>("630305010931323334").UserCode);
        var binary = CcTest.Parse<UserCodeReport>("63030501010203FF");
        Assert.Equal(new byte[] { 1, 2, 3, 0xFF }, binary.UserCode);
        Assert.Equal(ValueKind.Buffer, binary.GetValues().Single(v => v.Id.Property == "userCode").Metadata!.Kind);

        var empty = CcTest.Parse<UserCodeReport>("63030500");
        Assert.Equal(UserIdStatus.Available, empty.UserIdStatus);
        Assert.Equal("", empty.UserCode);
        CcTest.Parse<UnknownCommand>("6303050131");
        CcTest.Parse<UnknownCommand>("630305");
    }

    [Fact]
    public void Report_with_status_not_available_clears_the_values()
    {
        var report = CcTest.Parse<UserCodeReport>("630305FE");
        var values = CcTest.Values(report);
        Assert.Null(values[UserCodeCc.UserIdStatusValue(5)]);
        Assert.Null(values[UserCodeCc.UserCode(5)]);
    }

    [Fact]
    public void Users_number()
    {
        Assert.Equal("6304", CcTest.Hex(new UserCodeUsersNumberGet()));
        Assert.Equal(20, CcTest.Parse<UserCodeUsersNumberReport>("630514").SupportedUsers);
        var v2 = CcTest.Parse<UserCodeUsersNumberReport>("6305FF0190");
        Assert.Equal(400, v2.SupportedUsers);
        Assert.Equal("6305FF0190", CcTest.Hex(v2));
        Assert.Equal("6305140014", CcTest.Hex(new UserCodeUsersNumberReport(20)));
        Assert.Equal(400, CcTest.Values(v2)[UserCodeCc.SupportedUsers()]);
    }

    [Fact]
    public void Capabilities()
    {
        Assert.Equal("6306", CcTest.Hex(new UserCodeCapabilitiesGet()));
        const string hex = "6307" + "8107" + "C103" + "08000000000000FF03";
        var caps = CcTest.Parse<UserCodeCapabilitiesReport>(hex);
        Assert.True(caps.SupportsAdminCode);
        Assert.False(caps.SupportsAdminCodeDeactivation);
        Assert.True(caps.SupportsUserCodeChecksum);
        Assert.True(caps.SupportsMultipleUserCodeReport);
        Assert.False(caps.SupportsMultipleUserCodeSet);
        Assert.Equal([UserIdStatus.Available, UserIdStatus.Enabled, UserIdStatus.Disabled], caps.SupportedUserIdStatuses);
        Assert.Equal([KeypadMode.Normal, KeypadMode.Vacation], caps.SupportedKeypadModes);
        Assert.Equal("0123456789", caps.SupportedAsciiChars);
        Assert.Equal(hex, CcTest.Hex(caps));

        var values = CcTest.Values(caps);
        Assert.Equal(true, values[UserCodeCc.SupportsAdminCode()]);
        Assert.Equal("0123456789", values[UserCodeCc.SupportedAsciiChars()]);
        Assert.Equal(new[] { 0, 1 }, values[UserCodeCc.SupportedKeypadModes()]);
        CcTest.Parse<UnknownCommand>("63078107C1");
    }

    [Fact]
    public void Keypad_mode()
    {
        Assert.Equal("630801", CcTest.Hex(new UserCodeKeypadModeSet(KeypadMode.Vacation)));
        Assert.Equal(KeypadMode.Privacy, CcTest.Parse<UserCodeKeypadModeSet>("630802").KeypadMode);
        Assert.Equal("6309", CcTest.Hex(new UserCodeKeypadModeGet()));
        var report = CcTest.Parse<UserCodeKeypadModeReport>("630A03");
        Assert.Equal(KeypadMode.LockedOut, report.KeypadMode);
        Assert.Equal(3, CcTest.Values(report)[UserCodeCc.KeypadModeValue()]);
    }

    [Fact]
    public void Admin_code()
    {
        var set = new UserCodeAdminCodeSet("1234");
        Assert.Equal("630E0431323334", CcTest.Hex(set));
        Assert.Equal("630E00", CcTest.Hex(new UserCodeAdminCodeSet("")));
        Assert.Equal("1234", CcTest.Parse<UserCodeAdminCodeSet>("630E0431323334").AdminCode);
        Assert.DoesNotContain("1234", set.ToString());
        Assert.Equal("630F", CcTest.Hex(new UserCodeAdminCodeGet()));

        var report = CcTest.Parse<UserCodeAdminCodeReport>("6310F431323334");
        Assert.Equal("1234", report.AdminCode);
        Assert.DoesNotContain("1234", report.ToString());
        var value = Assert.Single(report.GetValues());
        Assert.Equal(UserCodeCc.AdminCode(), value.Id);
        Assert.Equal("Admin Code", value.Metadata!.Label);
        CcTest.Parse<UnknownCommand>("6310043132");
    }

    [Fact]
    public void Checksum()
    {
        Assert.Equal("6311", CcTest.Hex(new UserCodeUserCodeChecksumGet()));
        var report = CcTest.Parse<UserCodeUserCodeChecksumReport>("6312ABCD");
        Assert.Equal(0xABCD, report.UserCodeChecksum);
        Assert.Equal("6312ABCD", CcTest.Hex(report));
        Assert.Equal(0xABCD, CcTest.Values(report)[UserCodeCc.UserCodeChecksum()]);
    }

    [Fact]
    public void Extended_set_and_get()
    {
        var set = new UserCodeExtendedUserCodeSet([new UserCodeEntry(1, UserIdStatus.Enabled, "1234"), new UserCodeEntry(300, UserIdStatus.Available)]);
        const string hex = "630B02" + "0001010431323334" + "012C0000";
        Assert.Equal(hex, CcTest.Hex(set));
        Assert.DoesNotContain("1234", set.ToString());
        var parsed = CcTest.Parse<UserCodeExtendedUserCodeSet>(hex);
        Assert.Equal("1234", parsed.UserCodes[0].UserCode);
        Assert.Null(parsed.UserCodes[1].UserCode);
        Assert.Equal(300, parsed.UserCodes[1].UserId);

        var get = new UserCodeExtendedUserCodeGet(300, reportMore: true);
        Assert.Equal("630C012C01", CcTest.Hex(get));
        var parsedGet = CcTest.Parse<UserCodeExtendedUserCodeGet>("630C012C01");
        Assert.Equal(300, parsedGet.UserId);
        Assert.True(parsedGet.ReportMore);
    }

    [Fact]
    public void Extended_report()
    {
        const string hex = "630D02" + "0001010431323334" + "0002020435363738" + "0003";
        var report = CcTest.Parse<UserCodeExtendedUserCodeReport>(hex);
        Assert.Equal(2, report.UserCodes.Count);
        Assert.Equal("5678", report.UserCodes[1].UserCode);
        Assert.Equal(UserIdStatus.Disabled, report.UserCodes[1].UserIdStatus);
        Assert.Equal(3, report.NextUserId);
        Assert.Equal(hex, CcTest.Hex(report));
        Assert.True(new UserCodeExtendedUserCodeGet(1, true).IsExpectedReport(report));
        Assert.DoesNotContain("5678", report.ToString());

        var values = CcTest.Values(report);
        Assert.Equal("1234", values[UserCodeCc.UserCode(1)]);
        Assert.Equal(2, values[UserCodeCc.UserIdStatusValue(2)]);
        CcTest.Parse<UnknownCommand>("630D0100010104313233340003"[..20]);
    }

    [Fact]
    public void Set_value_hook_without_stored_values()
    {
        var def = CcRegistry.Get(CommandClasses.UserCode)!;
        Assert.Equal(2, def.ImplementedVersion);
        Assert.Equal(KeypadMode.Privacy, Assert.IsType<UserCodeKeypadModeSet>(def.SetValue!(UserCodeCc.KeypadModeValue(), 2, ValueSetOptions.None)).KeypadMode);
        Assert.Equal("4321", Assert.IsType<UserCodeAdminCodeSet>(def.SetValue(UserCodeCc.Value("masterCode"), "4321", ValueSetOptions.None)).AdminCode);
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.AdminCode(), 1234, ValueSetOptions.None));

        var clear = Assert.IsType<UserCodeSet>(def.SetValue(UserCodeCc.UserIdStatusValue(3), 0, ValueSetOptions.None));
        Assert.Equal(UserIdStatus.Available, clear.UserIdStatus);
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.UserIdStatusValue(3), 2, ValueSetOptions.None));

        var set = Assert.IsType<UserCodeSet>(def.SetValue(UserCodeCc.UserCode(3), "2468", ValueSetOptions.None));
        Assert.Equal(UserIdStatus.Enabled, set.UserIdStatus);
        Assert.Equal("2468", set.UserCode);
        var extended = Assert.IsType<UserCodeExtendedUserCodeSet>(def.SetValue(UserCodeCc.UserCode(300), "2468", ValueSetOptions.None));
        Assert.Equal(300, extended.UserCodes.Single().UserId);
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.UserCode(3), 2468, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.Value("userCode"), "2468", ValueSetOptions.None));
        Assert.Null(def.SetValue(UserCodeCc.SupportedUsers(), 1, ValueSetOptions.None));
    }

    [Fact]
    public void Set_value_command_with_stored_values()
    {
        var stored = new Dictionary<ValueId, object?>
        {
            [UserCodeCc.SupportedUsers()] = 10,
            [UserCodeCc.SupportedAsciiChars()] = "0123456789",
            [UserCodeCc.SupportedUserIdStatuses()] = new List<UserIdStatus> { UserIdStatus.Available, UserIdStatus.Enabled, UserIdStatus.Disabled },
            [UserCodeCc.SupportedKeypadModes()] = new List<KeypadMode> { KeypadMode.Normal },
            [UserCodeCc.UserIdStatusValue(3)] = (int)UserIdStatus.Disabled,
            [UserCodeCc.UserCode(4)] = "1357",
        };
        object? Get(ValueId id) => stored.GetValueOrDefault(id);

        // Version 2 uses Extended User Code Set and keeps the stored status.
        var set = Assert.IsType<UserCodeExtendedUserCodeSet>(UserCodeCc.CreateSetValueCommand(UserCodeCc.UserCode(3), "2468", Get, 2));
        Assert.Equal(UserIdStatus.Disabled, set.UserCodes.Single().UserIdStatus);
        Assert.Throws<ArgumentException>(() => UserCodeCc.CreateSetValueCommand(UserCodeCc.UserCode(3), "24AB", Get, 2));
        Assert.Throws<ArgumentException>(() => UserCodeCc.CreateSetValueCommand(UserCodeCc.UserCode(11), "2468", Get, 2));
        Assert.Throws<ArgumentException>(() => UserCodeCc.CreateSetValueCommand(UserCodeCc.UserIdStatusValue(4), (int)UserIdStatus.Messaging, Get, 2));

        // A status change resends the stored code.
        var status = Assert.IsType<UserCodeSet>(UserCodeCc.CreateSetValueCommand(UserCodeCc.UserIdStatusValue(4), 2, Get, 1));
        Assert.Equal("1357", status.UserCode);
        Assert.Equal(UserIdStatus.Disabled, status.UserIdStatus);
        Assert.Throws<ArgumentException>(() => UserCodeCc.CreateSetValueCommand(UserCodeCc.UserCode(11), "2468", Get, 1));

        Assert.Throws<ArgumentException>(() => UserCodeCc.CreateSetValueCommand(UserCodeCc.KeypadModeValue(), 1, Get, 2));
        Assert.Throws<ArgumentException>(() => UserCodeCc.CreateSetValueCommand(UserCodeCc.AdminCode(), "12", Get, 2));
        Assert.Throws<ArgumentException>(() => UserCodeCc.CreateSetValueCommand(UserCodeCc.AdminCode(), "", Get, 2));
        Assert.IsType<UserCodeAdminCodeSet>(UserCodeCc.CreateSetValueCommand(UserCodeCc.AdminCode(), "9999", Get, 2));
    }

    [Fact]
    public void Poll_value_hook()
    {
        var def = CcRegistry.Get(CommandClasses.UserCode)!;
        Assert.IsType<UserCodeKeypadModeGet>(def.PollValue!(UserCodeCc.KeypadModeValue()));
        Assert.IsType<UserCodeAdminCodeGet>(def.PollValue(UserCodeCc.AdminCode()));
        Assert.Equal(7, Assert.IsType<UserCodeGet>(def.PollValue(UserCodeCc.UserCode(7))).UserId);
        Assert.Equal(700, Assert.IsType<UserCodeExtendedUserCodeGet>(def.PollValue(UserCodeCc.UserIdStatusValue(700))).UserId);
        Assert.Throws<ArgumentException>(() => def.PollValue(UserCodeCc.Value("userCode")));
        Assert.Null(def.PollValue(UserCodeCc.SupportedUsers()));
    }

    private static Task Interview(SpecializedGroup1InterviewContext ctx) =>
        CcRegistry.Get(CommandClasses.UserCode)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None);

    [Fact]
    public async Task V1_initial_interview_leaves_the_codes_and_clears_them_only_when_asked()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.UserCode, 1, cc => cc is UserCodeUsersNumberGet ? "630503" : null);
        await Interview(ctx);
        Assert.Equal(3, ctx.Values[UserCodeCc.SupportedUsers()]);
        Assert.Equal("User ID status (2)", ctx.Metadata[UserCodeCc.UserIdStatusValue(2)].Label);
        Assert.Equal(3, ctx.Metadata[UserCodeCc.UserIdStatusValue(2)].States!.Count);
        Assert.DoesNotContain(ctx.Sent, c => c is UserCodeSet or UserCodeGet); // CL.DeviceProtocols default: codes stay on the device

        // zwave-js behaviour, when a device file asks for it.
        ctx = new SpecializedGroup1InterviewContext(CommandClasses.UserCode, 1, cc => cc is UserCodeUsersNumberGet ? "630503" : null)
        {
            Device = new Overrides(UserCodeAction.Clear),
        };
        await Interview(ctx);
        var clear = Assert.IsType<UserCodeSet>(ctx.Sent.Last());
        Assert.Equal(0, clear.UserId);
        Assert.Equal(UserIdStatus.Available, clear.UserIdStatus);
        Assert.DoesNotContain(ctx.Sent, c => c is UserCodeGet);
    }

    [Fact]
    public async Task V1_refresh_queries_every_code()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.UserCode, 1,
            cc => cc is UserCodeGet g ? $"6303{g.UserId:X2}0131323334" : null);
        ctx.Values[UserCodeCc.SupportedUsers()] = 3;
        await CcRegistry.Get(CommandClasses.UserCode)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None);
        Assert.Equal([1, 2, 3], ctx.Sent.OfType<UserCodeGet>().Select(g => (int)g.UserId));
        Assert.Equal("1234", ctx.Values[UserCodeCc.UserCode(3)]);
        Assert.DoesNotContain(ctx.Logs, l => l.Contains("1234", StringComparison.Ordinal));
    }

    [Fact]
    public async Task V2_interview_uses_multiple_reports_when_querying_all_codes()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.UserCode, 2, cc => cc switch
        {
            UserCodeCapabilitiesGet => "6307" + "011F" + "4103" + "08000000000000FF03",
            UserCodeUsersNumberGet => "6305FF0004",
            UserCodeExtendedUserCodeGet { UserId: 1 } => "630D02" + "0001010431323334" + "0002020435363738" + "0004",
            UserCodeExtendedUserCodeGet { UserId: 4 } => "630D01" + "0004010439393939" + "0000",
            UserCodeKeypadModeGet => "630A01",
            _ => null,
        });
        // A node that was interviewed before is "bootstrapped": codes are queried, not cleared.
        ctx.Values[UserCodeCc.SupportedUsers()] = 4;
        await Interview(ctx);
        Assert.Equal([1, 4], ctx.Sent.OfType<UserCodeExtendedUserCodeGet>().Select(g => g.UserId));
        Assert.Contains(ctx.Sent, c => c is UserCodeKeypadModeGet);
        Assert.DoesNotContain(ctx.Sent, c => c is UserCodeAdminCodeGet or UserCodeExtendedUserCodeSet);
        Assert.Equal("9999", ctx.Values[UserCodeCc.UserCode(4)]);
        Assert.Equal(5, ctx.Metadata[UserCodeCc.UserIdStatusValue(1)].States!.Count);
        Assert.Equal(2, ctx.Metadata[UserCodeCc.KeypadModeValue()].States!.Count);
    }

    [Fact]
    public async Task V2_initial_interview_clears_when_asked_unless_query_all_is_set()
    {
        static SpecializedGroup1InterviewContext Create() => new(CommandClasses.UserCode, 2, cc => cc switch
        {
            UserCodeCapabilitiesGet => "6307" + "8107" + "80" + "00",
            UserCodeUsersNumberGet => "630502",
            UserCodeAdminCodeGet => "63100431323334",
            UserCodeUserCodeChecksumGet => "63121234",
            UserCodeGet g => $"6303{g.UserId:X2}00",
            _ => null,
        });

        var ctx = Create();
        await Interview(ctx);
        Assert.DoesNotContain(ctx.Sent, c => c is UserCodeExtendedUserCodeSet); // default: left alone

        ctx = Create();
        ctx.Device = new Overrides(UserCodeAction.Clear);
        await Interview(ctx);
        var clear = Assert.IsType<UserCodeExtendedUserCodeSet>(ctx.Sent.Last());
        Assert.Equal(0, clear.UserCodes.Single().UserId);
        Assert.Contains(ctx.Sent, c => c is UserCodeAdminCodeGet);
        Assert.Equal("1234", ctx.Values[UserCodeCc.AdminCode()]);

        UserCodeCc.QueryAllUserCodes = true;
        try
        {
            ctx = Create();
            await Interview(ctx);
            Assert.DoesNotContain(ctx.Sent, c => c is UserCodeExtendedUserCodeSet);
            Assert.Equal([1, 2], ctx.Sent.OfType<UserCodeGet>().Select(g => (int)g.UserId));
        }
        finally
        {
            UserCodeCc.QueryAllUserCodes = false;
        }
    }

    private sealed class Overrides(UserCodeAction action) : IDeviceInterviewOverrides
    {
        public UserCodeAction? UserCodes => action;
    }

    [Fact]
    public async Task V2_refresh_skips_the_codes_when_the_checksum_is_unchanged()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.UserCode, 2, cc => cc switch
        {
            UserCodeUserCodeChecksumGet => "63121234",
            _ => null,
        });
        ctx.Values[UserCodeCc.SupportedUsers()] = 2;
        ctx.Values[UserCodeCc.SupportsUserCodeChecksum()] = true;
        ctx.Values[UserCodeCc.UserCodeChecksum()] = 0x1234;
        ctx.Values[UserCodeCc.UserIdStatusValue(2)] = 1;
        await CcRegistry.Get(CommandClasses.UserCode)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None);
        Assert.Single(ctx.Sent);

        // The checksum is stored, but no code was ever read.
        ctx.Sent.Clear();
        ctx.Values.Remove(UserCodeCc.UserIdStatusValue(2));
        await CcRegistry.Get(CommandClasses.UserCode)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None);
        Assert.Equal(2, ctx.Sent.OfType<UserCodeGet>().Count());
    }

    [Fact]
    public async Task Interview_is_skipped_when_user_credential_manages_the_users()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.UserCode, 2, _ => null);
        ctx.SupportedCcs.Add(CommandClasses.UserCredential);
        ctx.Values[new ValueId(CommandClasses.UserCredential, 0, "supportedUsers")] = 5;
        await Interview(ctx);
        Assert.Empty(ctx.Sent);
        Assert.Contains(CommandClasses.UserCredential, CcRegistry.Get(CommandClasses.UserCode)!.Interviewer!.DependsOn);
    }

    [Fact]
    public void Log_strings_mask_codes()
    {
        Assert.Equal("(empty)", UserCodes.ToLogString(""));
        Assert.Equal("****", UserCodes.ToLogString("1234"));
        Assert.Equal("***", UserCodes.ToLogString(new byte[] { 1, 2, 3 }));
        Assert.Equal("#3: **** (status: Enabled)", new UserCodeEntry(3, UserIdStatus.Enabled, "1234").ToString());
    }

    [Fact]
    public async Task V2_codes_left_alone_by_the_first_interview_are_read_by_a_refresh()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.UserCode, 2, cc => cc switch
        {
            UserCodeCapabilitiesGet => "6307" + "0107" + "8103" + "00",
            UserCodeUsersNumberGet => "630502",
            UserCodeUserCodeChecksumGet => "63121234",
            UserCodeKeypadModeGet => "630A01",
            UserCodeGet g => $"6303{g.UserId:X2}0131323334",
            _ => null,
        });
        await Interview(ctx);
        Assert.DoesNotContain(ctx.Sent, c => c is UserCodeUserCodeChecksumGet or UserCodeGet);
        Assert.False(ctx.Values.ContainsKey(UserCodeCc.UserCodeChecksum()));
        Assert.Contains(ctx.Sent, c => c is UserCodeKeypadModeGet);

        await CcRegistry.Get(CommandClasses.UserCode)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None);
        Assert.Equal("1234", ctx.Values[UserCodeCc.UserCode(2)]);
        Assert.Equal(0x1234, ctx.Values[UserCodeCc.UserCodeChecksum()]);
        Assert.Equal([0L, 1L, 2L], ctx.Metadata[UserCodeCc.UserIdStatusValue(2)].States!.Keys.Order());
    }

    [Fact]
    public void Set_value_hook_uses_the_stored_values()
    {
        var def = CcRegistry.Get(CommandClasses.UserCode)!;
        var stored = new Dictionary<ValueId, object?>
        {
            [UserCodeCc.SupportedUsers()] = 10,
            [UserCodeCc.UserCode(4)] = "1357",
            [UserCodeCc.UserIdStatusValue(4)] = 1,
        };
        var options = new ValueSetOptions { StoredValues = stored };

        // Version 1: a status change resends the stored code.
        Assert.Equal("6301040231333537", CcTest.Hex(def.SetValue!(UserCodeCc.UserIdStatusValue(4), 2, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.UserCode(11), "2468", options));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.UserIdStatusValue(4), 256, options)); // would wrap to "clear"
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.UserIdStatusValue(4), 0xFE, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.KeypadModeValue(), 1, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.AdminCode(), "1234", options));

        // Version 2 (capabilities stored): Extended User Code Set, checked against the capabilities.
        foreach (var update in CcTest.Parse<UserCodeCapabilitiesReport>("6307" + "8107" + "0103" + "00", 2).GetValues())
            stored[update.Id] = update.Value;
        stored[UserCodeCc.SupportedAsciiChars()] = "0123456789";
        Assert.Equal("630B0100040204" + "31333537", CcTest.Hex(def.SetValue(UserCodeCc.UserIdStatusValue(4), 2, options)!));
        Assert.Equal("630B0100040000", CcTest.Hex(def.SetValue(UserCodeCc.UserIdStatusValue(4), 0, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.UserCode(4), "12AB", options));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.UserIdStatusValue(4), 4, options)); // passage mode not supported
        Assert.IsType<UserCodeKeypadModeSet>(def.SetValue(UserCodeCc.KeypadModeValue(), 1, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.KeypadModeValue(), 2, options));
        Assert.IsType<UserCodeAdminCodeSet>(def.SetValue(UserCodeCc.AdminCode(), "1234", options));
        Assert.Throws<ArgumentException>(() => def.SetValue(UserCodeCc.AdminCode(), "", options)); // no deactivation
    }

    [Fact]
    public void Report_values_with_stored_values()
    {
        var stored = new Dictionary<ValueId, object?>();
        List<ValueUpdate> Persist(CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass report) => [.. SpecializedGroup1InterviewContext.Persist(report, id => stored.GetValueOrDefault(id))];

        var v1 = Persist(CcTest.Parse<UserCodeReport>("6303050131323334", 1));
        Assert.Equal(3, v1[0].Metadata!.States!.Count);
        var v2 = Persist(CcTest.Parse<UserCodeReport>("6303050131323334", 2));
        Assert.Equal(5, v2[0].Metadata!.States!.Count);
        stored[UserCodeCc.SupportedUserIdStatuses()] = new[] { 0, 1 };
        Assert.Equal(2, Persist(CcTest.Parse<UserCodeReport>("6303050131323334", 2))[0].Metadata!.States!.Count);

        // A user ID the node does not support: nothing to store, and only stored values are cleared.
        var unsupported = CcTest.Parse<UserCodeReport>("630305FE", 2);
        Assert.Empty(Persist(unsupported));
        stored[UserCodeCc.UserIdStatusValue(5)] = 1;
        Assert.Equal(new ValueUpdate(UserCodeCc.UserIdStatusValue(5), null), Assert.Single(Persist(unsupported)));

        var mode = CcTest.Parse<UserCodeKeypadModeReport>("630A01", 2);
        Assert.Equal([1L], Assert.Single(Persist(mode)).Metadata!.States!.Keys);
        stored[UserCodeCc.SupportedKeypadModes()] = new[] { 0, 1, 3 };
        Assert.Equal([0L, 1L, 3L], Assert.Single(Persist(mode)).Metadata!.States!.Keys);
    }
}
