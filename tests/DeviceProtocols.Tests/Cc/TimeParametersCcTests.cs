using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Spec-derived vectors (zwave-js has no byte-level tests for this CC).
public class TimeParametersCcTests
{
    private static readonly DateTimeOffset Instant = new(2026, 12, 10, 13, 45, 30, TimeSpan.Zero);

    [Fact]
    public void Set_in_utc_and_local_time()
    {
        Assert.Equal("8B0107EA0C0A0D2D1E", CcTest.Hex(new TimeParametersSet(Instant, useLocalTime: false)));

        var local = Instant.ToLocalTime().DateTime;
        var expectedLocal = $"8B01{local.Year:X4}{local.Month:X2}{local.Day:X2}{local.Hour:X2}{local.Minute:X2}{local.Second:X2}";
        Assert.Equal(expectedLocal, CcTest.Hex(new TimeParametersSet(Instant, useLocalTime: true)));

        // Undecided: UTC when the node supports Time CC V2, local time otherwise
        Assert.Equal("8B0107EA0C0A0D2D1E", CcTest.Hex(new TimeParametersSet(Instant), version: 2));
        Assert.Equal(expectedLocal, CcTest.Hex(new TimeParametersSet(Instant), version: 1));

        Assert.Equal(Instant, CcTest.Parse<TimeParametersSet>("8B0107EA0C0A0D2D1E", version: 2).DateAndTime);
    }

    [Fact]
    public void Get_and_report()
    {
        Assert.Equal("8B02", CcTest.Hex(new TimeParametersGet()));
        var report = CcTest.Parse<TimeParametersReport>("8B0307EA0C0A0D2D1E", version: 2);
        Assert.Equal(Instant, report.DateAndTime);
        Assert.True(new TimeParametersGet().IsExpectedReport(report));
        var value = Assert.Single(report.GetValues());
        Assert.Equal(TimeParametersCc.DateAndTime(), value.Id);
        Assert.Equal(Instant, value.Value);
        Assert.Equal("Date and Time", value.Metadata!.Label);
        Assert.Equal("8B0307EA0C0A0D2D1E", CcTest.Hex(report, version: 2));
    }

    [Theory]
    [InlineData("8B0307EA0D0A0D2D1E")] // month 13
    [InlineData("8B0307EA0C0A182D1E")] // hour 24
    [InlineData("8B0307EA0C0A0D2D")] // too short
    public void Invalid_reports_are_unknown(string hex) => Assert.NotNull(CcTest.Parse<UnknownCommand>(hex).Reason);

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.TimeParameters)!;
        var set = Assert.IsType<TimeParametersSet>(def.SetValue!(TimeParametersCc.DateAndTime(), Instant, ValueSetOptions.None));
        Assert.Equal(Instant, set.DateAndTime);
        Assert.Null(set.UseLocalTime);
        var fromDateTime = Assert.IsType<TimeParametersSet>(def.SetValue(TimeParametersCc.DateAndTime(), Instant.UtcDateTime, ValueSetOptions.None));
        Assert.Equal(Instant, fromDateTime.DateAndTime);
        Assert.Throws<ArgumentException>(() => def.SetValue(TimeParametersCc.DateAndTime(), "now", ValueSetOptions.None));
        Assert.IsType<TimeParametersGet>(def.PollValue!(TimeParametersCc.DateAndTime()));
    }

    [Theory]
    [InlineData(0, false, false, true)] // no Time CC
    [InlineData(1, false, true, true)] // supports Time CC V1 only
    [InlineData(1, true, false, false)] // controls Time CC: can ask for the time zone
    [InlineData(2, false, true, false)] // supports Time CC V2: we tell it the time zone
    public void Local_time_rule(byte version, bool controls, bool supports, bool expected) =>
        Assert.Equal(expected, TimeParametersCc.ShouldUseLocalTime(version, controls, supports));

    [Fact]
    public async Task Interview_sets_the_time()
    {
        var ctx = new Group2InterviewFake(CommandClasses.TimeParameters, 1);
        ctx.Supported.Add(CommandClasses.Time);
        ctx.Versions[CommandClasses.Time] = 2;
        Assert.True((await CcRegistry.Get(CommandClasses.TimeParameters)!.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        var set = Assert.IsType<TimeParametersSet>(Assert.Single(ctx.Sent));
        Assert.False(set.UseLocalTime);
        Assert.True(Math.Abs((set.DateAndTime - DateTimeOffset.Now).TotalMinutes) < 1);
    }

    [Fact]
    public void Nodes_without_time_cc_version_2_report_local_time()
    {
        var local = Instant.ToLocalTime().DateTime;
        var hex = $"8B03{local.Year:X4}{local.Month:X2}{local.Day:X2}{local.Hour:X2}{local.Minute:X2}{local.Second:X2}";
        var report = CcTest.Parse<TimeParametersReport>(hex, version: 1);
        Assert.Equal(Instant, report.DateAndTime);
        Assert.Equal(hex, CcTest.Hex(report, version: 1));
        Assert.Equal(Instant, CcTest.Parse<TimeParametersSet>("8B01" + hex[4..], version: 1).DateAndTime);
    }
}
