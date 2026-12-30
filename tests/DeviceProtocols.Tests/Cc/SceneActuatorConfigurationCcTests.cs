using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class SceneActuatorConfigurationCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.SceneActuatorConfiguration)!;

    [Fact]
    public void Get_and_Set_serialize()
    {
        // zwave-js vectors.
        Assert.Equal("2C0201", CcTest.Hex(new SceneActuatorConfigurationGet(1)));
        Assert.Equal("2C0102058000", CcTest.Hex(new SceneActuatorConfigurationSet(2, Duration.ParseSet(0x05), 0)));
        Assert.Equal("2C01020500FF", CcTest.Hex(new SceneActuatorConfigurationSet(2, Duration.ParseSet(0x05))));
        Assert.Throws<ArgumentException>(() => new SceneActuatorConfigurationSet(0, Duration.Default));

        var parsed = CcTest.Parse<SceneActuatorConfigurationSet>("2C0102058063");
        Assert.Equal(2, parsed.SceneId);
        Assert.Equal((byte)0x63, parsed.Level);
        Assert.Null(CcTest.Parse<SceneActuatorConfigurationSet>("2C01020500FF").Level);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("2C010205").Reason);
    }

    [Fact]
    public void Report_stores_level_and_duration()
    {
        var cc = CcTest.Parse<SceneActuatorConfigurationReport>("2C03375005");
        Assert.Equal(55, cc.SceneId);
        Assert.Equal((byte)0x50, cc.Level);
        Assert.Equal(Duration.ParseReport(0x05), cc.DimmingDuration);
        var values = CcTest.Values(cc);
        Assert.Equal(0x50, values[SceneActuatorConfigurationCc.Level(55)]);
        Assert.Equal(Duration.ParseReport(0x05), values[SceneActuatorConfigurationCc.DimmingDuration(55)]);
        Assert.Equal("Level (55)", cc.GetValues().First().Metadata!.Label);
        Assert.Equal("2C03375005", CcTest.Hex(cc));

        var none = CcTest.Parse<SceneActuatorConfigurationReport>("2C03000000");
        Assert.Null(none.Level);
        Assert.Empty(none.GetValues());
        Assert.Equal("2C03000000", CcTest.Hex(none));
    }

    [Fact]
    public void Get_matches_the_scene()
    {
        var report = new SceneActuatorConfigurationReport(3, 1, Duration.Default);
        Assert.True(new SceneActuatorConfigurationGet(3).IsExpectedReport(report));
        Assert.True(new SceneActuatorConfigurationGet(0).IsExpectedReport(report));
        Assert.False(new SceneActuatorConfigurationGet(4).IsExpectedReport(report));
    }

    [Fact]
    public void Set_value_hooks()
    {
        var level = Assert.IsType<SceneActuatorConfigurationSet>(Def.SetValue!(SceneActuatorConfigurationCc.Level(4), 99, ValueSetOptions.None));
        Assert.Equal("2C0104008063", CcTest.Hex(level));
        var withTransition = Def.SetValue(SceneActuatorConfigurationCc.Level(4), 10,
            new ValueSetOptions { TransitionDuration = Duration.FromTime(TimeSpan.FromSeconds(2)) })!;
        Assert.Equal("2C010402800A", CcTest.Hex(withTransition));

        var duration = Assert.IsType<SceneActuatorConfigurationSet>(Def.SetValue(SceneActuatorConfigurationCc.DimmingDuration(4), "1m", ValueSetOptions.None));
        Assert.Equal(TimeSpan.FromSeconds(60), duration.DimmingDuration.Value);
        Assert.Null(duration.Level);
        Assert.Equal(Duration.Default, Assert.IsType<SceneActuatorConfigurationSet>(
            Def.SetValue(SceneActuatorConfigurationCc.DimmingDuration(4), "default", ValueSetOptions.None)).DimmingDuration);
        Assert.Equal(TimeSpan.FromMinutes(3), Assert.IsType<SceneActuatorConfigurationSet>(
            Def.SetValue(SceneActuatorConfigurationCc.DimmingDuration(4), "2m30s", ValueSetOptions.None)).DimmingDuration.Value);

        Assert.Throws<ArgumentException>(() => Def.SetValue(SceneActuatorConfigurationCc.DimmingDuration(4), "soon", ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(SceneActuatorConfigurationCc.DimmingDuration(4), 5, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(new ValueId(CommandClasses.SceneActuatorConfiguration, 0, "level"), 5, ValueSetOptions.None));
        Assert.Null(Def.SetValue(new ValueId(CommandClasses.SceneActuatorConfiguration, 0, "other"), 5, ValueSetOptions.None));
    }

    [Fact]
    public void Poll_and_interview()
    {
        Assert.Equal(7, Assert.IsType<SceneActuatorConfigurationGet>(Def.PollValue!(SceneActuatorConfigurationCc.DimmingDuration(7))).SceneId);
        Assert.Throws<ArgumentException>(() => Def.PollValue(new ValueId(CommandClasses.SceneActuatorConfiguration, 0, "level")));
        Assert.Null(Def.PollValue(new ValueId(CommandClasses.SceneActuatorConfiguration, 0, "other")));

        var ctx = new Group1InterviewContext(CommandClasses.SceneActuatorConfiguration, 1, _ => null);
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal(510, ctx.Metadata.Count);
        Assert.Equal("Dimming duration (255)", ctx.Metadata[SceneActuatorConfigurationCc.DimmingDuration(255)].Label);
        Assert.Empty(ctx.Sent);
    }

    [Fact]
    public void Level_and_duration_are_set_together_with_the_stored_other_one()
    {
        var options = new ValueSetOptions
        {
            StoredValues = new Dictionary<ValueId, object?>
            {
                [SceneActuatorConfigurationCc.Level(4, 1)] = 50,
                [SceneActuatorConfigurationCc.DimmingDuration(4, 1)] = Duration.FromTime(TimeSpan.FromSeconds(7)),
                [SceneActuatorConfigurationCc.DimmingDuration(5, 1)] = Duration.Unknown,
            },
        };
        Assert.Equal("2C0104078063", CcTest.Hex(Def.SetValue!(SceneActuatorConfigurationCc.Level(4, 1), 99, options)!));
        Assert.Equal("2C0104058032", CcTest.Hex(Def.SetValue(SceneActuatorConfigurationCc.DimmingDuration(4, 1), "5s", options)!));
        Assert.Equal("2C0104028063", CcTest.Hex(Def.SetValue(SceneActuatorConfigurationCc.Level(4, 1), 99,
            options with { TransitionDuration = Duration.FromTime(TimeSpan.FromSeconds(2)) })!));
        Assert.Equal("2C0105008063", CcTest.Hex(Def.SetValue(SceneActuatorConfigurationCc.Level(5, 1), 99, options)!)); // unknown cannot be set
        Assert.Throws<ArgumentException>(() => Def.PollValue!(SceneActuatorConfigurationCc.Level(0)));
    }
}
