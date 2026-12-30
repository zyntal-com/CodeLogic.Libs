using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Cc;

public class NotificationCcTests
{
    private static readonly ValueId DoorState = NotificationCc.NotificationVariable("Access Control", "Door state");
    private static readonly ValueId LockState = NotificationCc.NotificationVariable("Access Control", "Lock state");
    private static readonly ValueId MotionStatus = NotificationCc.NotificationVariable("Home Security", "Motion sensor status");

    [Fact]
    public void Set_serializes_and_parses()
    {
        Assert.Equal("710606FF", CcTest.Hex(new NotificationSet(0x06, true)));
        Assert.Equal("71060700", CcTest.Hex(new NotificationSet(0x07, false)));
        var set = CcTest.Parse<NotificationSet>("710606FF");
        Assert.Equal(0x06, set.NotificationType);
        Assert.True(set.NotificationStatus);
    }

    [Fact]
    public void Get_serializes_type_event_and_alarm_type()
    {
        Assert.Equal("7104000600", CcTest.Hex(new NotificationGet(0x06)));
        Assert.Equal("7104000616", CcTest.Hex(new NotificationGet(0x06, 0x16)));
        Assert.Equal("7104000600", CcTest.Hex(new NotificationGet(0x06, 0xFF)));
        Assert.Equal("710405FF00", CcTest.Hex(NotificationGet.ForAlarmType(0x05)));

        var get = CcTest.Parse<NotificationGet>("7104000616");
        Assert.Equal((byte)0x06, get.NotificationType);
        Assert.Equal((byte)0x16, get.NotificationEvent);
        Assert.Null(CcTest.Parse<NotificationGet>("710400FF16").NotificationEvent);
        Assert.Equal((byte)0x05, CcTest.Parse<NotificationGet>("710405").AlarmType);
        Assert.True(get.IsExpectedReport(CcTest.Parse<NotificationReport>("71050102")));
    }

    [Fact]
    public void V1_alarm_report()
    {
        var report = CcTest.Parse<NotificationReport>("71050102");
        Assert.Equal((byte)1, report.AlarmType);
        Assert.Equal((byte)2, report.AlarmLevel);
        Assert.Null(report.NotificationType);
        var values = CcTest.Values(report);
        Assert.Equal(1, values[NotificationCc.AlarmType()]);
        Assert.Equal(2, values[NotificationCc.AlarmLevel()]);
        Assert.Equal(2, values.Count);
        Assert.Equal("71050102", CcTest.Hex(new NotificationReport(alarmType: 1, alarmLevel: 2)));
    }

    [Fact]
    public void Report_with_parameters_and_sequence_number_round_trips()
    {
        var report = new NotificationReport(notificationType: 0x06, notificationEvent: 0x16, eventParameters: [0x01], sequenceNumber: 5);
        Assert.Equal("710500000 0FF06168101 05".Replace(" ", ""), CcTest.Hex(report));
        Assert.Equal("7105000000FF061700", CcTest.Hex(new NotificationReport(notificationType: 0x06, notificationEvent: 0x17)));

        var parsed = CcTest.Parse<NotificationReport>("71050000 00FF0616 8101 05".Replace(" ", ""));
        Assert.Equal((byte)0xFF, parsed.NotificationStatus);
        Assert.Equal((byte)0x06, parsed.NotificationType);
        Assert.Equal((byte)0x16, parsed.NotificationEvent);
        Assert.Equal((byte)5, parsed.SequenceNumber);
        Assert.Equal(new byte[] { 0x01 }, parsed.RawEventParameters);
        Assert.Equal(1, parsed.EventParameters); // enum value
        Assert.Throws<ArgumentException>(() => new NotificationReport(notificationType: 6));
    }

