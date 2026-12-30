using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Byte vectors from zwave-js packages/zwave-js/src/lib/test/cc/LanguageCC.test.ts.
public class LanguageCcTests
{
    [Fact]
    public void Get_serializes() => Assert.Equal("8902", CcTest.Hex(new LanguageGet()));

    [Fact]
    public void Set_serializes_with_and_without_country()
    {
        Assert.Equal("8901646575", CcTest.Hex(new LanguageSet("deu")));
        Assert.Equal("89016465754445", CcTest.Hex(new LanguageSet("deu", "DE")));
        Assert.Throws<ArgumentException>(() => new LanguageSet("DEU"));
        Assert.Throws<ArgumentException>(() => new LanguageSet("de"));
        Assert.Throws<ArgumentException>(() => new LanguageSet("deu", "de"));
        var parsed = CcTest.Parse<LanguageSet>("89016465754445");
        Assert.Equal(("deu", "DE"), (parsed.Language, parsed.Country));
    }

    [Fact]
    public void Report_without_country()
    {
        var cc = CcTest.Parse<LanguageReport>("8903646575");
        Assert.Equal("deu", cc.Language);
        Assert.Null(cc.Country);
        var value = Assert.Single(cc.GetValues());
        Assert.Equal(LanguageCc.Language(), value.Id);
        Assert.False(value.Metadata!.Writeable);
    }

    [Fact]
    public void Report_with_country()
    {
        var cc = CcTest.Parse<LanguageReport>("89036465754445");
        Assert.Equal("deu", cc.Language);
        Assert.Equal("DE", cc.Country);
        Assert.Equal("DE", CcTest.Values(cc)[LanguageCc.Country()]);
        Assert.True(new LanguageGet().IsExpectedReport(cc));
        Assert.Equal("89036465754445", CcTest.Hex(cc));
    }

    [Theory]
    [InlineData("8903444555")] // uppercase language
    [InlineData("89036465756465")] // lowercase country
    [InlineData("89036465")] // too short
    public void Invalid_reports_are_unknown(string hex) => Assert.NotNull(CcTest.Parse<UnknownCommand>(hex).Reason);

    [Fact]
    public void Control_characters_are_stripped() => Assert.Equal("de", CcTest.Parse<LanguageReport>("8903646500").Language);

    [Fact]
    public void Unsupported_command_is_unknown() => CcTest.Parse<UnknownCommand>("89FF");

    [Fact]
    public async Task Interview_and_no_set_value_api()
    {
        var def = CcRegistry.Get(CommandClasses.Language)!;
        Assert.Null(def.SetValue);
        var ctx = new Group2InterviewFake(CommandClasses.Language, 1, _ => new LanguageReport("eng", "GB"));
        Assert.True((await def.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.Equal("eng", ctx.Values[LanguageCc.Language()]);
        Assert.Contains("eng-GB", ctx.LogLines.Last());
    }
}
