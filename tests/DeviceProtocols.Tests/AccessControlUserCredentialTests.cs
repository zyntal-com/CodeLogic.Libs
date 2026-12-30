using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.AccessControl;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using DeviceProtocols.Tests.Mocks;
using Change = CL.DeviceProtocols.Protocols.ZWave.AccessControl.AccessControlChange;
using ReportType = CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.UserCredentialCredentialReportType;
using UserReportType = CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.UserCredentialUserReportType;

namespace DeviceProtocols.Tests;

/// <summary>
/// The unified access control API on User Credential CC (zwave-js <c>accessControl.UserCredential.test.ts</c> and
/// <c>accessControl.DualCC.test.ts</c>, and beyond).
/// </summary>
public class AccessControlUserCredentialTests
{
    private const UserCredentialType Pin = UserCredentialType.PINCode;
    private const UserCredentialType Password = UserCredentialType.Password;
    private const UserCredentialType Rfid = UserCredentialType.RFIDCode;

    private static async Task<(AccessControlRig Rig, MockUserCredentialLock Lock, AccessControlApi Api)> StartAsync(Action<MockUserCredentialLock>? setup = null,
        bool supervision = false)
    {
        var rig = await AccessControlRig.StartAsync();
        var mock = new MockUserCredentialLock(rig.Mock);
        setup?.Invoke(mock);
        return (rig, mock, await rig.UseAsync(CommandClasses.UserCredential, 1, supervision));
    }