    [Fact]
    public void Door_state_with_tilt_enum_sets_extended_value_and_synthetic_values()
    {
        var updates = CcTest.Parse<NotificationReport>("7105000000FF06160101").GetValues().ToList();
        var values = updates.ToDictionary(u => u.Id, u => u.Value);
        Assert.Equal(0x1601, values[DoorState]);
        Assert.Equal(0x02, values[NotificationCc.OpeningState()]);
        Assert.Equal(0x16, values[NotificationCc.DoorStateSimple()]);
        Assert.Equal(0x01, values[NotificationCc.DoorTiltState()]);
        Assert.True(updates.Single(u => u.Id == NotificationCc.OpeningState()).Metadata!.States!.ContainsKey(2));

        // Without parameters, the state itself; closed is 0x17 and opening state 0.
        Assert.Equal(0x16, CcTest.Values(CcTest.Parse<NotificationReport>("7105000000FF061600"))[DoorState]);
        var closed = CcTest.Values(CcTest.Parse<NotificationReport>("7105000000FF061700"));
        Assert.Equal(0x17, closed[DoorState]);
        Assert.Equal(0x00, closed[NotificationCc.OpeningState()]);
        Assert.False(closed.ContainsKey(NotificationCc.DoorTiltState())); // only once a tilt was seen
    }

    [Fact]
    public void Tilt_value_is_only_updated_once_created()
    {
        var view = new FakeView();
        var closed = CcTest.Parse<NotificationReport>("7105000000FF061700");
        Assert.DoesNotContain(closed.ResolveValues(view, 8), u => u.Id == NotificationCc.DoorTiltState());
        view.Metadata[NotificationCc.DoorTiltState()] = NotificationCc.DoorTiltStateMetadata;
        Assert.Contains(closed.ResolveValues(view, 8), u => u.Id == NotificationCc.DoorTiltState() && Equals(u.Value, 0));
    }

    [Fact]
    public void Enum_replace_behavior_stores_the_enum_value()
    {
        // Water Valve / Valve operation status has a single state with an enum: the enum replaces the state.
        var values = CcTest.Values(CcTest.Parse<NotificationReport>("7105000000FF0F010101"));
        Assert.Equal(1, values[NotificationCc.NotificationVariable("Water Valve", "Valve operation status")]);
        values = CcTest.Values(CcTest.Parse<NotificationReport>("7105000000FF0F010100"));
        Assert.Equal(0, values[NotificationCc.NotificationVariable("Water Valve", "Valve operation status")]);
    }

    [Fact]
    public void Enum_default_is_used_when_the_parameter_is_missing()
    {
        // Water Alarm (0x05) / Water flow alarm (0x06) has default 0x01 "No data".
        var report = CcTest.Parse<NotificationReport>("7105000000FF050600");
        Assert.Equal(1, report.EventParameters);
    }

    [Fact]
    public void Event_is_raised_with_parameters_and_idles_related_variables()
    {
        // Access Control / Keypad unlock operation with only a user ID
        var report = CcTest.Parse<NotificationReport>("7105000000FF06060105");
        var user = Assert.IsType<Dictionary<string, long>>(report.EventParameters);
        Assert.Equal(5, user["userId"]);

        var updates = report.GetValues().ToList();
        var ev = Assert.Single(updates, u => u.IsEvent);
        Assert.Equal(NotificationCc.NotificationEvent("Access Control", 0x06), ev.Id);
        Assert.True(ev.Metadata!.Stateless);
        var args = Assert.IsType<NotificationEventArgs>(ev.Value);
        Assert.Equal("Keypad unlock operation", args.EventLabel);
        Assert.Equal("Access Control", args.Label);

        // Stateless: the related "Lock state" is idled unconditionally; with a view only when it is jammed.
        Assert.Contains(updates, u => u.Id == LockState && Equals(u.Value, 0));
        var view = new FakeView();
        Assert.DoesNotContain(report.ResolveValues(view, 8), u => u.Id == LockState);
        view.Values[LockState] = 0x0B;
        Assert.Contains(report.ResolveValues(view, 8), u => u.Id == LockState && Equals(u.Value, 0));
    }

    [Fact]
    public void Lock_events_update_door_lock_and_lock_when_supported()
    {
        var report = CcTest.Parse<NotificationReport>("7105000000FF060100"); // manual lock operation
        Assert.DoesNotContain(report.GetValues(), u => u.Id.CommandClass != CommandClasses.Notification);
        var view = new FakeView();
        view.Supported.Add(CommandClasses.DoorLock);
        view.Supported.Add(CommandClasses.Lock);
        var values = report.ResolveValues(view, 8).ToDictionary(u => u.Id, u => u.Value);
        Assert.Equal(0xFF, values[new ValueId(CommandClasses.DoorLock, 0, "currentMode")]);
        Assert.Equal(true, values[new ValueId(CommandClasses.Lock, 0, "locked")]);
    }

