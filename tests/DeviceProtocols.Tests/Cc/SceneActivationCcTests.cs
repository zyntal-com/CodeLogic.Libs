using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class SceneActivationCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.SceneActivation)!;

    [Fact]
    public void Set_serializes_with_and_without_duration()
    {
        // zwave-js vectors.
        Assert.Equal("2B0137FF", CcTest.Hex(new SceneActivationSet(55)));
        Assert.Equal("2B013882", CcTest.Hex(new SceneActivationSet(56, Duration.FromTime(TimeSpan.FromMinutes(3)))));
        // zwave-js encodes "1 minute" as 0x80; durations up to 127 s are encoded in seconds here.
        Assert.Equal("2B01383C", CcTest.Hex(new SceneActivationSet(56, Duration.FromTime(TimeSpan.FromMinutes(1)))));
    }

    [Fact]
    public void Set_parses_and_reports_the_scene_as_an_event()
    {
        var cc = CcTest.Parse<SceneActivationSet>("2B010F00");
        Assert.Equal(15, cc.SceneId);
        Assert.Equal(Duration.FromTime(TimeSpan.Zero), cc.DimmingDuration);
        var values = cc.GetValues().ToList();
        Assert.Equal(2, values.Count);
        Assert.True(values[0].IsEvent);
        Assert.Equal(SceneActivationCc.SceneId(), values[0].Id);
        Assert.Equal(15, values[0].Value);
        Assert.True(values[0].Metadata!.Stateless);
        Assert.Equal(SceneActivationCc.DimmingDuration(), values[1].Id);
        Assert.False(values[1].IsEvent);

        Assert.Single(CcTest.Parse<SceneActivationSet>("2B0105").GetValues());
        Assert.Equal(Duration.Default, CcTest.Parse<SceneActivationSet>("2B0105FF").DimmingDuration);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("2B0100").Reason);
        Assert.Null(CcTest.Parse<UnknownCommand>("2BFF").Reason);
    }

    [Fact]
    public void Set_value_sends_the_scene()
    {
        var options = new ValueSetOptions { TransitionDuration = Duration.FromTime(TimeSpan.FromSeconds(10)) };
        var set = Assert.IsType<SceneActivationSet>(Def.SetValue!(SceneActivationCc.SceneId(), 3, options));
        Assert.Equal("2B01030A", CcTest.Hex(set));
        Assert.Throws<ArgumentException>(() => Def.SetValue(SceneActivationCc.SceneId(), "3", ValueSetOptions.None));
        Assert.Null(Def.SetValue(SceneActivationCc.DimmingDuration(), "1s", ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(SceneActivationCc.SceneId(), 0, ValueSetOptions.None));
        Assert.Null(Def.PollValue);
    }

    [Fact]
    public void Interview_only_makes_the_writeable_values_known()
    {
        var ctx = new Group1InterviewContext(CommandClasses.SceneActivation, 1, _ => null);
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Empty(ctx.Sent);
        Assert.Equal(1, ctx.Metadata[SceneActivationCc.SceneId()].Min);
        Assert.True(ctx.Metadata.ContainsKey(SceneActivationCc.DimmingDuration()));
    }
}
