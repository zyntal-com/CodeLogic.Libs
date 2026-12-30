using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Spec-derived vectors (zwave-js has no byte-level tests for this CC).
public class AlarmSensorCcTests
{
    [Fact]
    public void Get_matches_the_requested_type()
    {
        Assert.Equal("9C01FF", CcTest.Hex(new AlarmSensorGet()));
        Assert.Equal("9C0101", CcTest.Hex(new AlarmSensorGet(AlarmSensorType.Smoke)));
        var smoke = CcTest.Parse<AlarmSensorReport>("9C020001320000");
        Assert.True(new AlarmSensorGet().IsExpectedReport(smoke));
        Assert.True(new AlarmSensorGet(AlarmSensorType.Smoke).IsExpectedReport(smoke));
        Assert.False(new AlarmSensorGet(AlarmSensorType.Heat).IsExpectedReport(smoke));
        Assert.Equal(AlarmSensorType.Heat, CcTest.Parse<AlarmSensorGet>("9C0104").SensorType);
    }

    [Fact]
    public void Report_values_and_metadata()
    {
        var cc = CcTest.Parse<AlarmSensorReport>("9C020001" + "32" + "001E");
        Assert.Equal(AlarmSensorType.Smoke, cc.SensorType);
        Assert.True(cc.State);
        Assert.Equal(50, cc.Severity);
        Assert.Equal(30, cc.Duration);

        var values = cc.GetValues().ToDictionary(v => v.Id);
        Assert.Equal(true, values[AlarmSensorCc.State(AlarmSensorType.Smoke)].Value);
        Assert.Equal(50, values[AlarmSensorCc.Severity(AlarmSensorType.Smoke)].Value);
        Assert.Equal(30, values[AlarmSensorCc.DurationValue(AlarmSensorType.Smoke)].Value);
        Assert.Equal("1", AlarmSensorCc.State(AlarmSensorType.Smoke).PropertyKey);
        Assert.Equal("Smoke state", values[AlarmSensorCc.State(AlarmSensorType.Smoke)].Metadata!.Label);
        var severity = values[AlarmSensorCc.Severity(AlarmSensorType.Smoke)].Metadata!;
        Assert.Equal((1.0, 100.0, "%"), (severity.Min!.Value, severity.Max!.Value, severity.Unit));
        Assert.Equal("s", values[AlarmSensorCc.DurationValue(AlarmSensorType.Smoke)].Metadata!.Unit);
    }

    [Fact]
    public void Report_severity_and_duration_edge_cases()
    {
        // 0xFF: active without severity; zero duration is ignored
        var cc = CcTest.Parse<AlarmSensorReport>("9C020005FF0000");
        Assert.True(cc.State);
        Assert.Null(cc.Severity);
        Assert.Null(cc.Duration);
        Assert.Equal("Water Leak duration", cc.GetValues().Last().Metadata!.Label);

        var idle = CcTest.Parse<AlarmSensorReport>("9C020000000000");
        Assert.False(idle.State);
        Assert.Equal("9C020000000000", CcTest.Hex(idle));
        Assert.Equal("9C020001FF0000", CcTest.Hex(new AlarmSensorReport(AlarmSensorType.Smoke, true)));
    }

    [Theory]
    [InlineData("9C0205013200")] // forwarded on behalf of node 5
    [InlineData("9C0200FF320000")] // sensor type Any
    [InlineData("9C0200013200")] // too short
    public void Invalid_reports_are_unknown(string hex) => Assert.NotNull(CcTest.Parse<UnknownCommand>(hex).Reason);

    [Fact]
    public void Report_from_the_sending_node_itself_is_accepted() => Assert.True(CcTest.Parse<AlarmSensorReport>("9C020201010000").State);

    [Fact]
    public void Supported_report()
    {
        Assert.Equal("9C03", CcTest.Hex(new AlarmSensorSupportedGet()));
        var cc = CcTest.Parse<AlarmSensorSupportedReport>("9C040113");
        Assert.Equal([AlarmSensorType.GeneralPurpose, AlarmSensorType.Smoke, AlarmSensorType.Heat], cc.SupportedSensorTypes);
        Assert.Equal(new[] { 0, 1, 4 }, CcTest.Values(cc)[AlarmSensorCc.SupportedSensorTypes()]);
        Assert.Equal("9C040113", CcTest.Hex(new AlarmSensorSupportedReport([.. cc.SupportedSensorTypes, AlarmSensorType.Any])));
        Assert.True(new AlarmSensorSupportedGet().IsExpectedReport(cc));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("9C0402FF").Reason);
    }

    [Fact]
    public void Read_only_cc_has_no_set_or_poll()
    {
        var def = CcRegistry.Get(CommandClasses.AlarmSensor)!;
        Assert.Null(def.SetValue);
        Assert.Null(def.PollValue);
    }

    [Fact]
    public async Task Interview_queries_each_known_supported_type()
    {
        var ctx = new Group2InterviewFake(CommandClasses.AlarmSensor, 1, get => get switch
        {
            // Includes an invalid type (6) that must be skipped
            AlarmSensorSupportedGet => new AlarmSensorSupportedReport([AlarmSensorType.Smoke, AlarmSensorType.Heat, (AlarmSensorType)6]),
            AlarmSensorGet g => new AlarmSensorReport(g.SensorType, g.SensorType == AlarmSensorType.Heat),
            _ => null,
        });
        Assert.True((await CcRegistry.Get(CommandClasses.AlarmSensor)!.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.Equal([AlarmSensorType.Smoke, AlarmSensorType.Heat], ctx.Sent.OfType<AlarmSensorGet>().Select(g => g.SensorType));
        Assert.Equal(true, ctx.Values[AlarmSensorCc.State(AlarmSensorType.Heat)]);
        Assert.Equal(false, ctx.Values[AlarmSensorCc.State(AlarmSensorType.Smoke)]);
        Assert.Equal("unknown (0x06) severity", ctx.Metadata[AlarmSensorCc.Severity((AlarmSensorType)6)].Label);
    }

    [Fact]
    public async Task Interview_is_skipped_for_notification_v2()
    {
        var ctx = new Group2InterviewFake(CommandClasses.AlarmSensor, 1);
        ctx.Supported.Add(CommandClasses.Notification);
        ctx.Versions[CommandClasses.Notification] = 2;
        Assert.True((await CcRegistry.Get(CommandClasses.AlarmSensor)!.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.Empty(ctx.Sent);

        // Notification V1 does not list supported types: interview anyway
        ctx.Versions[CommandClasses.Notification] = 1;
        Assert.True((await CcRegistry.Get(CommandClasses.AlarmSensor)!.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.IsType<AlarmSensorSupportedGet>(Assert.Single(ctx.Sent));
    }
}