    [Fact]
    public void Nested_cc_parameters_are_parsed_or_kept_as_bytes()
    {
        // Truncated User Code report: the user ID is the first payload byte.
        var report = CcTest.Parse<NotificationReport>("7105000000FF0606036303 07".Replace(" ", ""));
        Assert.Equal(7L, Assert.IsType<Dictionary<string, long>>(report.EventParameters)["userId"]);
        // A nested Binary Switch report parses into the CC.
        report = CcTest.Parse<NotificationReport>("7105000000FF060603 2503FF".Replace(" ", ""));
        Assert.IsType<BinarySwitchReport>(report.EventParameters);
        // Garbage stays as bytes
        report = CcTest.Parse<NotificationReport>("7105000000FF060602F5F5");
        Assert.Equal(new byte[] { 0xF5, 0xF5 }, report.EventParameters);
    }

    [Fact]
    public void Value_and_duration_parameters()
    {
        // Access Control / Lock operation with User Code (0x21) carries "user ID"
        var report = CcTest.Parse<NotificationReport>("7105000000FF0621020102");
        Assert.Equal(0x0102L, Assert.IsType<Dictionary<string, long>>(report.EventParameters)["user ID"]);
        // More than 6 bytes is discarded instead of crashing
        Assert.NotNull(CcTest.Parse<UnknownCommand>("7105000000FF0621070000000000000001").Reason);
        // Access Control / 0x42 carries a duration
        report = CcTest.Parse<NotificationReport>("7105000000FF06420181");
        Assert.Equal(Duration.FromTime(TimeSpan.FromMinutes(2)), report.EventParameters);
    }

    [Fact]
    public void Idle_with_previous_value_resets_only_that_variable()
    {
        var report = CcTest.Parse<NotificationReport>("7105000000FF07000108");
        var values = NotificationValues(report.GetValues());
        Assert.Equal(0, values[MotionStatus]);
        Assert.Single(values);

        var view = new FakeView();
        view.Values[MotionStatus] = 0x07;
        Assert.Empty(NotificationValues(report.ResolveValues(view, 8)));
        view.Values[MotionStatus] = 0x08;
        Assert.Equal(0, Assert.Single(NotificationValues(report.ResolveValues(view, 8))).Value);
    }

    [Fact]
    public void Idle_without_parameters_resets_all_variables_of_the_type()
    {
        var report = CcTest.Parse<NotificationReport>("7105000000FF070000");
        var unknown = NotificationCc.UnknownNotificationVariable("Home Security");
        var view = new FakeView();
        view.Values[MotionStatus] = 0x08;
        view.Values[unknown] = 0x55;
        var values = NotificationValues(report.ResolveValues(view, 8));
        Assert.Equal(0, values[MotionStatus]);
        Assert.Equal(0, values[unknown]);
        Assert.Equal(2, values.Count);

        // Stateless: every idle-able variable of Home Security goes idle.
        Assert.Contains(MotionStatus, CcTest.Values(report).Keys);
    }

    [Fact]
    public void Unknown_events_and_types_go_to_unknown_values()
    {
        var values = CcTest.Parse<NotificationReport>("7105000000FF04FE00").GetValues().ToList();
        Assert.Equal(0, values.Single(v => v.Id == NotificationCc.AlarmType()).Value);
        var bucket = Assert.Single(values, v => v.Id.Property != "alarmType" && v.Id.Property != "alarmLevel");
        Assert.Equal(NotificationCc.UnknownNotificationVariable("Heat Alarm"), bucket.Id);
        Assert.Equal(0xFE, bucket.Value);
        Assert.Equal("Heat Alarm: Unknown value", bucket.Metadata!.Label);

        var unknownType = Assert.Single(CcTest.Parse<NotificationReport>("7105000000FF300100").GetValues(), v => v.Id.Property.StartsWith("UNKNOWN", StringComparison.Ordinal));
        Assert.Equal(new ValueId(CommandClasses.Notification, 0, "UNKNOWN_0x30"), unknownType.Id);
        Assert.Equal(1, unknownType.Value);
        Assert.Equal("Unknown notification (0x30)", unknownType.Metadata!.Label);
    }

