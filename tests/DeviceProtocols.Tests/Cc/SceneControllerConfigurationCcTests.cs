using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class SceneControllerConfigurationCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.SceneControllerConfiguration)!;

    [Fact]
    public void Get_and_Set_serialize()
    {
        // zwave-js vectors.
        Assert.Equal("2D0201", CcTest.Hex(new SceneControllerConfigurationGet(1)));
        Assert.Equal("2D0103F005", CcTest.Hex(new SceneControllerConfigurationSet(3, 240, Duration.ParseSet(0x05))));
        Assert.Equal("2D0103F0FF", CcTest.Hex(new SceneControllerConfigurationSet(3, 240)));
        var parsed = CcTest.Parse<SceneControllerConfigurationSet>("2D0103F0FF");
        Assert.Equal(3, parsed.GroupId);
        Assert.Equal(240, parsed.SceneId);
        Assert.Equal(Duration.Default, parsed.DimmingDuration);
    }

    [Fact]
    public void Report_stores_scene_and_duration()
    {
        var cc = CcTest.Parse<SceneControllerConfigurationReport>("2D0303F005");
        Assert.Equal(3, cc.GroupId);
        Assert.Equal(240, cc.SceneId);
        Assert.Equal(Duration.ParseReport(0x05), cc.DimmingDuration);
        var values = CcTest.Values(cc);
        Assert.Equal(240, values[SceneControllerConfigurationCc.SceneId(3)]);
        Assert.Equal(Duration.ParseReport(0x05), values[SceneControllerConfigurationCc.DimmingDuration(3)]);
        Assert.Equal("Associated Scene ID (3)", cc.GetValues().First().Metadata!.Label);
        Assert.Equal("2D0303F005", CcTest.Hex(cc));
        Assert.Empty(CcTest.Parse<SceneControllerConfigurationReport>("2D03000100").GetValues());
        Assert.Equal(Duration.Unknown, CcTest.Parse<SceneControllerConfigurationReport>("2D030301FE").DimmingDuration);
    }

    [Fact]
    public void Get_matches_the_group()
    {
        var report = new SceneControllerConfigurationReport(2, 1, Duration.Default);
        Assert.True(new SceneControllerConfigurationGet(2).IsExpectedReport(report));
        Assert.True(new SceneControllerConfigurationGet(0).IsExpectedReport(report));
        Assert.False(new SceneControllerConfigurationGet(1).IsExpectedReport(report));
    }

    [Fact]
    public void Set_value_hooks()
    {
        Assert.Equal("2D01020500", CcTest.Hex(Def.SetValue!(SceneControllerConfigurationCc.SceneId(2), 5,
            new ValueSetOptions { TransitionDuration = Duration.FromTime(TimeSpan.Zero) })!));
        Assert.Equal("2D010205FF", CcTest.Hex(Def.SetValue(SceneControllerConfigurationCc.SceneId(2), 5, ValueSetOptions.None)!));
        Assert.Equal("2D01020000", CcTest.Hex(Def.SetValue(SceneControllerConfigurationCc.SceneId(2), 0, ValueSetOptions.None)!)); // disable
        // A duration alone needs the stored scene ID.
        Assert.Null(Def.SetValue(SceneControllerConfigurationCc.DimmingDuration(2), "5s", ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(SceneControllerConfigurationCc.DimmingDuration(2), "x", ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(SceneControllerConfigurationCc.SceneId(0), 1, ValueSetOptions.None));
        Assert.Equal("2D01020705", CcTest.Hex(SceneControllerConfigurationCc.CreateDimmingDurationSet(2, 7, Duration.FromTime(TimeSpan.FromSeconds(5)))!));
        Assert.Null(SceneControllerConfigurationCc.CreateDimmingDurationSet(2, 0, Duration.Default));
    }

    [Fact]
    public void Poll_hooks()
    {
        Assert.Equal(4, Assert.IsType<SceneControllerConfigurationGet>(Def.PollValue!(SceneControllerConfigurationCc.SceneId(4))).GroupId);
        Assert.Throws<ArgumentException>(() => Def.PollValue(new ValueId(CommandClasses.SceneControllerConfiguration, 0, "sceneId")));
        Assert.Null(Def.PollValue(new ValueId(CommandClasses.SceneControllerConfiguration, 0, "other")));
    }

    [Fact]
    public async Task Interview_uses_the_association_group_count()
    {
        var unknown = new Group1InterviewContext(CommandClasses.SceneControllerConfiguration, 1, _ => null);
        Assert.True(unknown.Interview().IsSuccess);
        Assert.Empty(unknown.Metadata);

        var ctx = new Group1InterviewContext(CommandClasses.SceneControllerConfiguration, 1,
            cmd => cmd is SceneControllerConfigurationGet g ? new SceneControllerConfigurationReport(g.GroupId, (byte)(g.GroupId + 10), Duration.Default) : null);
        ctx.Values[SceneControllerConfigurationCc.AssociationGroupCount()] = 2;
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal(4, ctx.Metadata.Count);
        Assert.Empty(ctx.Sent);
        Assert.True((await Def.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(12, ctx.Values[SceneControllerConfigurationCc.SceneId(2)]);
        Assert.Equal([CommandClasses.Association], Def.Interviewer!.DependsOn);
    }

    [Fact]
    public void Scene_and_duration_are_set_together_with_the_stored_other_one()
    {
        var options = new ValueSetOptions
        {
            StoredValues = new Dictionary<ValueId, object?>
            {
                [SceneControllerConfigurationCc.AssociationGroupCount()] = 3,
                [SceneControllerConfigurationCc.SceneId(2)] = 9,
                [SceneControllerConfigurationCc.DimmingDuration(2)] = Duration.FromTime(TimeSpan.FromSeconds(4)),
            },
        };
        Assert.Equal("2D01020504", CcTest.Hex(Def.SetValue!(SceneControllerConfigurationCc.SceneId(2), 5, options)!));
        Assert.Equal("2D01020906", CcTest.Hex(Def.SetValue(SceneControllerConfigurationCc.DimmingDuration(2), "6s", options)!));
        Assert.Null(Def.SetValue(SceneControllerConfigurationCc.DimmingDuration(3), "6s", options)); // no scene: nothing to send
        Assert.Throws<ArgumentException>(() => Def.SetValue(SceneControllerConfigurationCc.SceneId(4), 5, options)); // only 3 groups
    }
}