    private static async Task AddUsersAsync(AccessControlApi api, params int[] ids)
    {
        foreach (var id in ids) Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(id, new SetUserOptions { UserName = $"User {id}" })).ValueOrThrow());
    }

    private static async Task AddCredentialsAsync(AccessControlApi api, int userId, UserCredentialType type, params int[] slots)
    {
        foreach (var slot in slots) Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(userId, type, slot, slot.ToString("00000", null))).ValueOrThrow());
    }

    private static UserCredentialUserReport UserReport(UserReportType why, int userId, string name = "Bob") => new(why, UserCredentialModifierType.Locally, 0,
        (ushort)userId, UserCredentialUserType.General, true, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, name);

    private static UserCredentialCredentialReport CredentialReport(ReportType why, int userId, int slot, string? data = "1111", UserCredentialType type = Pin) =>
        new(why, (ushort)userId, type, (ushort)slot, data is not null, data is null ? null : UserCredentialCc.EncodeCredentialData(type, data), UserCredentialModifierType.Locally, 0);

    /// <summary>Sends reports and waits until the driver has handled them.</summary>
    private static async Task SendAsync(AccessControlRig rig, params CommandClass[] reports)
    {
        foreach (var report in reports) rig.Mock.Send(report);
        var handled = new TaskCompletionSource();
        void Done(ReceivedCommand c) { if (c.Command is UserCredentialAllUsersChecksumReport { Checksum: 0x1234 }) handled.TrySetResult(); }
        rig.Driver.CommandReceived += Done;
        rig.Mock.Send(new UserCredentialAllUsersChecksumReport(0x1234));
        await handled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        rig.Driver.CommandReceived -= Done;
    }

    private static int StoredValues(AccessControlRig rig, byte endpoint = 0) => rig.Node.Values.Count(v => v.Value is not null && v.Key.Endpoint == endpoint
        && v.Key.CommandClass == CommandClasses.UserCredential && (v.Key.Property.StartsWith("user", StringComparison.Ordinal)
            || (v.Key.Property.StartsWith("credential", StringComparison.Ordinal) && v.Key.Property != "credentialCapabilities")));

    // ── Capabilities ────────────────────────────────────────────────────────

    [Fact]
    public async Task Capabilities_are_passed_through()
    {
        var rfid = new UserCredentialCapability(5, 4, 32, 16, true, 30, 1);
        var (rig, _, api) = await StartAsync(l =>
        {
            l.MaxUsers = 20;
            l.Rules = [UserCredentialRule.Single, UserCredentialRule.Dual];
            l.AdminCodeSupported = l.AdminCodeDeactivation = true;
            l.Types[Rfid] = rfid;
        });
        await using var _r = rig;
        Assert.True(api.UsesUserCredentialCc);
        var users = api.GetUserCapabilitiesCached();
        Assert.Equal((20, 32, true), (users.MaxUsers, users.MaxUserNameLength, users.SupportsUsersWithoutCredentials));
        Assert.Equal([UserCredentialUserType.General, UserCredentialUserType.NonAccess, UserCredentialUserType.Expiring], users.SupportedUserTypes);
        Assert.Equal([UserCredentialRule.Single, UserCredentialRule.Dual], users.SupportedCredentialRules);
        var credentials = api.GetCredentialCapabilitiesCached();
        Assert.Equal([Pin, Rfid], credentials.SupportedCredentialTypes.Keys);
        Assert.Equal(rfid, credentials.SupportedCredentialTypes[Rfid]);
        Assert.True(credentials.SupportsAdminCode && credentials.SupportsAdminCodeDeactivation && credentials.SupportsCredentialAssignment);

        // The same from the network cache.
        var restored = NetworkCache.Deserialize(NetworkCache.Serialize(1, [rig.Node]), 1).ValueOrThrow()[0];
        Assert.Equal(rfid, new AccessControlApi(rig.Driver, restored, 0).GetCredentialCapabilitiesCached().SupportedCredentialTypes[Rfid]);
    }

    // ── Setting and reading ─────────────────────────────────────────────────

    [Fact]
    public async Task Users_and_credentials_are_added_modified_and_read()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(1, new SetUserOptions { UserName = "Alice" })).ValueOrThrow());
        var alice = new UserData(1, true, UserCredentialUserType.General, "Alice", UserCredentialRule.Single);
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(1, Pin, 1, "1234")).ValueOrThrow());
        var pin = new CredentialData(1, Pin, 1, "1234");
        Assert.Equal([new Change.UserAdded(alice), new Change.CredentialAdded(pin)], rig.Changes);

        Assert.Equal(alice, api.GetUserCached(1));
        Assert.Null(api.GetUserCached(2));
        Assert.Equal([alice], api.GetUsersCached());
        Assert.Equal([pin], api.GetCredentialsForUserCached(1));
        Assert.Equal([pin], api.GetCredentialsByTypeCached(Pin));
        Assert.Equal([pin], api.GetAllCredentialsCached());
        Assert.Equal(alice, (await api.GetUserAsync(1)).ValueOrThrow());
        Assert.Equal([alice], (await api.GetUsersAsync()).ValueOrThrow());
        Assert.Equal(pin, (await api.GetCredentialAsync(Pin, 1)).ValueOrThrow());
        Assert.Empty(api.GetCredentialsForUserCached(2));

        // What is not given stays as it is.
        rig.Changes.Clear();
        Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(1, new SetUserOptions { Active = false })).ValueOrThrow());
        Assert.Equal(SetUserResult.Ok, (await api.SetUserAsync(1, new SetUserOptions { Active = false })).ValueOrThrow()); // unchanged: no event
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(1, Pin, 1, "5678")).ValueOrThrow());
        Assert.Equal([new Change.UserModified(alice with { Active = false }), new Change.CredentialModified(pin with { Data = "5678" })], rig.Changes);
        Assert.Equal([UserCredentialOperationType.Add, UserCredentialOperationType.Modify, UserCredentialOperationType.Modify],
            rig.Got<UserCredentialUserSet>().Select(s => s.OperationType));
        Assert.Equal([UserCredentialOperationType.Add, UserCredentialOperationType.Modify], rig.Got<UserCredentialCredentialSet>().Select(s => s.OperationType));
    }

    [Fact]
    public async Task Refusals_are_told_apart()
    {
        var (rig, _, api) = await StartAsync(l =>
        {
            l.AdminCodeSupported = true;
            l.AdminCode = "0000";
        });
        await using var _r = rig;
        await AddUsersAsync(api, 1, 2);
        await AddCredentialsAsync(api, 1, Pin, 1);
        Assert.Equal(SetCredentialResult.AddRejectedLocationOccupied, (await api.SetCredentialAsync(2, Pin, 1, "5678")).ValueOrThrow()); // slot of user 1
        Assert.Equal(1, api.GetCredentialCached(Pin, 1)!.UserId);
        Assert.Empty(api.GetCredentialsForUserCached(2));
        Assert.Equal(SetCredentialResult.DuplicateCredential, (await api.SetCredentialAsync(2, Pin, 2, "00001")).ValueOrThrow());
        Assert.Equal(SetCredentialResult.DuplicateAdminPinCode, (await api.SetCredentialAsync(2, Pin, 2, "0000")).ValueOrThrow());
        Assert.Equal(SetCredentialResult.WrongUserUniqueIdentifier, (await api.SetCredentialAsync(9, Pin, 2, "5678")).ValueOrThrow());
        Assert.Equal(SetUserResult.ErrorUnknown,
            (await api.AddUserAsync(3, new SetUserOptions { UserType = UserCredentialUserType.Expiring })).ValueOrThrow().User); // no minutes
        Assert.True((await api.AddUserAsync(3, new SetUserOptions { UserType = UserCredentialUserType.Expiring, ExpiringTimeoutMinutes = 90 })).ValueOrThrow().IsOk);
        Assert.Equal(90, api.GetUserCached(3)!.ExpiringTimeoutMinutes);

        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetCredentialAsync(1, Pin, 21, "5678")).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetCredentialAsync(1, Rfid, 1, "5678")).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetUserAsync(11, new SetUserOptions())).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.SetUserAsync(1, new SetUserOptions { UserName = new string('x', 256) })).Error!.Code);
    }

    [Fact]
    public async Task Manufacturer_rules_are_reported()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        mock.Override = c => c is UserCredentialCredentialSet ? [CredentialReport(ReportType.ManufacturerSecurityRules, 1, 1, null)] : null;
        Assert.Equal(SetCredentialResult.ManufacturerSecurityRules, (await api.SetCredentialAsync(1, Pin, 1, "1234")).ValueOrThrow());
        Assert.Empty(rig.Changes);
    }

    [Fact]
    public async Task Adding_a_user_sends_the_credential_after_it()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Assert.Equal(new AddUserResult(SetUserResult.Ok), (await api.AddUserAsync(1, new SetUserOptions { UserName = "Åse" })).ValueOrThrow());
        Assert.Equal(UserCredentialNameEncoding.ExtendedASCII, rig.Got<UserCredentialUserSet>()[0].NameEncoding);
        Assert.Empty(rig.Got<UserCredentialCredentialSet>());
        Assert.Equal(new AddUserResult(SetUserResult.Ok, SetCredentialResult.Ok), (await api.AddUserAsync(2, null, new NewCredential(Pin, 5, "1234"))).ValueOrThrow());
        Assert.Equal(new CredentialData(2, Pin, 5, "1234"), api.GetCredentialCached(Pin, 5));

        // A user that is there already gets no credential.
        var again = (await api.AddUserAsync(1, null, new NewCredential(Pin, 6, "5678"))).ValueOrThrow();
        Assert.Equal(new AddUserResult(SetUserResult.AddRejectedLocationOccupied), again);
        Assert.False(again.IsOk);
        Assert.Single(rig.Got<UserCredentialCredentialSet>());
        var sent = rig.Got<UserCredentialUserSet>().Count;
        Assert.True((await api.AddUserAsync(3, null, new NewCredential(Pin, 99, "5678"))).IsFailure); // nor is a user added without its credential
        Assert.Equal(sent, rig.Got<UserCredentialUserSet>().Count);
    }

    [Fact]
    public async Task Passwords_are_text_and_tags_are_bytes()
    {
        var (rig, _, api) = await StartAsync(l =>
        {
            l.Types[Password] = MockUserCredentialLock.Pin with { MaxCredentialLength = 30 };
            l.Types[Rfid] = new UserCredentialCapability(5, 4, 32, 0, false);
        });
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(1, Password, 1, "pæss")).ValueOrThrow());
        Assert.Equal(8, rig.Got<UserCredentialCredentialSet>()[0].CredentialData!.Length);
        Assert.Equal("pæss", api.GetCredentialCached(Password, 1)!.Data!.Text);
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(1, Rfid, 1, new byte[] { 1, 2, 3, 4 })).ValueOrThrow());
        Assert.Equal([1, 2, 3, 4], (await api.GetCredentialAsync(Rfid, 1)).ValueOrThrow()!.Data!.Bytes);
        Assert.True((await api.SetCredentialAsync(1, Password, 2, new byte[] { 0, 65, 0 })).IsFailure);
    }

    [Fact]
    public async Task Credentials_without_read_back_are_known_without_data()
    {
        var (rig, _, api) = await StartAsync(l => l.Types[Rfid] = new UserCredentialCapability(5, 4, 32, 16, false));
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(1, Rfid, 1, new byte[] { 1, 2, 3, 4 })).ValueOrThrow());
        Assert.Equal(new CredentialData(1, Rfid, 1), api.GetCredentialCached(Rfid, 1));
        Assert.Equal(new CredentialData(1, Rfid, 1), (await api.GetCredentialAsync(Rfid, 1)).ValueOrThrow());
    }

    // ── What we knew was wrong ──────────────────────────────────────────────

    [Fact]
    public async Task Refused_adds_and_modifies_correct_what_is_stored()
    {
        var (rig, mock, api) = await StartAsync(l => l.Users[2] = new(UserCredentialUserType.General, true, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, "Existing"));
        await using var _r = rig;
        Assert.Equal(SetUserResult.AddRejectedLocationOccupied, (await api.SetUserAsync(2, new SetUserOptions { UserName = "Attempted" })).ValueOrThrow());
        Assert.Equal("Existing", Assert.IsType<Change.UserAdded>(rig.Changes[0]).User.UserName);
        Assert.Equal("Existing", api.GetUserCached(2)!.UserName);

        mock.Credentials[(Pin, 1)] = (2, "4242"u8.ToArray());
        Assert.Equal(SetCredentialResult.AddRejectedLocationOccupied, (await api.SetCredentialAsync(2, Pin, 1, "1111")).ValueOrThrow());
        Assert.Equal(new Change.CredentialAdded(new CredentialData(2, Pin, 1, "4242")), rig.Changes[1]);
        Assert.Equal("4242", api.GetCredentialCached(Pin, 1)!.Data!.Text);

        mock.Credentials.Clear();
        Assert.Equal(SetCredentialResult.ModifyRejectedLocationEmpty, (await api.SetCredentialAsync(2, Pin, 1, "9999")).ValueOrThrow());
        Assert.Equal(new Change.CredentialDeleted(2, Pin, 1), rig.Changes[2]);
        Assert.Null(api.GetCredentialCached(Pin, 1));

        mock.Users.Clear();
        Assert.Equal(SetUserResult.ModifyRejectedLocationEmpty, (await api.SetUserAsync(2, new SetUserOptions { UserName = "Updated" })).ValueOrThrow());
        Assert.Equal(new Change.UserDeleted(2), rig.Changes[3]);
        Assert.Null(api.GetUserCached(2));
    }

    [Fact]
    public async Task An_occupied_slot_without_read_back_is_not_stored()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        mock.Override = c => c is UserCredentialCredentialSet ? [CredentialReport(ReportType.CredentialAddRejectedLocationOccupied, 2, 1, null)] : null;
        Assert.Equal(SetCredentialResult.AddRejectedLocationOccupied, (await api.SetCredentialAsync(2, Pin, 1, "1111")).ValueOrThrow());
        Assert.Empty(rig.Changes);
        Assert.Null(api.GetCredentialCached(Pin, 1));
    }

    [Fact]
    public async Task Reading_what_does_not_exist_stores_nothing_and_forgets_what_was_stored()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        Assert.Null((await api.GetCredentialAsync(Pin, 5)).ValueOrThrow());
        Assert.Equal(5, rig.Got<UserCredentialCredentialGet>()[0].CredentialSlot);
        Assert.Null((await api.GetUserAsync(3)).ValueOrThrow());
        Assert.Equal(0, StoredValues(rig));

        await SendAsync(rig, UserReport(UserReportType.UserAdded, 3), CredentialReport(ReportType.CredentialAdded, 3, 5), CredentialReport(ReportType.CredentialAdded, 3, 1, "2222"));
        Assert.Equal(2, api.GetAllCredentialsCached().Count);
        Assert.Null((await api.GetCredentialAsync(Pin, 5)).ValueOrThrow());
        Assert.Equal([1], api.GetAllCredentialsCached().Select(c => c.Slot));
        Assert.Null((await api.GetUserAsync(3)).ValueOrThrow());
        Assert.Equal(0, StoredValues(rig));
    }

    // ── Reports nobody asked for ────────────────────────────────────────────

    [Fact]
    public async Task Changes_at_the_lock_raise_events()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        var names = new RecordedList<string>();
        rig.Driver.NodeNotification += e => names.Add(e.Name);
        var bob = new UserData(3, true, UserCredentialUserType.General, "Bob", UserCredentialRule.Single);
        await SendAsync(rig,
            UserReport(UserReportType.UserAdded, 3), UserReport(UserReportType.UserModified, 3, "Rob"),
            CredentialReport(ReportType.CredentialAdded, 3, 1), CredentialReport(ReportType.CredentialModified, 3, 1, "2222"),
            new UserCredentialAssociationReport(Pin, 1, 4, 0), new UserCredentialAssociationReport(Pin, 1, 5, 3),
            CredentialReport(ReportType.CredentialDeleted, 4, 1, null), UserReport(UserReportType.UserDeleted, 3),
            UserReport(UserReportType.UserUnchanged, 3), CredentialReport(ReportType.CredentialUnchanged, 3, 1));
        Assert.Equal(
        [
            new Change.UserAdded(bob), new Change.UserModified(bob with { UserName = "Rob" }),
            new Change.CredentialAdded(new CredentialData(3, Pin, 1, "1111")), new Change.CredentialModified(new CredentialData(3, Pin, 1, "2222")),
            new Change.CredentialModified(new CredentialData(4, Pin, 1)),
            new Change.CredentialDeleted(4, Pin, 1), new Change.UserDeleted(3),
        ], rig.Changes);
        Assert.Equal(["userAdded", "userModified", "credentialAdded", "credentialModified", "credentialModified", "credentialDeleted", "userDeleted"], names);
        Assert.Empty(api.GetUsersCached());
        Assert.Empty(api.GetAllCredentialsCached());
    }

    [Fact]
    public async Task All_users_deleted_forgets_everything_of_that_endpoint_only()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        await SendAsync(rig, UserReport(UserReportType.UserAdded, 1), UserReport(UserReportType.UserAdded, 2),
            CredentialReport(ReportType.CredentialAdded, 1, 1), CredentialReport(ReportType.CredentialAdded, 2, 2, "2222"));
        rig.Node.SetValue(UserCredentialCc.UserChecksum(1), 5);
        rig.Node.SetValue(UserCredentialCc.UserType(1, 1), 0);
        rig.Node.SetValue(UserCredentialCc.CredentialOwner(Pin, 1, 1), 1);
        Assert.True(StoredValues(rig) > 10);
        await SendAsync(rig, UserReport(UserReportType.UserDeleted, 0, ""));
        Assert.Equal(new Change.UserDeleted(0), rig.Changes[^1]);
        Assert.Equal(0, StoredValues(rig));
        Assert.Equal(2, StoredValues(rig, 1));
    }

    // ── Deleting ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Deleting_forgets_before_the_event_is_raised()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1, 2);
        await AddCredentialsAsync(api, 1, Pin, 1, 2);
        await AddCredentialsAsync(api, 2, Pin, 3);
        var stored = new RecordedList<(string Change, int Users, int Credentials)>();
        rig.Driver.AccessControlChanged += e => stored.Add((e.Change.GetType().Name, api.GetUsersCached().Count, api.GetAllCredentialsCached().Count));

        Assert.Equal(SetCredentialResult.Ok, (await api.DeleteCredentialAsync(Pin, 1, 1)).ValueOrThrow());
        Assert.Equal(1, rig.Got<UserCredentialCredentialSet>()[^1].UserId);
        Assert.Equal(SetCredentialResult.Ok, (await api.DeleteCredentialAsync(Pin, 2)).ValueOrThrow()); // finds out whose it is
        Assert.Equal(1, rig.Got<UserCredentialCredentialSet>()[^1].UserId);
        Assert.Equal(SetCredentialResult.ModifyRejectedLocationEmpty, (await api.DeleteCredentialAsync(Pin, 2)).ValueOrThrow());
        Assert.Equal(SetCredentialResult.Ok, (await api.DeleteCredentialsAsync(type: Pin)).ValueOrThrow());
        await AddCredentialsAsync(api, 2, Pin, 3);
        Assert.Equal(SetUserResult.Ok, (await api.DeleteUserAsync(2)).ValueOrThrow());
        await AddCredentialsAsync(api, 1, Pin, 3);
        Assert.Equal(SetUserResult.Ok, (await api.DeleteAllUsersAsync()).ValueOrThrow());
        Assert.Equal(
        [
            ("CredentialDeleted", 2, 2), ("CredentialDeleted", 2, 1), ("CredentialDeleted", 2, 0), ("CredentialAdded", 2, 1),
            ("UserDeleted", 1, 0), ("CredentialAdded", 1, 1), ("UserDeleted", 0, 0),
        ], stored);
        Assert.Contains(new Change.CredentialDeleted(0, Pin, 0), rig.Changes);
        Assert.Equal(0, rig.Got<UserCredentialUserSet>()[^1].UserId);
        Assert.Empty(mock.Users);
        Assert.Empty(mock.Credentials);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.DeleteUserAsync(0)).Error!.Code);
    }

    [Fact]
    public async Task Without_an_answer_nothing_is_forgotten()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        await AddCredentialsAsync(api, 1, Pin, 1);
        mock.Override = c => c is UserCredentialUserSet or UserCredentialCredentialSet or UserCredentialUserGet ? [] : null;
        Assert.Equal(SetUserResult.ErrorUnknown, (await api.DeleteUserAsync(1)).ValueOrThrow());
        Assert.Equal(SetCredentialResult.ErrorUnknown, (await api.DeleteCredentialAsync(Pin, 1, 1)).ValueOrThrow());
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await api.GetUserAsync(1)).Error!.Code);
        Assert.Single(api.GetUsersCached());
        Assert.Single(api.GetAllCredentialsCached());
        rig.Mock.Acks = false;
        Assert.Equal(DeviceProtocolsErrors.Unreachable, (await api.DeleteUserAsync(1)).Error!.Code);
    }

    [Fact]
    public async Task Deleting_everything_may_take_longer_than_a_report()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        mock.Override = c =>
        {
            if (c is not UserCredentialUserSet { OperationType: UserCredentialOperationType.Delete }) return null;
            _ = Task.Run(async () =>
            {
                await Task.Delay(700); // the report timeout is 300 ms
                rig.Mock.Send(UserReport(UserReportType.UserDeleted, 0, ""));
            });
            return [];
        };
        Assert.Equal(SetUserResult.Ok, (await api.DeleteAllUsersAsync()).ValueOrThrow());
        Assert.Empty(api.GetUsersCached());
    }

    // ── Reading everything ──────────────────────────────────────────────────

    [Fact]
    public async Task Reading_all_credentials_forgets_those_that_are_gone()
    {
        var (rig, mock, api) = await StartAsync(l => l.Types[Password] = MockUserCredentialLock.Pin);
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        await AddCredentialsAsync(api, 1, Pin, 1, 2, 3, 4, 5);
        await AddCredentialsAsync(api, 1, Password, 1, 2);
        foreach (var slot in new[] { 1, 3, 5 }) mock.Credentials.Remove((Pin, slot));
        mock.Credentials.Remove((Password, 1));
        (UserCredentialType, int)[] left = [(Pin, 2), (Pin, 4), (Password, 2)];
        Assert.Equal(left, (await api.GetAllCredentialsAsync()).ValueOrThrow().Select(c => (c.Type, c.Slot)));
        Assert.Equal(left, api.GetAllCredentialsCached().Select(c => (c.Type, c.Slot)));

        mock.Credentials.Clear();
        Assert.Empty((await api.GetAllCredentialsAsync()).ValueOrThrow());
        Assert.Empty(api.GetAllCredentialsCached());
    }

    [Fact]
    public async Task The_last_slot_of_a_type_is_kept()
    {
        var (rig, _, api) = await StartAsync(l => l.Types[Pin] = MockUserCredentialLock.Pin with { NumberOfCredentialSlots = 0xFFFF });
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        await AddCredentialsAsync(api, 1, Pin, 1, 0xFFFF);
        Assert.Equal([1, 0xFFFF], (await api.GetAllCredentialsAsync()).ValueOrThrow().Select(c => c.Slot));
        Assert.Equal([1, 0xFFFF], api.GetAllCredentialsCached().Select(c => c.Slot));
    }

    [Fact]
    public async Task Reading_the_credentials_of_a_user_leaves_other_users_alone()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1, 2);
        await AddCredentialsAsync(api, 1, Pin, 1, 3);
        await AddCredentialsAsync(api, 2, Pin, 2);
        mock.Credentials.Remove((Pin, 3));
        mock.Credentials.Remove((Pin, 2));
        Assert.Equal([1], (await api.GetCredentialsForUserAsync(1)).ValueOrThrow().Select(c => c.Slot));
        Assert.Equal([1, 2], api.GetAllCredentialsCached().Select(c => c.Slot));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reading_one_type_leaves_other_types_alone(bool ofUser)
    {
        var (rig, mock, api) = await StartAsync(l => l.Types[Password] = MockUserCredentialLock.Pin);
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        await AddCredentialsAsync(api, 1, Pin, 1, 2, 3);
        await AddCredentialsAsync(api, 1, Password, 1, 2);
        mock.Credentials.Remove((Pin, 3));
        mock.Credentials.Remove((Password, 1));
        var read = ofUser ? await api.GetCredentialsForUserAsync(1, Pin) : await api.GetCredentialsByTypeAsync(Pin);
        Assert.Equal([1, 2], read.ValueOrThrow().Select(c => c.Slot));
        Assert.Equal([(Pin, 1), (Pin, 2), (Password, 1), (Password, 2)], api.GetAllCredentialsCached().Select(c => (c.Type, c.Slot)));
        Assert.Empty((await api.GetCredentialsByTypeAsync(Rfid)).ValueOrThrow());
    }

    [Fact]
    public async Task Reading_all_users_forgets_those_that_are_gone_with_their_credentials()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1, 2, 3, 4, 5);
        foreach (var id in new[] { 1, 2, 3, 4, 5 }) await AddCredentialsAsync(api, id, Pin, id);
        rig.Node.SetValue(UserCredentialCc.AllUsersChecksum(), 7);
        rig.Node.SetValue(UserCredentialCc.CredentialOwner(Pin, 9), 0); // an old cache: "owned by nobody"
        foreach (var id in new[] { 1, 3, 5 })
        {
            mock.Users.Remove(id);
            mock.Credentials.Remove((Pin, id));
        }
        Assert.Equal([2, 4], (await api.GetUsersAsync()).ValueOrThrow().Select(u => u.UserId));
        Assert.Equal([2, 4], api.GetUsersCached().Select(u => u.UserId));
        Assert.Equal([2, 4], api.GetAllCredentialsCached().Where(c => c.UserId > 0).Select(c => c.UserId));
        Assert.Null(rig.Node.GetValue(UserCredentialCc.AllUsersChecksum())); // so the next refresh reads everything

        mock.Users.Clear();
        Assert.Empty((await api.GetUsersAsync()).ValueOrThrow());
        Assert.Empty(api.GetUsersCached());
    }

    [Fact]
    public async Task An_interrupted_read_is_an_error_and_forgets_only_what_is_surely_gone()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1, 2, 3, 4);
        await AddCredentialsAsync(api, 2, Pin, 1, 2, 3);
        mock.Users.Remove(1);
        mock.Credentials.Remove((Pin, 1));
        mock.Override = c => c is UserCredentialUserGet { UserId: 3 } or UserCredentialCredentialGet { CredentialSlot: 3 } ? [] : null;
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await api.GetUsersAsync()).Error!.Code);
        Assert.Equal([2, 3, 4], api.GetUsersCached().Select(u => u.UserId));
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await api.GetAllCredentialsAsync()).Error!.Code);
        Assert.Equal([2, 3], api.GetAllCredentialsCached().Select(c => c.Slot));
    }

    [Fact]
    public async Task What_is_deleted_during_a_read_still_leads_to_the_next()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1, 2, 3, 4);
        await AddCredentialsAsync(api, 1, Pin, 1, 2, 3, 4);
        mock.Override = c =>
        {
            if (c is UserCredentialCredentialGet { CredentialSlot: 2 or 4 } g) mock.Credentials.Remove((Pin, g.CredentialSlot));
            if (c is UserCredentialUserGet { UserId: 2 or 4 } u) mock.Users.Remove(u.UserId);
            return null;
        };
        Assert.Equal([1, 3], (await api.GetAllCredentialsAsync()).ValueOrThrow().Select(c => c.Slot));
        Assert.Equal([1, 3], api.GetAllCredentialsCached().Select(c => c.Slot));
        Assert.Equal([1, 3], (await api.GetUsersAsync()).ValueOrThrow().Select(u => u.UserId));
        Assert.Equal([1, 3], api.GetUsersCached().Select(u => u.UserId));
    }

    [Fact]
    public async Task A_lock_that_goes_around_in_circles_does_not_keep_us()
    {
        var (rig, mock, api) = await StartAsync();
        await using var _r = rig;
        var user = new MockUserCredentialLock.User(UserCredentialUserType.General, true, UserCredentialRule.Single, 0, UserCredentialNameEncoding.ASCII, "x");
        mock.Override = c => c switch
        {
            UserCredentialUserGet g => [MockUserCredentialLock.UserReport(UserReportType.ResponseToGet, Math.Max((int)g.UserId, 1), user, (ushort)(g.UserId == 2 ? 1 : 2))],
            UserCredentialCredentialGet g => [new UserCredentialCredentialReport(ReportType.ResponseToGet, 1, Pin, Math.Max(g.CredentialSlot, (ushort)1), true,
                "1234"u8.ToArray(), UserCredentialModifierType.ZWave, 1, Pin, (ushort)(g.CredentialSlot == 2 ? 1 : 2))],
            _ => null,
        };
        Assert.NotEmpty((await api.GetUsersAsync().WaitAsync(TimeSpan.FromSeconds(5))).ValueOrThrow());
        Assert.NotEmpty((await api.GetAllCredentialsAsync().WaitAsync(TimeSpan.FromSeconds(5))).ValueOrThrow());
    }

    // ── Assigning, learning, admin code ─────────────────────────────────────

    [Fact]
    public async Task A_credential_is_given_to_another_user()
    {
        var (rig, _, api) = await StartAsync();
        await using var _r = rig;
        await AddUsersAsync(api, 1, 2);
        await AddCredentialsAsync(api, 1, Pin, 1);
        rig.Changes.Clear();
        Assert.Equal(AssignCredentialResult.InvalidCredential, (await api.AssignCredentialAsync(Pin, 2, 2)).ValueOrThrow());
        Assert.Equal(AssignCredentialResult.InvalidUser, (await api.AssignCredentialAsync(Pin, 1, 9)).ValueOrThrow());
        Assert.Equal(AssignCredentialResult.InvalidUser, (await api.AssignCredentialAsync(Pin, 1, 99)).ValueOrThrow());
        Assert.True((await api.AssignCredentialAsync(Pin, 99, 2)).IsFailure);
        Assert.Empty(rig.Changes);
        Assert.Equal(AssignCredentialResult.Ok, (await api.AssignCredentialAsync(Pin, 1, 2)).ValueOrThrow());
        Assert.Equal([new Change.CredentialModified(new CredentialData(2, Pin, 1))], rig.Changes);
        Assert.Equal(new CredentialData(2, Pin, 1, "00001"), api.GetCredentialCached(Pin, 1));
    }

    [Fact]
    public async Task Learning_is_started_followed_and_stopped()
    {
        var (rig, mock, api) = await StartAsync(l => l.Types[Rfid] = new UserCredentialCapability(5, 4, 32, 0, true, 30, 3), supervision: true);
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        rig.Changes.Clear();
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.StartCredentialLearnAsync(1, Pin, 1)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.StartCredentialLearnAsync(1, Pin, 1, TimeSpan.FromSeconds(5))).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.StartCredentialLearnAsync(1, Rfid, 1, TimeSpan.FromMinutes(5))).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await api.StartCredentialLearnAsync(1, Rfid, 6)).Error!.Code);
        (await api.StartCredentialLearnAsync(1, Rfid, 2)).ThrowIfFailure();
        var start = Assert.Single(rig.Got<UserCredentialCredentialLearnStart>());
        Assert.Equal((UserCredentialOperationType.Add, 30), (start.OperationType, start.LearnTimeout));

        await SendAsync(rig,
            new UserCredentialCredentialLearnReport(UserCredentialLearnStatus.Success, 1, Rfid, 2, 2),
            new UserCredentialCredentialLearnReport(UserCredentialLearnStatus.StepRetry, 1, Rfid, 2, 0),
            new UserCredentialCredentialLearnReport(UserCredentialLearnStatus.Success, 1, Rfid, 2, 0),
            new UserCredentialCredentialReport(ReportType.CredentialAdded, 1, Rfid, 2, true, [1, 2, 3, 4], UserCredentialModifierType.Locally, 0),
            new UserCredentialCredentialLearnReport(UserCredentialLearnStatus.Timeout, 1, Rfid, 3, 0));
        Assert.Equal(
        [
            new Change.CredentialLearnProgress(1, Rfid, 2, 0, UserCredentialLearnStatus.Started), // 0 steps left, but it only started
            new Change.CredentialLearnProgress(1, Rfid, 2, 2, UserCredentialLearnStatus.Success),
            new Change.CredentialLearnProgress(1, Rfid, 2, 0, UserCredentialLearnStatus.StepRetry),
            new Change.CredentialLearnCompleted(1, Rfid, 2, UserCredentialLearnStatus.Success, true),
            new Change.CredentialAdded(new CredentialData(1, Rfid, 2, new byte[] { 1, 2, 3, 4 })),
            new Change.CredentialLearnCompleted(1, Rfid, 3, UserCredentialLearnStatus.Timeout, false),
        ], rig.Changes);

        (await api.StartCredentialLearnAsync(1, Rfid, 2, TimeSpan.FromSeconds(12))).ThrowIfFailure();
        start = rig.Got<UserCredentialCredentialLearnStart>()[1];
        Assert.Equal((UserCredentialOperationType.Modify, 12), (start.OperationType, start.LearnTimeout));
        (await api.CancelCredentialLearnAsync()).ThrowIfFailure();
        Assert.Equal(new Change.CredentialLearnCompleted(0, UserCredentialType.None, 0, UserCredentialLearnStatus.EndedNotDueToTimeout, false), rig.Changes[^1]);

        mock.Override = c =>
        {
            if (c is not UserCredentialCredentialLearnStart) return null;
            rig.Mock.SupervisionAnswer = CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation.SupervisionStatus.Fail;
            return [];
        };
        Assert.Equal(ZWaveErrors.SupervisionFailed, (await api.StartCredentialLearnAsync(1, Rfid, 2)).Error!.Code);
    }

    [Fact]
    public async Task The_admin_code_is_set_read_and_turned_off()
    {
        var (rig, mock, api) = await StartAsync(l => l.AdminCodeSupported = l.AdminCodeDeactivation = true, supervision: true);
        await using var _r = rig;
        await AddUsersAsync(api, 1);
        await AddCredentialsAsync(api, 1, Pin, 1);
        (await api.SetAdminCodeAsync("4711")).ThrowIfFailure();
        Assert.Equal("4711", mock.AdminCode);
        Assert.Equal("4711", rig.Node.GetValue(UserCredentialCc.AdminPinCode()));
        Assert.Equal("4711", (await api.GetAdminCodeAsync()).ValueOrThrow());
        Assert.Equal(ZWaveErrors.SupervisionFailed, (await api.SetAdminCodeAsync("00001")).Error!.Code); // the code of user 1
        Assert.Equal("4711", rig.Node.GetValue(UserCredentialCc.AdminPinCode()));
        (await api.SetAdminCodeAsync("")).ThrowIfFailure();
        Assert.Equal("", (await api.GetAdminCodeAsync()).ValueOrThrow());
        Assert.True((await api.SetAdminCodeAsync("47é1")).IsFailure);
        Assert.DoesNotContain("4711", rig.LogWithoutTrace);

        mock.AdminCodeDeactivation = false;
        (await api.GetCredentialCapabilitiesAsync()).ThrowIfFailure();
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.SetAdminCodeAsync("")).Error!.Code);
        mock.AdminCodeSupported = false;
        (await api.GetCredentialCapabilitiesAsync()).ThrowIfFailure();
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await api.GetAdminCodeAsync()).Error!.Code);
    }

    [Fact]
    public async Task Endpoints_have_their_own_users()
    {
        await using var rig = await AccessControlRig.StartAsync();
        _ = new MockUserCredentialLock(rig.Mock);
        var node = rig.Driver.GetOrAddNode(2);
        node.SetCc(CommandClasses.MultiChannel, new CcSupport(true, Version: 4));
        node.SetCc(CommandClasses.UserCredential, new CcSupport(true, Version: 1), 1);
        var api = rig.Driver.GetAccessControl(2, 1).ValueOrThrow();
        (await api.GetUserCapabilitiesAsync()).ThrowIfFailure();
        var raised = new RecordedList<AccessControlEventArgs>();
        rig.Driver.AccessControlChanged += raised.Add;
        await AddUsersAsync(api, 1);
        Assert.Single(api.GetUsersCached());
        Assert.Equal(1, Assert.Single(raised).Endpoint);
        Assert.Equal(0, StoredValues(rig));
    }

    // ── Both command classes ────────────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public async Task A_lock_with_both_command_classes_is_used_through_one(int credentialUsers)
    {
        await using var rig = await AccessControlRig.StartAsync();
        var codes = new MockUserCodeLock(rig.Mock);
        var ofCodes = rig.Mock.Handler;
        var credentials = new MockUserCredentialLock(rig.Mock) { MaxUsers = credentialUsers };
        var ofCredentials = rig.Mock.Handler;
        rig.Mock.Handler = c => c switch
        {
            VersionCommandClassGet v => [new VersionCommandClassReport(v.RequestedCc, 1)],
            _ => c.Cc == CommandClasses.UserCode ? ofCodes(c) : ofCredentials(c),
        };
        rig.Mock.Nif = [CommandClasses.Version, CommandClasses.UserCode, CommandClasses.UserCredential];
        (await rig.Driver.InterviewNodeAsync(2)).ThrowIfFailure();
        var api = rig.Api;
        var useCredentials = credentialUsers > 0;

        Assert.Equal(useCredentials, api.UsesUserCredentialCc);
        Assert.Equal(useCredentials ? 1 : 0, rig.Got<UserCredentialCredentialCapabilitiesGet>().Count);
        Assert.Equal(useCredentials, rig.Got<UserCredentialUserGet>().Count > 0);
        Assert.Equal(useCredentials ? 0 : 1, rig.Got<UserCodeUsersNumberGet>().Count);
        Assert.Equal(useCredentials ? 20 : 10, api.GetUserCapabilitiesCached().MaxUsers);
        Assert.Equal(useCredentials ? 20 : 10, api.GetCredentialCapabilitiesCached().SupportedCredentialTypes[Pin].NumberOfCredentialSlots);

        if (useCredentials) await AddUsersAsync(api, 2); // here a user must exist first
        Assert.Equal(SetCredentialResult.Ok, (await api.SetCredentialAsync(2, Pin, 2, "5678")).ValueOrThrow());
        Assert.Equal(useCredentials ? 1 : 0, credentials.Credentials.Count);
        Assert.Equal(useCredentials ? 0 : 1, codes.Codes.Count);
        if (useCredentials) Assert.DoesNotContain(rig.Mock.Received, c => c.Cc == CommandClasses.UserCode);
    }
}