    [Fact]
    public void V1_alarm_frames_matching_supported_events_are_reinterpreted_from_version_2()
    {
        var report = CcTest.Parse<NotificationReport>("71050708"); // alarmType 7 (Home Security), level 8 (motion)
        var view = new FakeView();
        view.Values[NotificationCc.SupportedNotificationTypes()] = new List<int> { 7 };
        view.Values[NotificationCc.SupportedNotificationEvents(7)] = new List<int> { 8 };
        var values = report.ResolveValues(view, 2).ToDictionary(u => u.Id, u => u.Value);
        Assert.Equal(8, values[MotionStatus]);
        Assert.False(values.ContainsKey(NotificationCc.AlarmType()));
        // Version 1: stays an alarm
        values = report.ResolveValues(view, 1).ToDictionary(u => u.Id, u => u.Value);
        Assert.Equal(7, values[NotificationCc.AlarmType()]);
        Assert.False(values.ContainsKey(MotionStatus));
    }

    [Fact]
    public void Truncated_reports_are_unknown()
    {
        Assert.NotNull(CcTest.Parse<UnknownCommand>("710500").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("7105000000FF060602F5").Reason); // 2 params announced, 1 sent
        Assert.NotNull(CcTest.Parse<UnknownCommand>("7105000000FF060680").Reason); // sequence number missing
        Assert.NotNull(CcTest.Parse<UnknownCommand>("710800").Reason); // empty bitmask
    }

    [Fact]
    public void Supported_report()
    {
        var report = CcTest.Parse<NotificationSupportedReport>("7108810E");
        Assert.True(report.SupportsV1Alarm);
        Assert.Equal([1, 2, 3], report.SupportedNotificationTypes);
        Assert.Equal("7108810E", CcTest.Hex(new NotificationSupportedReport(true, [1, 2, 3])));
        Assert.Equal("7108024040", CcTest.Hex(new NotificationSupportedReport(false, [6, 14])));
        var values = CcTest.Values(report);
        Assert.Equal(true, values[NotificationCc.SupportsV1Alarm()]);
        Assert.Equal("7107", CcTest.Hex(new NotificationSupportedGet()));
        Assert.True(new NotificationSupportedGet().IsExpectedReport(report));
    }

    [Fact]
    public void Event_supported_report_and_metadata()
    {
        Assert.Equal("710106", CcTest.Hex(new NotificationEventSupportedGet(6)));
        Assert.Equal((byte)6, CcTest.Parse<NotificationEventSupportedGet>("710106").NotificationType);

        var report = CcTest.Parse<NotificationEventSupportedReport>("7102060300 00C0".Replace(" ", ""));
        Assert.Equal([0x16, 0x17], report.SupportedEvents);
        Assert.Equal("710206030000C0", CcTest.Hex(new NotificationEventSupportedReport(6, [0x16, 0x17])));
        Assert.Equal(new List<int> { 0x16, 0x17 }, CcTest.Values(report)[NotificationCc.SupportedNotificationEvents(6)]);

        var (id, meta) = Assert.Single(report.GetMetadata());
        Assert.Equal(DoorState, id);
        Assert.Equal(new Dictionary<long, string>
        {
            [0x16] = "Window/door is open",
            [0x17] = "Window/door is closed",
            [0x1600] = "Window/door is open in regular position",
            [0x1601] = "Window/door is open in tilt position",
        }, meta.States);

        // Water Valve / valve operation status: the enum replaces the state (from zwave-js notificationEnums.test.ts).
        var valve = CcTest.Parse<NotificationEventSupportedReport>("71020F0102");
        Assert.Equal(new Dictionary<long, string> { [0] = "Off / Closed", [1] = "On / Open" }, Assert.Single(valve.GetMetadata()).Metadata.States);

        Assert.Empty(CcTest.Parse<NotificationEventSupportedReport>("71020600").SupportedEvents);
        Assert.Empty(CcTest.Parse<NotificationEventSupportedReport>("710206").SupportedEvents);
        Assert.Equal("71020600", CcTest.Hex(new NotificationEventSupportedReport(6, [])));
        Assert.Equal(new ValueId(CommandClasses.Notification, 0, "UNKNOWN_0x30"),
            Assert.Single(new NotificationEventSupportedReport(0x30, [1]).GetMetadata()).Id);
    }

