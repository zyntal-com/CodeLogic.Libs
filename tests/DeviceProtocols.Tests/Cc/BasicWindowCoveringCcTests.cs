using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class BasicWindowCoveringCcTests
{
    [Fact]
    public void Start_level_change_encodes_the_direction()
    {
        Assert.Equal("500100", CcTest.Hex(new BasicWindowCoveringStartLevelChange(LevelChangeDirection.Up)));
        Assert.Equal("500140", CcTest.Hex(new BasicWindowCoveringStartLevelChange(LevelChangeDirection.Down)));
        Assert.Equal(LevelChangeDirection.Down, CcTest.Parse<BasicWindowCoveringStartLevelChange>("500140").Direction);
        Assert.Equal(LevelChangeDirection.Up, CcTest.Parse<BasicWindowCoveringStartLevelChange>("500100").Direction);
    }

    [Fact]
    public void Start_level_change_must_have_exact_length()
    {
        Assert.NotNull(CcTest.Parse<UnknownCommand>("50014000").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("5001").Reason);
    }

    [Fact]
    public void Stop_level_change()
    {
        Assert.Equal("5002", CcTest.Hex(new BasicWindowCoveringStopLevelChange()));
        CcTest.Parse<BasicWindowCoveringStopLevelChange>("5002");
    }

    [Fact]
    public void Set_value_hook()
    {
        var def = CcRegistry.Get(CommandClasses.BasicWindowCovering)!;
        var up = Assert.IsType<BasicWindowCoveringStartLevelChange>(def.SetValue!(BasicWindowCoveringCc.LevelChangeUp(), true, ValueSetOptions.None));
        Assert.Equal(LevelChangeDirection.Up, up.Direction);
        var down = Assert.IsType<BasicWindowCoveringStartLevelChange>(def.SetValue(BasicWindowCoveringCc.LevelChangeDown(), true, ValueSetOptions.None));
        Assert.Equal(LevelChangeDirection.Down, down.Direction);
        Assert.IsType<BasicWindowCoveringStopLevelChange>(def.SetValue(BasicWindowCoveringCc.LevelChangeDown(), false, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(BasicWindowCoveringCc.LevelChangeUp(), 1, ValueSetOptions.None));
        Assert.Null(def.SetValue(new ValueId(CommandClasses.BasicWindowCovering, 0, "other"), true, ValueSetOptions.None));
        Assert.Null(def.PollValue);
        Assert.False(BasicWindowCoveringCc.LevelChangeUpMetadata.Readable);
        Assert.Equal("Open", BasicWindowCoveringCc.LevelChangeUpMetadata.Label);
        Assert.Equal("Close", BasicWindowCoveringCc.LevelChangeDownMetadata.Label);
    }
}
