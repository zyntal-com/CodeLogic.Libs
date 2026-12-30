using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Bytes from the tables of the Z-Wave specification, Release 2024A, sections 2.2.45 and 2.2.46.
public class HrvCcTests
{
    private static Task<CodeLogic.Core.Results.Result> Interview(CcDefinition def, Sg2InterviewContext ctx) =>
        def.Interviewer!.InterviewAsync(ctx, CancellationToken.None);

    [Fact]
    public void Status_commands()
    {
        Assert.Equal("370104", CcTest.Hex(new HrvStatusGet(4)));
        Assert.Equal("3703", CcTest.Hex(new HrvStatusSupportedGet()));

        var report = CcTest.Parse<HrvStatusReport>("37020022FF9C"); // precision 1, °C, 2 bytes: -10.0
        Assert.Equal(-10, report.Reading);
        var value = report.GetValues().Single();
        Assert.Equal(HrvStatusCc.StatusValue(0), value.Id);
        Assert.Equal("°C", value.Metadata!.Unit);
        Assert.Equal("Outdoor air temperature", value.Metadata.Label);
        Assert.True(new HrvStatusGet(0).IsExpectedReport(report));
        Assert.False(new HrvStatusGet(1).IsExpectedReport(report));

        Assert.Equal("°F", CcTest.Parse<HrvStatusReport>("3702040946").GetValues().Single().Metadata!.Unit);
        Assert.Equal("%", CcTest.Parse<HrvStatusReport>("3702060164").GetValues().Single().Metadata!.Unit);
        Assert.Equal("37020522019B", CcTest.Hex(new HrvStatusReport(5, 41.1)));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("370200").Reason);

        Assert.Equal([0, 4, 6], CcTest.Parse<HrvStatusSupportedReport>("370451").Parameters);
        Assert.Equal("370451", CcTest.Hex(new HrvStatusSupportedReport([0, 4, 6])));
    }

    [Fact]
    public async Task Status_interview_asks_only_for_what_the_device_has()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.HRVStatus, 1, c => c switch
        {
            HrvStatusSupportedGet => "370450",
            HrvStatusGet { Parameter: 4 } => "3702040115",
            HrvStatusGet { Parameter: 6 } => "370206012D",
            _ => null,
        });
        Assert.True((await Interview(HrvStatusCc.Definition, ctx)).IsSuccess);
        Assert.Equal(3, ctx.Sent.Count);
        Assert.Equal(21d, ctx.Values[HrvStatusCc.StatusValue(4)]);
        Assert.Equal(45d, ctx.Values[HrvStatusCc.StatusValue(6)]);
        Assert.Equal(6, Assert.IsType<HrvStatusGet>(HrvStatusCc.Definition.PollValue!(HrvStatusCc.StatusValue(6))).Parameter);

        Assert.True((await Interview(HrvStatusCc.Definition, new(CommandClasses.HRVStatus, 1, _ => null))).IsFailure);
    }

    [Fact]
    public void Control_commands()
    {
        Assert.Equal("390104", CcTest.Hex(new HrvControlModeSet(HrvControlCc.Manual)));
        Assert.Equal("3902", CcTest.Hex(new HrvControlModeGet()));
        Assert.Equal("3904FE", CcTest.Hex(new HrvControlBypassSet(HrvControlCc.BypassAutomatic)));
        Assert.Equal("3905", CcTest.Hex(new HrvControlBypassGet()));
        Assert.Equal("390732", CcTest.Hex(new HrvControlVentilationRateSet(50)));
        Assert.Equal("3908", CcTest.Hex(new HrvControlVentilationRateGet()));
        Assert.Equal("390A", CcTest.Hex(new HrvControlModeSupportedGet()));

        Assert.Equal(3, CcTest.Parse<HrvControlModeReport>("3903E3").Mode); // the upper bits are reserved
        Assert.Equal(50, CcTest.Parse<HrvControlVentilationRateReport>("390932").GetValues().Single().Value);
        Assert.Empty(CcTest.Parse<HrvControlVentilationRateReport>("3909FE").GetValues()); // reserved
        Assert.Equal(254, CcTest.Parse<HrvControlBypassReport>("3906FE").GetValues().Single().Value);
        Assert.Empty(CcTest.Parse<HrvControlBypassReport>("390664").GetValues()); // reserved

        var supported = CcTest.Parse<HrvControlModeSupportedReport>("390BF91F");
        Assert.Equal(HrvManualControls.BypassOpenClose | HrvManualControls.VentilationRate, supported.ManualControls);
        Assert.Equal([0, 1, 2, 3, 4], supported.SupportedModes);
        Assert.Equal("390B091F", CcTest.Hex(supported));
    }

    [Fact]
    public async Task Control_interview_and_set()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.HRVControl, 1, c => c switch
        {
            HrvControlModeSupportedGet => "390B0113", // open/close only; off, automatic, manual
            HrvControlModeGet => "390304",
            HrvControlBypassGet => "3906FF",
            _ => null,
        });
        Assert.True((await Interview(HrvControlCc.Definition, ctx)).IsSuccess);
        Assert.DoesNotContain(ctx.Sent, c => c is HrvControlVentilationRateGet);
        Assert.Equal(4, ctx.Values[HrvControlCc.Mode()]);
        Assert.Equal([0L, 1, 4], ctx.Metadata[HrvControlCc.Mode()].States!.Keys.Order());
        Assert.Equal(255, ctx.Values[HrvControlCc.Bypass()]);
        var bypass = ctx.Metadata[HrvControlCc.Bypass()];
        Assert.False(bypass.AllowManualEntry);
        Assert.Equal([0L, 255], bypass.States!.Keys.Order());

        var set = HrvControlCc.Definition.SetValue!;
        Assert.Equal("390101", CcTest.Hex(set(HrvControlCc.Mode(), 1, ValueSetOptions.None)!));
        Assert.Equal("3904FE", CcTest.Hex(set(HrvControlCc.Bypass(), 254, ValueSetOptions.None)!));
        Assert.Equal("3907FF", CcTest.Hex(set(HrvControlCc.VentilationRate(), 255, ValueSetOptions.None)!));
        Assert.Throws<ArgumentException>(() => set(HrvControlCc.Mode(), 9, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => set(HrvControlCc.Bypass(), 100, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => set(HrvControlCc.VentilationRate(), 254, ValueSetOptions.None));
        Assert.Null(set(HrvControlCc.SupportedModes(), 1, ValueSetOptions.None));
    }
}