    [Fact]
    public void Idle_metadata_includes_idle_state()
    {
        var motion = CcTest.Parse<NotificationEventSupportedReport>("7102070100"); // Home Security, 1 byte mask 0x00
        Assert.Empty(motion.SupportedEvents);
        var report = new NotificationEventSupportedReport(7, [0x07, 0x08]);
        var states = Assert.Single(report.GetMetadata()).Metadata.States!;
        Assert.Equal("idle", states[0]);
        Assert.Equal(3, states.Count);
    }

    [Fact]
    public void Poll_and_set_value_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.Notification)!;
        Assert.Equal(8, def.ImplementedVersion);
        Assert.Null(def.SetValue);
        var get = Assert.IsType<NotificationGet>(def.PollValue!(DoorState));
        Assert.Equal((byte)6, get.NotificationType);
        Assert.IsType<NotificationGet>(def.PollValue(NotificationCc.OpeningState(1)));
        Assert.Null(def.PollValue(NotificationCc.AlarmType()));
        Assert.Null(def.PollValue(NotificationCc.SupportedNotificationEvents(6)));
    }

    [Fact]
    public void Manual_idle_and_refresh_policy()
    {
        var view = new FakeView();
        view.Values[MotionStatus] = 8;
        Assert.Equal(0, Assert.Single(NotificationCc.ManuallyIdleNotificationValue(view, MotionStatus)).Value);
        Assert.Empty(NotificationCc.ManuallyIdleNotificationValue(view, 7, 7));
        view.Values[DoorState] = 0x16;
        Assert.Empty(NotificationCc.ManuallyIdleNotificationValue(view, DoorState)); // door state cannot idle

        var now = DateTimeOffset.FromUnixTimeMilliseconds(100_000_000);
        Assert.False(NotificationCc.ShouldRefreshValues("push", null, now));
        Assert.True(NotificationCc.ShouldRefreshValues("pull", null, now));
        Assert.False(NotificationCc.ShouldRefreshValues("pull", now.ToUnixTimeMilliseconds() - 1000, now));
        Assert.True(NotificationCc.ShouldRefreshValues("pull", now.ToUnixTimeMilliseconds() - 7 * 3600_000L, now));
    }

    [Fact]
    public void Tables_lookups()
    {
        Assert.Equal("Access Control", NotificationTables.GetName(6));
        Assert.Equal("Unknown (0x30)", NotificationTables.GetName(0x30));
        Assert.Equal("Window/door is open", NotificationTables.GetValueName(6, 0x16));
        var lockJammed = NotificationTables.Get(6)!.GetValue(0x0B)!;
        Assert.True(lockJammed.IsState);
        Assert.Equal("Lock state", lockJammed.VariableName);
        Assert.True(lockJammed.Idle);
        Assert.Equal([0x0B, 0x10, 0x11], NotificationTables.Get(6)!.GetValue(0x06)!.IdleVariables);
        Assert.Equal(22, NotificationTables.All.Count);
    }

    [Fact]
    public async Task Interview_v3_push_node()
    {
        var ctx = new FakeInterviewContext(3, sent => sent switch
        {
            NotificationSupportedGet => CcTest.Parse<NotificationSupportedReport>("71080140"), // type 6
            NotificationEventSupportedGet => CcTest.Parse<NotificationEventSupportedReport>("710206030008C0"), // 0x0B, 0x16, 0x17
            NotificationGet { NotificationEvent: 0x0B } => CcTest.Parse<NotificationReport>("7105000000FF060B00"), // lock jammed
            NotificationGet => CcTest.Parse<NotificationReport>("7105000000FF06FE00"),
            _ => null,
        });
        ctx.SupportedCcs.Add(CommandClasses.Association);
        Assert.True((await NotificationCc.Definition.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);

        Assert.Equal("push", ctx.Values[NotificationCc.NotificationMode()]);
        Assert.Equal(0, ctx.Values[LockState]); // idled by the 0xFE answer
        Assert.Null(ctx.Values.GetValueOrDefault(NotificationCc.UnknownNotificationVariable("Access Control")));
        Assert.False(ctx.Values.ContainsKey(DoorState)); // door state has no idle state
        Assert.True(ctx.Metadata.ContainsKey(NotificationCc.OpeningState()));
        Assert.True(ctx.Metadata.ContainsKey(DoorState));
        Assert.True(ctx.Values.ContainsKey(NotificationCc.LastRefresh()));
        // Like zwave-js, the zeroed alarm bytes of V2+ reports are stored as alarmType/alarmLevel 0.
        Assert.Equal(0, ctx.Values[NotificationCc.AlarmType()]);
        // Set (mode test), Get, Get (refresh), Set (enable)
        Assert.Equal(["NotificationSupportedGet", "NotificationEventSupportedGet", "NotificationSet", "NotificationGet", "NotificationGet", "NotificationSet"],
            ctx.Sent.Select(c => c.GetType().Name));
    }

    [Fact]
    public async Task Interview_pull_without_association_and_v1()
    {
        var ctx = new FakeInterviewContext(2, sent => sent switch
        {
            NotificationSupportedGet => CcTest.Parse<NotificationSupportedReport>("71088180"), // V1 alarm + type 7
            NotificationGet => CcTest.Parse<NotificationReport>("7105000000FF070000"),
            _ => null,
        });
        Assert.True((await NotificationCc.Definition.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.Equal("pull", ctx.Values[NotificationCc.NotificationMode()]);
        Assert.True(ctx.Metadata.ContainsKey(NotificationCc.AlarmType()));
        Assert.DoesNotContain(ctx.Sent, c => c is NotificationSet);

        var v1 = new FakeInterviewContext(1, _ => null);
        Assert.True((await NotificationCc.Definition.Interviewer!.InterviewAsync(v1, default)).IsSuccess);
        Assert.Empty(v1.Sent);
        Assert.True(v1.Metadata.ContainsKey(NotificationCc.AlarmLevel()));

        var timeout = new FakeInterviewContext(2, _ => null);
        Assert.True((await NotificationCc.Definition.Interviewer!.InterviewAsync(timeout, default)).IsSuccess);
        Assert.False(timeout.Metadata.ContainsKey(NotificationCc.AlarmType()));
    }

    [Fact]
    public void Undefined_enum_values_are_ignored()
    {
        // "Replace": the enum value would be the state, so the report says nothing.
        var valve = CcTest.Parse<NotificationReport>("7105000000FF0F010105");
        Assert.Empty(NotificationValues(valve.ResolveValues(new FakeView(), 8)));
        // "Extend": the state itself is still valid.
        var door = NotificationValues(CcTest.Parse<NotificationReport>("7105000000FF06160105").ResolveValues(new FakeView(), 8));
        Assert.Equal(0x16, door[DoorState]);
        Assert.Equal(0x01, door[NotificationCc.OpeningState()]);
    }

    [Fact]
    public void An_unknown_version_counts_as_the_implemented_one()
    {
        var unknown = CcTest.Parse<NotificationReport>("7105000000FF300100").ResolveValues(new FakeView(), 0);
        Assert.NotNull(unknown.Single(u => u.Id == NotificationCc.UnknownNotificationType(0x30)).Metadata);
        var view = new FakeView();
        view.Values[NotificationCc.SupportedNotificationTypes()] = new List<int> { 7 };
        view.Values[NotificationCc.SupportedNotificationEvents(7)] = new List<int> { 8 };
        Assert.Contains(CcTest.Parse<NotificationReport>("71050708").ResolveValues(view, 0), u => u.Id == MotionStatus);
    }

    [Fact]
    public void An_unknown_event_in_an_answer_means_idle()
    {
        var answer = CcTest.Parse<NotificationReport>("7105000000FF07FE00").AsGetResponse();
        Assert.Equal((byte)0, answer.NotificationEvent);
        Assert.Equal((ushort)2, answer.NodeId);
        var view = new FakeView();
        view.Values[MotionStatus] = 8;
        Assert.Equal(0, Assert.Single(NotificationValues(answer.ResolveValues(view, 8))).Value);
        var motion = CcTest.Parse<NotificationReport>("7105000000FF070800");
        Assert.Same(motion, motion.AsGetResponse());
    }

    [Theory]
    [InlineData(new byte[] { 0x05 }, "push")]
    [InlineData(new byte[] { 0x01 }, "pull")]
    public async Task Interview_takes_the_mode_from_the_association_groups(byte[] issued, string expected)
    {
        var ctx = new FakeInterviewContext(3, sent => sent switch
        {
            NotificationSupportedGet => CcTest.Parse<NotificationSupportedReport>("71080140"),
            NotificationEventSupportedGet => CcTest.Parse<NotificationEventSupportedReport>("710206030008C0"),
            _ => null,
        });
        ctx.SupportedCcs.Add(CommandClasses.Association);
        ctx.Values[CL.DeviceProtocols.Protocols.ZWave.Cc.Management.AssociationCc.GroupCount()] = 1;
        ctx.Values[CL.DeviceProtocols.Protocols.ZWave.Cc.Management.AssociationGroupInfoCc.IssuedCommands(1)] =
            new Dictionary<CommandClasses, IReadOnlyList<byte>> { [CommandClasses.Notification] = issued };
        Assert.True((await NotificationCc.Definition.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.Equal(expected, ctx.Values[NotificationCc.NotificationMode()]);
        Assert.Equal(expected == "push" ? 1 : 0, ctx.Sent.Count(c => c is NotificationSet)); // no test, only the final enable
    }

    /// <summary>The updates without the alarm bytes (stored as 0 by V2+ reports), as a dictionary.</summary>
    private static Dictionary<ValueId, object?> NotificationValues(IEnumerable<ValueUpdate> updates) =>
        updates.Where(u => u.Id.Property is not ("alarmType" or "alarmLevel")).ToDictionary(u => u.Id, u => u.Value);

    private sealed class FakeView : INotificationValueView
    {
        public Dictionary<ValueId, object?> Values { get; } = [];
        public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];
        public HashSet<CommandClasses> Supported { get; } = [];
        public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);
        public ValueMetadata? GetMetadata(ValueId id) => Metadata.GetValueOrDefault(id);
        public bool SupportsCc(CommandClasses cc) => Supported.Contains(cc);
    }

    private sealed class FakeInterviewContext(byte version, Func<CommandClass, CommandClass?> respond) : ICcInterviewContext
    {
        public Dictionary<ValueId, object?> Values { get; } = [];
        public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];
        public HashSet<CommandClasses> SupportedCcs { get; } = [];
        public List<CommandClass> Sent { get; } = [];
        public ushort NodeId => 2;
        public byte EndpointIndex => 0;
        public CommandClasses CommandClass => CommandClasses.Notification;
        public byte Version => version;
        public CcContext CcContext { get; } = CcTest.Context(version);
        public bool IsListeningOrFlirs => true;
        public IReadOnlyList<byte> EndpointIndexes => [];
        public bool Supports(CommandClasses cc) => SupportedCcs.Contains(cc);
        public bool Controls(CommandClasses cc) => false;
        public byte VersionOf(CommandClasses cc) => 1;

        public Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken)
        {
            Sent.Add(command);
            return Task.FromResult(Result.Success());
        }

        public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass
        {
            Sent.Add(get);
            if (respond(get) is TReport report && get.IsExpectedReport(report))
            {
                foreach (var v in report.GetValues())
                {
                    Values[v.Id] = v.Value;
                    if (v.Metadata is not null) Metadata[v.Id] = v.Metadata;
                }
                return Task.FromResult(Result<TReport>.Success(report));
            }
            return Task.FromResult(Result<TReport>.Failure(Error.Timeout("timeout", "No response")));
        }

        public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);
        public void SetValue(ValueId id, object? value) => Values[id] = value;
        public void SetMetadata(ValueId id, ValueMetadata metadata) => Metadata[id] = metadata;
        public void SetSupported(CommandClasses cc, bool supported) { }
        public void SetVersion(CommandClasses cc, byte version) { }
        public void Log(string message) { }
    }
}
