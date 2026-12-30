using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class CentralSceneCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.CentralScene)!;

    [Fact]
    public void Configuration_commands()
    {
        Assert.Equal("5B05", CcTest.Hex(new CentralSceneConfigurationGet()));
        Assert.Equal("5B0480", CcTest.Hex(new CentralSceneConfigurationSet(true)));
        Assert.Equal("5B0400", CcTest.Hex(new CentralSceneConfigurationSet(false)));
        Assert.True(CcTest.Parse<CentralSceneConfigurationSet>("5B0480").SlowRefresh);
        var report = CcTest.Parse<CentralSceneConfigurationReport>("5B0680");
        Assert.True(report.SlowRefresh);
        var value = Assert.Single(report.GetValues());
        Assert.Equal(CentralSceneCc.SlowRefresh(), value.Id);
        Assert.True(value.Metadata!.Writeable);
        Assert.Equal("5B0600", CcTest.Hex(new CentralSceneConfigurationReport(false)));
    }

    [Fact]
    public void SupportedReport_with_separate_masks()
    {
        Assert.Equal("5B01", CcTest.Hex(new CentralSceneSupportedGet()));
        // zwave-js vector: 2 scenes, slow refresh, 2 mask bytes each.
        var report = CcTest.Parse<CentralSceneSupportedReport>("5B02028401031500");
        Assert.Equal(2, report.SceneCount);
        Assert.True(report.SupportsSlowRefresh);
        Assert.Equal(2, report.SupportedKeyAttributes.Count);
        Assert.Equal([(CentralSceneKey)0, (CentralSceneKey)8, (CentralSceneKey)9], report.SupportedKeyAttributes[1]);
        Assert.Equal([CentralSceneKey.KeyPressed, CentralSceneKey.KeyHeldDown, CentralSceneKey.KeyPressed3x], report.SupportedKeyAttributes[2]);
        var values = CcTest.Values(report);
        Assert.Equal(2, values[CentralSceneCc.SceneCount()]);
        Assert.Equal(true, values[CentralSceneCc.SupportsSlowRefresh()]);
    }

    [Fact]
    public void SupportedReport_with_identical_masks()
    {
        var report = CcTest.Parse<CentralSceneSupportedReport>("5B02030307");
        Assert.Equal(3, report.SupportedKeyAttributes.Count);
        Assert.All(report.SupportedKeyAttributes.Values,
            keys => Assert.Equal([CentralSceneKey.KeyPressed, CentralSceneKey.KeyReleased, CentralSceneKey.KeyHeldDown], keys));
        Assert.Equal("5B020302070707", CcTest.Hex(report));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("5B02020407").Reason); // 2 scenes, 2 bytes each, too short
    }

    [Fact]
    public void Notification_parses_and_is_an_event()
    {
        // zwave-js vectors.
        var pressed = CcTest.Parse<CentralSceneNotification>("5B03078508");
        Assert.Equal(7, pressed.SequenceNumber);
        Assert.Equal(CentralSceneKey.KeyPressed4x, pressed.KeyAttribute);
        Assert.Equal(8, pressed.SceneNumber);
        Assert.Null(pressed.SlowRefresh);

        var held = CcTest.Parse<CentralSceneNotification>("5B03078208");
        Assert.Equal(CentralSceneKey.KeyHeldDown, held.KeyAttribute);
        Assert.True(held.SlowRefresh);
        Assert.Equal("5B03078208", CcTest.Hex(held));

        var value = Assert.Single(pressed.GetValues());
        Assert.True(value.IsEvent);
        Assert.Equal(new ValueId(CommandClasses.CentralScene, 0, "scene", "008"), value.Id);
        Assert.Equal(5, value.Value);
        Assert.Equal("Scene 008", value.Metadata!.Label);
        Assert.True(value.Metadata.Stateless);
    }

    [Fact]
    public void Set_and_poll_slow_refresh()
    {
        Assert.True(Assert.IsType<CentralSceneConfigurationSet>(Def.SetValue!(CentralSceneCc.SlowRefresh(), true, ValueSetOptions.None)).SlowRefresh);
        Assert.Throws<ArgumentException>(() => Def.SetValue(CentralSceneCc.SlowRefresh(), 1, ValueSetOptions.None));
        Assert.Null(Def.SetValue(CentralSceneCc.Scene(1), 1, ValueSetOptions.None));
        Assert.IsType<CentralSceneConfigurationGet>(Def.PollValue!(CentralSceneCc.SlowRefresh()));
        Assert.Null(Def.PollValue(CentralSceneCc.Scene(1)));
    }

    [Fact]
    public void Interview_creates_scene_metadata_and_enables_slow_refresh()
    {
        var ctx = new Group1InterviewContext(CommandClasses.CentralScene, 3, cmd => cmd switch
        {
            CentralSceneSupportedGet => CcTest.Parse<CentralSceneSupportedReport>("5B0202820103"),
            _ => null,
        });
        Assert.True(ctx.Interview().IsSuccess);
        var scene2 = ctx.Metadata[CentralSceneCc.Scene(2)];
        Assert.Equal("Scene 002", scene2.Label);
        Assert.Equal(new Dictionary<long, string> { [0] = "KeyPressed", [1] = "KeyReleased" }, scene2.States);
        var set = Assert.IsType<CentralSceneConfigurationSet>(ctx.Sent.Last());
        Assert.True(set.SlowRefresh);
        Assert.True(ctx.Metadata[CentralSceneCc.SlowRefresh()].Writeable);
        Assert.Contains(CommandClasses.Association, Def.Interviewer!.DependsOn);

        var v2 = new Group1InterviewContext(CommandClasses.CentralScene, 2, _ => CcTest.Parse<CentralSceneSupportedReport>("5B0202820103"));
        Assert.True(v2.Interview().IsSuccess);
        Assert.DoesNotContain(v2.Sent, c => c is CentralSceneConfigurationSet);
    }

    [Fact]
    public void Notifications_keep_the_scene_metadata_of_the_interview()
    {
        var pressed = CcTest.Parse<CentralSceneNotification>("5B03078002");
        var stored = new Dictionary<ValueId, object?> { [CentralSceneCc.SceneCount()] = 2 };
        var known = Assert.Single(pressed.GetValues(id => stored.GetValueOrDefault(id)));
        Assert.Null(known.Metadata);
        Assert.True(known.IsEvent);
        stored[CentralSceneCc.SceneCount()] = 1;
        Assert.Equal("Scene 002", Assert.Single(pressed.GetValues(id => stored.GetValueOrDefault(id))).Metadata!.Label);
        Assert.NotNull(Assert.Single(pressed.GetValues(_ => null)).Metadata);
    }

    [Fact]
    public void Only_the_root_device_is_interviewed()
    {
        var ctx = new Group1InterviewContext(CommandClasses.CentralScene, 3, _ => CcTest.Parse<CentralSceneSupportedReport>("5B0202820103"), endpoint: 1);
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Empty(ctx.Sent);
        Assert.Empty(ctx.Metadata);
    }
}
