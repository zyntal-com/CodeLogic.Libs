using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.AccessControl;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using DeviceProtocols.Tests.Mocks;
using Change = CL.DeviceProtocols.Protocols.ZWave.AccessControl.AccessControlChange;

namespace DeviceProtocols.Tests;

/// <summary>The unified access control API on User Code CC (zwave-js <c>accessControl.UserCode.test.ts</c> and beyond).</summary>
public class AccessControlUserCodeTests
{
    private const UserCredentialType Pin = UserCredentialType.PINCode;

    private static async Task<(AccessControlRig Rig, MockUserCodeLock Lock, AccessControlApi Api)> StartAsync(byte version = 2, bool supervision = false,
        Action<MockUserCodeLock>? setup = null, bool lookup = false)
    {
        var rig = await AccessControlRig.StartAsync(lookup);
        var mock = new MockUserCodeLock(rig.Mock);
        setup?.Invoke(mock);
        return (rig, mock, await rig.UseAsync(CommandClasses.UserCode, version, supervision));
    }

    private static void Store(AccessControlRig rig, int userId, UserIdStatus? status, object? code)
    {
        if (status is not null) rig.Node.SetValue(UserCodeCc.UserIdStatusValue(userId), (int)status);
        if (code is not null) rig.Node.SetValue(UserCodeCc.UserCode(userId), code);
    }

    private static void AssertCleared(AccessControlRig rig, int userId)
    {
        Assert.Equal((int)UserIdStatus.Available, rig.Node.GetValue(UserCodeCc.UserIdStatusValue(userId)));
        Assert.Equal("", rig.Node.GetValue(UserCodeCc.UserCode(userId)));
    }

    // ── Capabilities ────────────────────────────────────────────────────────

    [Fact]
    public async Task Capabilities_are_translated()
    {
        var (rig, _, api) = await StartAsync(setup: l =>
        {
            l.AdminCodeSupported = l.AdminCodeDeactivation = true;
            l.Statuses.Add(UserIdStatus.Messaging);
        });
        await using var _r = rig;
        Assert.False(api.UsesUserCredentialCc);
        var users = api.GetUserCapabilitiesCached();
        Assert.Equal(10, users.MaxUsers);
        Assert.Equal([UserCredentialUserType.General, UserCredentialUserType.NonAccess], users.SupportedUserTypes);
        Assert.Null(users.MaxUserNameLength);
        Assert.Equal([UserCredentialRule.Single], users.SupportedCredentialRules);
        Assert.False(users.SupportsUsersWithoutCredentials);

        var credentials = api.GetCredentialCapabilitiesCached();
        Assert.True(credentials.SupportsAdminCode);
        Assert.True(credentials.SupportsAdminCodeDeactivation);
        Assert.False(credentials.SupportsCredentialAssignment);
        Assert.Equal(new UserCredentialCapability(10, 4, 10, 0, false), Assert.Single(credentials.SupportedCredentialTypes, t => t.Key == Pin).Value);
    }

