using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class ClimateControlScheduleCcTests
{
    private static readonly string Unused7 = string.Concat(Enumerable.Repeat("00007F", 7));

    [Fact]
    public void Set_pads_to_nine_switchpoints()
    {
        var set = new ClimateControlScheduleSet(1,
        [
            new Switchpoint(6, 0, SetbackState.FromKelvin(1)),
            new Switchpoint(8, 30, SetbackState.FromSpecial(SetbackSpecialState.EnergySaving)),
        ]);
        Assert.Equal("460101" + "06000A" + "081E7A" + Unused7, CcTest.Hex(set));

        var parsed = CcTest.Parse<ClimateControlScheduleSet>("460101" + "06000A" + "081E7A" + Unused7);
        Assert.Equal(1, parsed.Weekday);
        Assert.Equal(2, parsed.SwitchPoints.Count);
        Assert.Equal(new Switchpoint(8, 30, SetbackState.FromSpecial(SetbackSpecialState.EnergySaving)), parsed.SwitchPoints[1]);

        // A switchpoint without a state cannot be encoded.
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new ClimateControlScheduleSet(1, [new Switchpoint(1, 1, null)])));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("460101" + "06000A").Reason);
    }

    [Fact]
    public void Get_and_report()
    {
        var get = new ClimateControlScheduleGet(7);
        Assert.Equal("460207", CcTest.Hex(get));
        Assert.Equal(7, CcTest.Parse<ClimateControlScheduleGet>("46020F").Weekday);

        var hex = "460307" + "1F7F14" + Unused7 + "00007F";
        var report = CcTest.Parse<ClimateControlScheduleReport>(hex);
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal(7, report.Weekday);
        var point = Assert.Single(report.Schedule);
        Assert.Equal(new Switchpoint(31, 63, SetbackState.FromKelvin(2)), point); // hour/minute are masked
        var update = report.GetValues().Single();
        Assert.Equal(ClimateControlScheduleCc.Schedule(7), update.Id);
        Assert.Equal("Schedule (Sunday)", update.Metadata!.Label);
        Assert.Same(report.Schedule, update.Value);
    }

    [Fact]
    public void Changed_get_and_report()
    {
        Assert.Equal("4604", CcTest.Hex(new ClimateControlScheduleChangedGet()));
        var report = CcTest.Parse<ClimateControlScheduleChangedReport>("460542");
        Assert.Equal(0x42, report.ChangeCounter);
        Assert.True(new ClimateControlScheduleChangedGet().IsExpectedReport(report));
        Assert.Empty(report.GetValues());
        Assert.Equal("460542", CcTest.Hex(report));
    }

    [Fact]
    public void Override_set_get_and_report()
    {
        Assert.Equal("46060279", CcTest.Hex(new ClimateControlScheduleOverrideSet(2, SetbackState.FromSpecial(SetbackSpecialState.FrostProtection))));
        Assert.Equal(-1.5, CcTest.Parse<ClimateControlScheduleOverrideSet>("460601F1").OverrideState.Kelvin);
        Assert.Equal("4607", CcTest.Hex(new ClimateControlScheduleOverrideGet()));

        var report = CcTest.Parse<ClimateControlScheduleOverrideReport>("460801F1");
        Assert.True(new ClimateControlScheduleOverrideGet().IsExpectedReport(report));
        var values = CcTest.Values(report);
        Assert.Equal(1, values[ClimateControlScheduleCc.OverrideType()]);
        Assert.Equal(-1.5, values[ClimateControlScheduleCc.OverrideState()]);
        Assert.Equal("Energy Saving", CcTest.Values(CcTest.Parse<ClimateControlScheduleOverrideReport>("4608027A"))[ClimateControlScheduleCc.OverrideState()]);
        Assert.Equal("460801F1", CcTest.Hex(report));
    }

    [Fact]
    public void Has_no_interview_or_value_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.ClimateControlSchedule)!;
        Assert.Equal(1, def.ImplementedVersion);
        Assert.Null(def.Interviewer);
        Assert.Null(def.SetValue);
        Assert.Null(def.PollValue);
    }
}
