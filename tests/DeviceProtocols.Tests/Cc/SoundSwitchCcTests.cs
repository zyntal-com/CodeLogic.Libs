using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Spec-derived vectors (zwave-js only has integration tests for Sound Switch).
public class SoundSwitchCcTests
{
    [Fact]
    public void Tones_number()
    {
        var get = new SoundSwitchTonesNumberGet();
        Assert.Equal("7901", CcTest.Hex(get));
        var report = CcTest.Parse<SoundSwitchTonesNumberReport>("790205");
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal(5, report.ToneCount);
        Assert.Empty(report.GetValues());
    }

    [Fact]
    public void Tone_info_matches_the_tone()
    {
        var get = new SoundSwitchToneInfoGet(3);
        Assert.Equal("790303", CcTest.Hex(get));
        var report = CcTest.Parse<SoundSwitchToneInfoReport>("7904030005" + "05" + "4265016570"); // "Be\x01ep"
        Assert.Equal(3, report.ToneId);
        Assert.Equal(5, report.Duration);
        Assert.Equal("Beep", report.Name);
        Assert.True(get.IsExpectedReport(report));
        Assert.False(new SoundSwitchToneInfoGet(4).IsExpectedReport(report));
        Assert.Equal("790403000504" + "42656570", CcTest.Hex(report));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("79040300050542").Reason);
    }

    [Fact]
    public void Configuration_set_get_report()
    {
        Assert.Equal("79055002", CcTest.Hex(new SoundSwitchConfigurationSet(defaultToneId: 2, defaultVolume: 0x50)));
        var set = CcTest.Parse<SoundSwitchConfigurationSet>("79055002");
        Assert.Equal(2, set.DefaultToneId);
        Assert.Equal(0x50, set.DefaultVolume);
        Assert.Equal("7906", CcTest.Hex(new SoundSwitchConfigurationGet()));

        var report = CcTest.Parse<SoundSwitchConfigurationReport>("79074003");
        var values = CcTest.Values(report);
        Assert.Equal(0x40, values[SoundSwitchCc.DefaultVolumeValue()]);
        Assert.Equal(3, values[SoundSwitchCc.DefaultToneIdValue()]);
        Assert.Equal(100, CcTest.Parse<SoundSwitchConfigurationReport>("7907FF03").DefaultVolume); // clamped
    }

    [Fact]
    public void Tone_play_set_and_report()
    {
        Assert.Equal("79080332", CcTest.Hex(new SoundSwitchTonePlaySet(3, 50)));
        Assert.Equal("79080300", CcTest.Hex(new SoundSwitchTonePlaySet(3)));
        Assert.Equal("79080000", CcTest.Hex(new SoundSwitchTonePlaySet(0, 0)));
        Assert.Null(CcTest.Parse<SoundSwitchTonePlaySet>("79080032").Volume);
        Assert.Equal((byte)0x32, CcTest.Parse<SoundSwitchTonePlaySet>("7908FF32").Volume);
        Assert.Equal("7909", CcTest.Hex(new SoundSwitchTonePlayGet()));

        var playing = CcTest.Parse<SoundSwitchTonePlayReport>("790A0332");
        var values = CcTest.Values(playing);
        Assert.Equal(3, values[SoundSwitchCc.ToneIdValue()]);
        Assert.Equal(50, values[SoundSwitchCc.VolumeValue()]);

        var idle = CcTest.Parse<SoundSwitchTonePlayReport>("790A00");
        Assert.Null(idle.Volume);
        Assert.Equal(0, Assert.Single(CcTest.Values(idle)).Value);
        Assert.Null(CcTest.Parse<SoundSwitchTonePlayReport>("790A0032").Volume);
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.SoundSwitch)!;
        Assert.Equal("79080128", CcTest.Hex(def.SetValue!(SoundSwitchCc.ToneIdValue(), 1, new ValueSetOptions { Volume = 40 })!));
        Assert.Equal("79080100", CcTest.Hex(def.SetValue(SoundSwitchCc.ToneIdValue(), 1, ValueSetOptions.None)!));
        Assert.Equal("79080000", CcTest.Hex(def.SetValue(SoundSwitchCc.ToneIdValue(), 0, new ValueSetOptions { Volume = 40 })!));
        Assert.Equal("7905FF05", CcTest.Hex(def.SetValue(SoundSwitchCc.DefaultToneIdValue(), 5, ValueSetOptions.None)!));
        Assert.Equal("79051E00", CcTest.Hex(def.SetValue(SoundSwitchCc.DefaultVolumeValue(), 30, ValueSetOptions.None)!));
        Assert.Null(def.SetValue(SoundSwitchCc.VolumeValue(), 30, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(SoundSwitchCc.ToneIdValue(), "x", ValueSetOptions.None));

        Assert.IsType<SoundSwitchConfigurationGet>(def.PollValue!(SoundSwitchCc.DefaultToneIdValue()));
        Assert.IsType<SoundSwitchConfigurationGet>(def.PollValue(SoundSwitchCc.DefaultVolumeValue()));
        Assert.IsType<SoundSwitchTonePlayGet>(def.PollValue(SoundSwitchCc.ToneIdValue()));
        Assert.IsType<SoundSwitchTonePlayGet>(def.PollValue(SoundSwitchCc.VolumeValue()));
    }

    [Fact]
    public async Task Interview_reads_tones_into_metadata()
    {
        var ctx = new FakeInterviewContextCsp(CommandClasses.SoundSwitch, 2, cmd => cmd switch
        {
            SoundSwitchTonesNumberGet => new SoundSwitchTonesNumberReport(3),
            SoundSwitchConfigurationGet => new SoundSwitchConfigurationReport(1, 80),
            SoundSwitchToneInfoGet { ToneId: 2 } => null, // no answer for tone 2
            SoundSwitchToneInfoGet g => new SoundSwitchToneInfoReport(g.ToneId, (ushort)(g.ToneId * 10), $"Tone {g.ToneId}"),
            _ => null,
        });
        Assert.True((await SoundSwitchCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(5, ctx.Sent.Count);
        Assert.Equal(80, ctx.Values[SoundSwitchCc.DefaultVolumeValue()]);

        var defaultTone = ctx.Metadata[SoundSwitchCc.DefaultToneIdValue()];
        Assert.Equal(3, defaultTone.Max);
        Assert.Equal("Tone 3 (30 sec)", defaultTone.States![3]);
        Assert.False(defaultTone.States.ContainsKey(2));

        var tone = ctx.Metadata[SoundSwitchCc.ToneIdValue()];
        Assert.Equal("off", tone.States![0]);
        Assert.Equal("Tone 1 (10 sec)", tone.States[1]);
        Assert.Equal("default", tone.States[0xFF]);
        Assert.Equal(255, tone.Max);
        Assert.True(ctx.Metadata[SoundSwitchCc.VolumeValue()].Writeable);
        Assert.Equal("Tone 3", ctx.Values[SoundSwitchCc.ToneNameValue(3)]);
        Assert.Equal(30, ctx.Values[SoundSwitchCc.ToneDurationValue(3)]);
        Assert.False(ctx.Values.ContainsKey(SoundSwitchCc.ToneDurationValue(2)));

        // Later reports keep the metadata with the tones.
        Assert.All(new SoundSwitchTonePlayReport(1, 10).GetValues(ctx.GetValue), v => Assert.Null(v.Metadata));
        Assert.All(new SoundSwitchConfigurationReport(1, 10).GetValues(ctx.GetValue), v => Assert.Null(v.Metadata));
        Assert.All(new SoundSwitchTonePlayReport(1, 10).GetValues(_ => null), v => Assert.NotNull(v.Metadata));
    }

    [Fact]
    public async Task Interview_stops_without_tone_count()
    {
        var ctx = new FakeInterviewContextCsp(CommandClasses.SoundSwitch, 2, _ => null);
        Assert.True((await SoundSwitchCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Single(ctx.Sent);
        Assert.Empty(ctx.Metadata);
        Assert.True((await SoundSwitchCc.Definition.Interviewer.RefreshValuesAsync(ctx, CancellationToken.None)).IsSuccess);
    }

    [Fact]
    public void Playing_a_tone_uses_the_stored_volume()
    {
        var def = CcRegistry.Get(CommandClasses.SoundSwitch)!;
        var options = new ValueSetOptions { StoredValues = new Dictionary<ValueId, object?> { [SoundSwitchCc.VolumeValue()] = 60 } };
        Assert.Equal("7908013C", CcTest.Hex(def.SetValue!(SoundSwitchCc.ToneIdValue(), 1, options)!));
        Assert.Equal("7908010A", CcTest.Hex(def.SetValue(SoundSwitchCc.ToneIdValue(), 1, options with { Volume = 10 })!));
        Assert.Equal("79080000", CcTest.Hex(def.SetValue(SoundSwitchCc.ToneIdValue(), 0, options)!));
    }

    [Fact]
    public void Tone_names_end_at_the_first_nul() =>
        Assert.Equal("Be", CcTest.Parse<SoundSwitchToneInfoReport>("7904030005" + "05" + "4265006570").Name);
}