    [Fact]
    public async Task Without_messaging_there_are_only_general_users_and_letters_make_the_codes_passwords()
    {
        var (rig, _, api) = await StartAsync(setup: l => l.AsciiChars = "0123456789AB");
        await using var _r = rig;
        Assert.Equal([UserCredentialUserType.General], api.GetUserCapabilitiesCached().SupportedUserTypes);
        Assert.Equal([UserCredentialType.Password], api.GetCredentialCapabilitiesCached().SupportedCredentialTypes.Keys);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetCredentialAsync(1, Pin, 1, "1234")).Error!.Code);
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(1, UserCredentialType.Password, 1, "12AB")).ValueOrThrow());
    }

    [Fact]
    public async Task Nodes_without_users_have_no_access_control()
    {
        await using var rig = await AccessControlRig.StartAsync();
        Assert.Equal(DeviceProtocolsErrors.Invalid, rig.Driver.GetAccessControl(77).Error!.Code);
        Assert.False(rig.Driver.Nodes.ContainsKey(77));
        rig.Driver.GetOrAddNode(2).SetCc(CommandClasses.DoorLock, new CcSupport(true));
        Assert.Equal(DeviceProtocolsErrors.NotSupported, rig.Driver.GetAccessControl(2).Error!.Code);
        rig.Node.SetCc(CommandClasses.UserCode, new CcSupport(true), 1);
        Assert.True(rig.Driver.GetAccessControl(2).IsFailure);
        Assert.Equal(1, rig.Driver.GetAccessControl(2, 1).ValueOrThrow().Endpoint);
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Stored_statuses_are_mapped_to_users_and_credentials()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Store(rig, 1, UserIdStatus.Enabled, "1234");
        Store(rig, 2, UserIdStatus.Disabled, "5678");
        Store(rig, 3, UserIdStatus.Messaging, "9999");
        Store(rig, 5, UserIdStatus.PassageMode, "7777");
        Store(rig, 6, UserIdStatus.Available, "");

        Assert.Equal(new UserData(1, true, UserCredentialUserType.General), api.GetUserCached(1));
        Assert.Equal(new UserData(2, false, UserCredentialUserType.General), api.GetUserCached(2));
        Assert.Equal(new UserData(3, true, UserCredentialUserType.NonAccess), api.GetUserCached(3));
        Assert.Null(api.GetUserCached(4));
        Assert.Null(api.GetUserCached(5));
        Assert.Null(api.GetUserCached(6));
        Assert.Equal([1, 2, 3], api.GetUsersCached().Select(u => u.UserId));

        Assert.Equal([new CredentialData(1, Pin, 1, "1234")], api.GetCredentialsForUserCached(1));
        Assert.Equal(new CredentialData(2, Pin, 2, "5678"), api.GetCredentialCached(Pin, 2));
        Assert.Equal([1, 2, 3, 5], api.GetAllCredentialsCached().Select(c => c.Slot));
        Assert.Equal(4, api.GetCredentialsByTypeCached(Pin).Count);
        Assert.Empty(api.GetCredentialsByTypeCached(UserCredentialType.Password));
        Assert.Empty(api.GetCredentialsForUserCached(1, UserCredentialType.Password));
        Assert.Empty(api.GetCredentialsForUserCached(4));
        Assert.Null(api.GetCredentialCached(Pin, 99));
        Assert.Empty(rig.Mock.Received);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Users_and_credentials_are_read_one_by_one_or_in_bulk(bool bulk)
    {
        var (rig, _, api) = await StartAsync(setup: l =>
        {
            l.BulkReports = bulk;
            l.Codes[1] = (UserIdStatus.Enabled, "1111");
            l.Codes[4] = (UserIdStatus.Disabled, "4444");
            l.Codes[9] = (UserIdStatus.Enabled, "9999");
        });
        await using var _r = rig;
        Assert.Equal([1, 4, 9], (await api.GetUsersAsync()).ValueOrThrow().Select(u => u.UserId));
        Assert.Equal(["1111", "4444", "9999"], (await api.GetAllCredentialsAsync()).ValueOrThrow().Select(c => c.Data!.Text));
        Assert.Equal(3, (await api.GetCredentialsByTypeAsync(Pin)).ValueOrThrow().Count);
        Assert.Equal(!bulk, rig.Got<UserCodeGet>().Count > 0);
        Assert.Equal(3, api.GetUsersCached().Count);

        Assert.False((await api.GetUserAsync(4)).ValueOrThrow()!.Active);
        Assert.Null((await api.GetUserAsync(5)).ValueOrThrow());
        Assert.Equal("9999", (await api.GetCredentialAsync(Pin, 9)).ValueOrThrow()!.Data!.Text);
        Assert.Null((await api.GetCredentialAsync(Pin, 8)).ValueOrThrow());
        Assert.Single((await api.GetCredentialsForUserAsync(1)).ValueOrThrow());
        Assert.Empty((await api.GetCredentialsForUserAsync(1, UserCredentialType.Password)).ValueOrThrow());
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.GetCredentialAsync(Pin, 11)).Error!.Code);
        Assert.Empty(rig.Changes); // reading is not changing
    }

    [Fact]
    public async Task A_code_removed_at_the_keypad_is_forgotten_at_the_next_bulk_read()
    {
        var (rig, mock, api) = await StartAsync(setup: l =>
        {
            l.BulkReports = true;
            l.Codes[1] = (UserIdStatus.Enabled, "1111");
            l.Codes[4] = (UserIdStatus.Enabled, "4444");
        });
        await using var _r = rig;
        Assert.Equal([1, 4], (await api.GetUsersAsync()).ValueOrThrow().Select(u => u.UserId));
        mock.Codes.Remove(4); // without a report
        Assert.Equal([1], (await api.GetUsersAsync()).ValueOrThrow().Select(u => u.UserId));
        Assert.Equal([1], api.GetUsersCached().Select(u => u.UserId));
        Assert.Null(api.GetCredentialCached(Pin, 4));
    }

    [Fact]
    public async Task Slots_without_an_answer_are_left_out_and_a_silent_lock_is_an_error()
    {
        var (rig, mock, api) = await StartAsync(setup: l =>
        {
            l.MaxUsers = 3;
            foreach (var id in new[] { 1, 2, 3 }) l.Codes[id] = (UserIdStatus.Enabled, "123" + id);
            l.Override = c => c is UserCodeGet { UserId: 2 } ? [] : null;
        });
        await using var _r = rig;
        Assert.Equal([1, 3], (await api.GetUsersAsync()).ValueOrThrow().Select(u => u.UserId));
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await api.GetUserAsync(2)).Error!.Code);
        mock.Override = c => c is UserCodeGet ? [] : null;
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await api.GetUsersAsync()).Error!.Code);
        rig.Mock.Acks = false;
        Assert.Equal(DeviceProtocolsErrors.Unreachable, (await api.GetUserAsync(1)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Unreachable, (await api.SetCredentialAsync(1, Pin, 1, "1234")).Error!.Code);
    }

    [Fact]
    public async Task Users_above_255_use_the_extended_commands()
    {
        var (rig, mock, api) = await StartAsync(setup: l => l.MaxUsers = 300);
        await using var _r = rig;
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(300, Pin, 300, "1234")).ValueOrThrow());
        Assert.Equal((UserIdStatus.Enabled, (object)"1234"), mock.Codes[300]);
        Assert.Equal(300, Assert.Single(rig.Got<UserCodeExtendedUserCodeGet>()).UserId);
        Assert.Equal("1234", api.GetCredentialCached(Pin, 300)!.Data!.Text);
    }

    // ── Setting ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Setting_a_credential_adds_or_modifies_it_and_is_verified(byte version)
    {
        var (rig, mock, api) = await StartAsync(version);
        await using var _r = rig;
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(2, Pin, 99, "1234")).ValueOrThrow()); // the slot is the user
        Assert.Equal([new Change.CredentialAdded(new CredentialData(2, Pin, 2, "1234"))], rig.Changes);
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(2, Pin, 2, "5678")).ValueOrThrow());
        Assert.Equal(new Change.CredentialModified(new CredentialData(2, Pin, 2, "5678")), rig.Changes[1]);
        Assert.Equal((UserIdStatus.Enabled, (object)"5678"), mock.Codes[2]);
        Assert.Equal(version == 1 ? 2 : 0, rig.Got<UserCodeSet>().Count);
        Assert.Equal(version == 1 ? 0 : 2, rig.Got<UserCodeExtendedUserCodeSet>().Count);
        Assert.Equal(2, rig.Got<UserCodeGet>().Count);
        Assert.Equal("5678", api.GetCredentialCached(Pin, 2)!.Data!.Text);
    }

    [Fact]
    public async Task Setting_a_credential_keeps_the_status_of_the_user()
    {
        var (rig, mock, api) = await StartAsync(setup: l => l.Codes[2] = (UserIdStatus.Disabled, "1234"));
        await using var _r = rig;
        (await api.GetUserAsync(2)).ThrowIfFailure();
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(2, Pin, 2, "5678")).ValueOrThrow());
        Assert.Equal((UserIdStatus.Disabled, (object)"5678"), mock.Codes[2]);
    }

    [Fact]
    public async Task Binary_codes_are_verified_by_their_bytes()
    {
        var (rig, _, api) = await StartAsync(version: 1);
        await using var _r = rig;
        byte[] tag = [0x04, 0xA1, 0xB2, 0xC3, 0x00];
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(2, Pin, 2, tag)).ValueOrThrow());
        Assert.Equal(tag[..4], api.GetCredentialCached(Pin, 2)!.Data!.Bytes);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("12345678901")]
    [InlineData("12A4")]
    [InlineData("12é4")]
    public async Task Codes_that_break_the_rules_are_not_sent(string code)
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        var r = await api.SetCredentialAsync(2, Pin, 2, code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, r.Error!.Code);
        Assert.DoesNotContain(code, r.Error.Message);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetCredentialAsync(0, Pin, 0, "1234")).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetCredentialAsync(11, Pin, 11, "1234")).Error!.Code);
        Assert.Empty(rig.Mock.Received);
    }

    [Fact]
    public async Task Setting_a_user_sends_its_code_along()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Store(rig, 1, null, "1234");
        Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(1, new SetUserOptions { Active = true, UserType = UserCredentialUserType.General })).ValueOrThrow());
        Assert.Equal([new Change.UserAdded(new UserData(1, true, UserCredentialUserType.General))], rig.Changes);
        Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(1, new SetUserOptions { Active = false })).ValueOrThrow());
        Assert.Equal(new Change.UserModified(new UserData(1, false, UserCredentialUserType.General)), rig.Changes[1]);
        var sent = Assert.Single(rig.Got<UserCodeExtendedUserCodeSet>()[1].UserCodes);
        Assert.Equal((1, UserIdStatus.Disabled, "1234"), (sent.UserId, sent.UserIdStatus, sent.UserCode));
        Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(1, new SetUserOptions { Active = false })).ValueOrThrow()); // nothing to change is fine

        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetUserAsync(4, new SetUserOptions())).Error!.Code); // no code known
    }

    [Fact]
    public async Task User_types_and_rules_the_lock_does_not_have_are_refused()
    {
        var (rig, mock, api) = await StartAsync(setup: l => l.Statuses.Add(UserIdStatus.Messaging));
        await using var _r = rig;
        var pin = new NewCredential(Pin, 1, "1234");
        Assert.True((await api.AddUserAsync(1, new SetUserOptions { UserType = UserCredentialUserType.Expiring }, pin)).IsFailure);
        Assert.True((await api.AddUserAsync(1, new SetUserOptions { CredentialRule = UserCredentialRule.Dual }, pin)).IsFailure);
        Assert.Empty(rig.Mock.Received);
        Assert.True((await api.AddUserAsync(1, new SetUserOptions { UserType = UserCredentialUserType.NonAccess }, pin)).ValueOrThrow().IsOk);
        Assert.Equal(UserIdStatus.Messaging, mock.Codes[1].Status);
        Assert.Equal(UserCredentialUserType.NonAccess, api.GetUserCached(1)!.UserType);
    }

    [Fact]
    public async Task Adding_a_user_needs_a_credential_in_its_slot_and_is_one_command()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Assert.Contains("credential", (await api.AddUserAsync(1)).Error!.Message);
        Assert.Contains("slot must equal the user ID", (await api.AddUserAsync(1, null, new NewCredential(Pin, 99, "1234"))).Error!.Message);
        Assert.True((await api.AddUserAsync(1, null, new NewCredential(UserCredentialType.Password, 1, "1234"))).IsFailure);
        Assert.Empty(rig.Mock.Received);

        Assert.Equal(new AddUserResult(SetUserResult.Ok, SetCredentialResult.Ok),
            (await api.AddUserAsync(3, new SetUserOptions { Active = true }, new NewCredential(Pin, 3, "1234"))).ValueOrThrow());
        Assert.Equal(
        [
            new Change.UserAdded(new UserData(3, true, UserCredentialUserType.General)),
            new Change.CredentialAdded(new CredentialData(3, Pin, 3, "1234")),
        ], rig.Changes);
        var sent = Assert.Single(Assert.Single(rig.Got<UserCodeExtendedUserCodeSet>()).UserCodes);
        Assert.Equal((3, UserIdStatus.Enabled, "1234"), (sent.UserId, sent.UserIdStatus, sent.UserCode));
    }

    // ── Deleting ────────────────────────────────────────────────────────────

    public enum How { User, Credential, CredentialOfUser, Credentials }

    private static async Task<int> DeleteAsync(AccessControlApi api, How how, int userId) => how switch
    {
        How.User => (int)(await api.DeleteUserAsync(userId)).ValueOrThrow(),
        How.Credential => (int)(await api.DeleteCredentialAsync(Pin, userId)).ValueOrThrow(),
        How.CredentialOfUser => (int)(await api.DeleteCredentialAsync(Pin, userId, userId)).ValueOrThrow(),
        _ => (int)(await api.DeleteCredentialsAsync(userId)).ValueOrThrow(),
    };

    [Theory]
    [InlineData(How.User, 2)]
    [InlineData(How.Credential, 2)]
    [InlineData(How.CredentialOfUser, 1)]
    [InlineData(How.Credentials, 2)]
    public async Task Deleting_a_user_or_its_credential_deletes_both(How how, byte version)
    {
        var (rig, mock, api) = await StartAsync(version, setup: l => l.Codes[4] = (UserIdStatus.Enabled, "1111"));
        await using var _r = rig;
        Store(rig, 4, UserIdStatus.Enabled, "1111");
        Store(rig, 5, UserIdStatus.Enabled, "2222");
        Assert.Equal(0, await DeleteAsync(api, how, 4));
        Assert.Empty(mock.Codes);
        AssertCleared(rig, 4);
        Assert.NotNull(api.GetUserCached(5));
        Assert.Null(api.GetUserCached(4));
        Assert.Null(api.GetCredentialCached(Pin, 4));
        Assert.Equal(2, rig.Changes.Count);
        Assert.Contains(new Change.UserDeleted(4), rig.Changes);
        Assert.Contains(new Change.CredentialDeleted(4, Pin, 4), rig.Changes);

        Assert.Equal(0, await DeleteAsync(api, how, 7)); // never known: done, but nothing to tell
        Assert.Equal(2, rig.Changes.Count);
    }

    [Fact]
    public async Task A_credential_of_another_slot_does_not_exist_and_a_wrong_type_is_an_error()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Store(rig, 2, UserIdStatus.Enabled, "1234");
        Assert.Equal(SetCredentialResult.ModifyRejectedLocationEmpty, (await api.DeleteCredentialAsync(Pin, 99, 2)).ValueOrThrow());
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.DeleteCredentialsAsync(1, UserCredentialType.Password)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.DeleteUserAsync(0)).Error!.Code); // would delete everybody
        Assert.Empty(rig.Mock.Received);
        Assert.Empty(rig.Changes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_everything_clears_every_stored_slot(bool users)
    {
        var (rig, mock, api) = await StartAsync(setup: l => l.Codes[1] = (UserIdStatus.Enabled, "1111"));
        await using var _r = rig;
        Store(rig, 1, UserIdStatus.Enabled, "1111");
        Store(rig, 2, UserIdStatus.Enabled, "2222");
        if (users) Assert.Equal(SetUserResult.Ok, (await api.DeleteAllUsersAsync()).ValueOrThrow());
        else Assert.Equal(SetCredentialResult.Ok, (await api.DeleteCredentialsAsync()).ValueOrThrow());
        var sent = Assert.Single(Assert.Single(rig.Got<UserCodeExtendedUserCodeSet>()).UserCodes);
        Assert.Equal((0, UserIdStatus.Available), (sent.UserId, sent.UserIdStatus));
        Assert.Empty(mock.Codes);
        AssertCleared(rig, 1);
        AssertCleared(rig, 2);
        Assert.Equal(2, rig.Changes.Count);
        Assert.Contains(new Change.UserDeleted(0), rig.Changes);
        Assert.Contains(new Change.CredentialDeleted(0, Pin, 0), rig.Changes);
    }

    // ── Codes that cannot be read back ──────────────────────────────────────

    [Theory]
    [InlineData(1, "******", "1234", SetCredentialResult.Ok)]
    [InlineData(1, "****", "123456", SetCredentialResult.Ok)]
    [InlineData(1, "9999", "4321", SetCredentialResult.ErrorUnknown)]
    [InlineData(2, "******", "1234", SetCredentialResult.ErrorUnknown)]
    public async Task Hidden_codes_count_as_set_on_version_1_only(byte version, string reported, string code, SetCredentialResult expected)
    {
        var (rig, _, api) = await StartAsync(version,
            setup: l => l.Override = c => c is UserCodeGet g ? [new UserCodeReport(g.UserId, UserIdStatus.Enabled, reported)] : null);
        await using var _r = rig;
        Assert.Equal(expected, (await api.SetCredentialAsync(1, Pin, 1, code)).ValueOrThrow());
        var added = (await api.AddUserAsync(4, null, new NewCredential(Pin, 4, code))).ValueOrThrow();
        Assert.Equal(expected == SetCredentialResult.Ok, added.IsOk);
        if (version == 1 && added.IsOk)
        {
            // The asterisks must not become the code.
            rig.Mock.Received.Clear();
            Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetUserAsync(4, new SetUserOptions { Active = false })).Error!.Code);
            Assert.Empty(rig.Mock.Received);
        }
    }

    [Fact]
    public async Task A_change_nobody_answers_for_is_unknown()
    {
        var (rig, _, api) = await StartAsync(setup: l => l.Override = c => c is UserCodeGet ? [] : null);
        await using var _r = rig;
        Store(rig, 2, UserIdStatus.Enabled, "9999");
        Assert.Equal(SetCredentialResult.ErrorUnknown, (await api.SetCredentialAsync(2, Pin, 2, "1234")).ValueOrThrow());
        Assert.Equal(SetUserResult.ErrorUnknown, (await api.DeleteUserAsync(2)).ValueOrThrow());
        Assert.Equal("9999", api.GetCredentialCached(Pin, 2)!.Data!.Text);
        Assert.Empty(rig.Changes);
    }

    // ── Supervision ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Confirmed_changes_are_stored_without_reading_back()
    {
        var (rig, _, api) = await StartAsync(supervision: true);
        await using var _r = rig;
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(3, Pin, 3, "1234")).ValueOrThrow());
        Assert.True((await api.AddUserAsync(2, null, new NewCredential(Pin, 2, "5678"))).ValueOrThrow().IsOk);
        Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(3, new SetUserOptions { Active = false })).ValueOrThrow());
        Assert.Equal((int)UserIdStatus.Disabled, rig.Node.GetValue(UserCodeCc.UserIdStatusValue(3)));
        Assert.Equal("1234", rig.Node.GetValue(UserCodeCc.UserCode(3)));
        Assert.Equal("5678", api.GetCredentialCached(Pin, 2)!.Data!.Text);
        Assert.Equal(SetUserResult.Ok, (await api.DeleteUserAsync(3)).ValueOrThrow());
        AssertCleared(rig, 3);
        Assert.Empty(rig.Got<UserCodeGet>());
        Assert.Equal(["CredentialAdded", "UserAdded", "CredentialAdded", "UserModified", "UserDeleted", "CredentialDeleted"], rig.Changes.Select(c => c.GetType().Name));
    }

    [Fact]
    public async Task A_refused_change_of_an_empty_slot_corrects_what_is_stored()
    {
        var (rig, _, api) = await StartAsync(supervision: true, setup: l => l.RefuseSets = true);
        await using var _r = rig;
        Store(rig, 2, UserIdStatus.Enabled, "9999");
        Assert.Equal(SetCredentialResult.ModifyRejectedLocationEmpty, (await api.SetCredentialAsync(2, Pin, 2, "1234")).ValueOrThrow());
        AssertCleared(rig, 2);
        Store(rig, 1, UserIdStatus.Enabled, "1234");
        Assert.Equal(SetUserResult.ModifyRejectedLocationEmpty, (await api.SetUserAsync(1, new SetUserOptions { Active = false })).ValueOrThrow());
        AssertCleared(rig, 1);
        Assert.Equal(SetCredentialResult.ErrorUnknown, (await api.SetCredentialAsync(3, Pin, 3, "1234")).ValueOrThrow()); // an add
        Assert.Equal(SetUserResult.ErrorUnknown, (await api.DeleteAllUsersAsync()).ValueOrThrow());
        Assert.Empty(rig.Changes);
    }

    [Fact]
    public async Task Without_the_expected_confirmation_deleting_everything_is_unknown()
    {
        var (rig, _, api) = await StartAsync(supervision: true);
        await using var _r = rig;
        Store(rig, 1, UserIdStatus.Enabled, "1234");
        rig.Mock.Silent = true; // takes frames, answers nothing
        Assert.Equal(SetUserResult.ErrorUnknown, (await api.DeleteAllUsersAsync()).ValueOrThrow());
        Assert.NotNull(api.GetUserCached(1));
        Assert.Empty(rig.Changes);
    }

    [Theory]
    [InlineData(How.User)]
    [InlineData(How.Credential)]
    [InlineData(How.Credentials)]
    public async Task Clearing_an_empty_slot_is_done_even_when_the_lock_refuses(How how)
    {
        var (rig, _, api) = await StartAsync(supervision: true, setup: l => l.RefuseSets = true);
        await using var _r = rig;
        Store(rig, 1, UserIdStatus.Enabled, "1234");
        Assert.Equal(0, await DeleteAsync(api, how, 1));
        AssertCleared(rig, 1);
    }

    [Fact]
    public async Task After_a_refusal_the_state_of_the_lock_decides()
    {
        var (rig, mock, api) = await StartAsync(supervision: true, setup: l =>
        {
            l.RefuseSets = true;
            l.Codes[1] = (UserIdStatus.Enabled, "1234");
        });
        await using var _r = rig;
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(1, Pin, 1, "1234")).ValueOrThrow()); // applied all the same
        mock.Codes[1] = (UserIdStatus.Enabled, "5678");
        Assert.Equal(SetUserResult.ErrorUnknown, (await api.DeleteUserAsync(1)).ValueOrThrow());
        Assert.Equal("5678", api.GetCredentialCached(Pin, 1)!.Data!.Text);
    }

    [Fact]
    public async Task A_hidden_code_after_a_refusal_proves_nothing()
    {
        var (rig, _, api) = await StartAsync(1, supervision: true, setup: l =>
        {
            l.RefuseSets = true;
            l.Codes[1] = (UserIdStatus.Enabled, "******");
        });
        await using var _r = rig;
        Assert.Equal(SetCredentialResult.ErrorUnknown, (await api.SetCredentialAsync(1, Pin, 1, "1234")).ValueOrThrow());
    }

    // ── Admin code, learning ────────────────────────────────────────────────

    [Fact]
    public async Task The_admin_code_is_set_and_read()
    {
        var (rig, mock, api) = await StartAsync(setup: l => l.AdminCodeSupported = true);
        await using var _r = rig;
        (await api.SetAdminCodeAsync("9999")).ThrowIfFailure();
        Assert.Equal("9999", mock.AdminCode);
        Assert.Equal("9999", (await api.GetAdminCodeAsync()).ValueOrThrow());
        Assert.Equal("9999", rig.Node.GetValue(UserCodeCc.AdminCode()));
        Assert.True((await api.SetAdminCodeAsync("")).IsFailure); // cannot be turned off
        Assert.True((await api.SetAdminCodeAsync("12")).IsFailure);
        Assert.Single(rig.Got<UserCodeAdminCodeSet>());
        Assert.DoesNotContain("9999", rig.LogWithoutTrace);
    }

    [Fact]
    public async Task What_user_code_does_not_have_is_not_supported()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.GetAdminCodeAsync()).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.SetAdminCodeAsync("1234")).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.AssignCredentialAsync(Pin, 1, 2)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.StartCredentialLearnAsync(1, Pin, 1)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.CancelCredentialLearnAsync()).Error!.Code);
        Assert.Empty(rig.Mock.Received);
    }

    // ── Changes at the lock ─────────────────────────────────────────────────

    [Fact]
    public async Task Unasked_reports_raise_what_changed()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        async Task ReportAsync(CommandClass report, int changes)
        {
            rig.Changes.Clear();
            rig.Mock.Send(report);
            rig.Mock.Send(new UserCodeUsersNumberReport(9));
            await AccessControlRig.WaitUntilAsync(() => api.GetUserCapabilitiesCached().MaxUsers == 9);
            Assert.Equal(changes, rig.Changes.Count);
            rig.Node.SetValue(UserCodeCc.SupportedUsers(), 10);
        }

        await ReportAsync(new UserCodeReport(4, UserIdStatus.Enabled, "1234"), 2);
        Assert.Equal([new Change.UserAdded(new UserData(4, true, UserCredentialUserType.General)), new Change.CredentialAdded(new CredentialData(4, Pin, 4, "1234"))], rig.Changes);
        await ReportAsync(new UserCodeReport(4, UserIdStatus.Enabled, "1234"), 0);
        await ReportAsync(new UserCodeReport(4, UserIdStatus.Disabled, "1234"), 1);
        Assert.IsType<Change.UserModified>(rig.Changes[0]);
        await ReportAsync(new UserCodeExtendedUserCodeReport([new UserCodeEntry(4, UserIdStatus.Disabled, "5678")], 0), 1);
        Assert.IsType<Change.CredentialModified>(rig.Changes[0]);
        await ReportAsync(new UserCodeReport(4, UserIdStatus.Available), 2);
        Assert.Equal([new Change.UserDeleted(4), new Change.CredentialDeleted(4, Pin, 4)], rig.Changes);
        await ReportAsync(new UserCodeReport(0, UserIdStatus.Enabled, "1234"), 0); // an unknown code at the keypad

        Store(rig, 1, UserIdStatus.Enabled, "1111");
        await ReportAsync(new NotificationReport(notificationType: 6, notificationEvent: 0x0C), 2);
        Assert.Equal([new Change.UserDeleted(0), new Change.CredentialDeleted(0, Pin, 0)], rig.Changes);
        AssertCleared(rig, 1);
        await ReportAsync(new NotificationReport(notificationType: 6, notificationEvent: 0x0C), 0);
    }

    [Fact]
    public async Task A_lock_that_reports_our_own_change_too_does_not_raise_it_twice()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        mock.Override = c =>
        {
            if (c is not UserCodeExtendedUserCodeSet) return null;
            mock.Codes[2] = (UserIdStatus.Enabled, "1234");
            return [new UserCodeReport(2, UserIdStatus.Enabled, "1234")];
        };
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(2, Pin, 2, "1234")).ValueOrThrow());
        Assert.Equal([new Change.CredentialAdded(new CredentialData(2, Pin, 2, "1234"))], rig.Changes);
    }

    // ── Notifications and metadata ──────────────────────────────────────────

    [Theory]
    [InlineData(true, 0x06, "03")]           // keypad unlock, user 3
    [InlineData(true, 0x06, "630303013132")] // the same with a truncated User Code Report
    [InlineData(true, 0x22, "0003")]         // unlock with user code, 2-byte user ID
    [InlineData(false, 0x06, "03")]
    public async Task Notification_events_carry_the_user_code_when_wanted(bool lookup, byte notificationEvent, string parameters)
    {
        var (rig, _, _) = await StartAsync(lookup: lookup);
        await using var _r = rig;
        Store(rig, 3, UserIdStatus.Enabled, "4711");
        var events = new RecordedList<NotificationEventArgs>();
        rig.Driver.ValueNotification += e => { if (e.Value is NotificationEventArgs n) events.Add(n); };
        rig.Mock.Send(new NotificationReport(notificationType: 6, notificationEvent: notificationEvent, eventParameters: Convert.FromHexString(parameters)));
        await AccessControlRig.WaitUntilAsync(() => events.Count == 1);
        Assert.Equal(3, Assert.Single(Assert.IsAssignableFrom<IReadOnlyDictionary<string, long>>(events[0].Parameters)).Value);
        Assert.Equal(lookup ? UserIdStatus.Enabled : null, events[0].UserIdStatus);
        Assert.Equal(lookup ? "4711" : null, events[0].UserCode);
        Assert.DoesNotContain("4711", events[0].ToString());
    }

    [Fact]
    public void Code_lengths_are_in_the_metadata_and_survive_the_cache()
    {
        var node = new ZWaveNode(2);
        node.SetMetadata(UserCodeCc.UserCode(1), UserCodeCc.UserCodeMetadata(1));
        node.SetMetadata(UserCodeCc.UserCode(2), UserCodeCc.UserCodeMetadata(2, new byte[] { 1, 2, 3, 200 }));
        node.SetMetadata(UserCodeCc.AdminCode(), UserCodeCc.AdminCodeMetadata);
        node.SetMetadata(ColorSwitchCc.HexColorValue(), ColorSwitchCc.HexColorMetadata);
        node.SetMetadata(UserCodeCc.UserIdStatusValue(1), UserCodeCc.UserIdStatusMetadata(1, [UserIdStatus.Enabled]));
        var loaded = NetworkCache.Deserialize(NetworkCache.Serialize(1, [node]), 1).ValueOrThrow()[0];
        foreach (var id in new[] { UserCodeCc.UserCode(1), UserCodeCc.UserCode(2), UserCodeCc.AdminCode() })
            Assert.Equal((4, 10), (loaded.GetMetadata(id)!.MinLength, loaded.GetMetadata(id)!.MaxLength));
        Assert.Equal((6, 7), (loaded.GetMetadata(ColorSwitchCc.HexColorValue())!.MinLength, loaded.GetMetadata(ColorSwitchCc.HexColorValue())!.MaxLength));
        Assert.Null(loaded.GetMetadata(UserCodeCc.UserIdStatusValue(1))!.MaxLength);
    }

    [Fact]
    public void Credentials_are_masked_in_text()
    {
        Assert.Equal("****", new CredentialValue("1234").ToString());
        Assert.DoesNotContain("1234", new Change.CredentialAdded(new CredentialData(1, Pin, 1, "1234")).ToString());
        Assert.DoesNotContain("1234", new NewCredential(Pin, 1, "1234").ToString());
        Assert.Equal<CredentialValue>(new byte[] { 1, 2 }, new byte[] { 1, 2 });
        Assert.NotEqual<CredentialValue>("12", new byte[] { 0x31, 0x32 });
    }
}
