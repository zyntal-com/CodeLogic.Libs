using CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Logging;

namespace DeviceProtocols.Tests.Zigbee.Ember;

/// <summary>The line to a Silicon Labs stick. The frames are recordings of real sticks, from zigbee-herdsman <c>test/adapter/ember/consts.ts</c>.</summary>
public class AshTests
{
    private static List<AshFrame> Parse(string hex, out int damaged)
    {
        var parser = new AshParser();
        List<AshFrame> all = [];
        damaged = 0;
        foreach (var b in Convert.FromHexString(hex))
        {
            if (parser.Push(b, out var f, out var bad)) all.Add(f);
            else if (bad is not null) damaged++;
        }
        return all;
    }

    [Fact]
    public void Frames_that_a_host_sends_have_the_recorded_bytes()
    {
        Assert.Equal("c038bc7e", Convert.ToHexStringLower(AshFrame.Encode(AshFrame.Reset, [])));
        Assert.Equal("8070787e", Convert.ToHexStringLower(AshFrame.Encode(0x80, [])));
        Assert.Equal("8160597e", Convert.ToHexStringLower(AshFrame.Encode(0x81, [])));
        // The question for version 13, as three frames in a row.
        var version = AshFrame.Mix([0, 0, 0, 13]);
        Assert.Equal("004221a8597c057e", Convert.ToHexStringLower(AshFrame.Encode(0x00, version)));
        Assert.Equal("104221a859785f7e", Convert.ToHexStringLower(AshFrame.Encode(0x10, version)));
        Assert.Equal("204221a85974b17e", Convert.ToHexStringLower(AshFrame.Encode(0x20, version)));
    }

    [Theory]
    [InlineData("0142a1a8592805c6a8777e", "0080000d021074")] // version 13, stack type 2, stack version 29712
    [InlineData("0065a1a9602a15b25994d0954c7e", "2780013400000000009a")]
    [InlineData("1065b1a96b2a15b259944afb6351934f9c4f26ebfcce677d31fec66357897e", "2790013f000000000000dec9040106000101401100009a030000")]
    [InlineData("2065b1a97d312a15b658924a24ab5593499c3ef962edce678bfdc6638903813ca7edcdde6f8ae7c3d0d5d26b68937e", "2790014500000401060001010001000070dec90000000000000000ffff0300060000000518040b000002")]
    [InlineData("0065b1a96b2a15b259944afb6351934f9c4f26ebfcce6766fec66302907e", "2790013f000000000000dec904010600010140110000ed030000")]
    [InlineData("100da1a9012a15b259944fb87e", "4f8001550000000000")]
    public void Recorded_frames_of_a_stick_are_read(string raw, string ezsp)
    {
        var frame = Assert.Single(Parse(raw, out _));
        Assert.Equal(AshFrameType.Data, frame.Type);
        Assert.Equal(ezsp, Convert.ToHexStringLower(AshFrame.Mix(frame.Data)));
        // And the other way round.
        Assert.Equal(raw, Convert.ToHexStringLower(AshFrame.Encode(frame.Control, frame.Data)));
    }

    [Fact]
    public void Resets_errors_and_damaged_frames_are_told_apart()
    {
        var reset = Assert.Single(Parse("1ac1020b0a527e", out _));
        Assert.Equal((AshFrameType.ResetAck, 2, 11), (reset.Type, reset.Data[0], reset.Data[1]));
        var error = Assert.Single(Parse("c20251a8bd7e", out _));
        Assert.Equal((AshFrameType.Error, 0x51), (error.Type, error.Data[1]));
        Assert.Empty(Parse("b658904124ab5593499cdd93623cd29874f5de5083f97b1e66efc9af417e", out var damaged));
        Assert.Equal(1, damaged);
    }

    [Fact]
    public void Flow_control_wake_and_cancelled_bytes_are_not_part_of_a_frame()
    {
        // XON and XOFF in the middle, a wake byte before, and the start of something that was cancelled.
        var frame = Assert.Single(Parse("ff00421a8011707813" + "7e", out _));
        Assert.Equal(AshFrameType.Ack, frame.Type);
    }

    [Fact]
    public void Every_reserved_byte_survives()
    {
        byte[] data = [0x7E, 0x7D, 0x11, 0x13, 0x18, 0x1A, 0xFF, 0x00];
        var wire = AshFrame.Encode(0x25, data);
        Assert.DoesNotContain(wire[..^1], b => b is 0x7E or 0x11 or 0x13 or 0x18 or 0x1A);
        Assert.Equal(data, Assert.Single(Parse(Convert.ToHexString(wire), out _)).Data);
    }

    // ── The line itself ─────────────────────────────────────────────────────

    private static readonly EmberTimings Fast = new()
    {
        Reset = TimeSpan.FromMilliseconds(100), Ack = TimeSpan.FromMilliseconds(60), AckMin = TimeSpan.FromMilliseconds(40), AckMax = TimeSpan.FromMilliseconds(80),
    };

    private static string Text(FakeNcp ncp) { lock (ncp.Written) return Convert.ToHexStringLower([.. ncp.Written]); }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task It_starts_with_a_reset_and_sends_three_frames_at_most_without_a_confirmation()
    {
        var ncp = new FakeNcp();
        for (var i = 0; i < 100; i++) ncp.Lose.Add(i);
        await using var line = new AshLink(ncp, NullLogger.Instance, Fast with { Ack = TimeSpan.FromSeconds(30), AckMax = TimeSpan.FromSeconds(30) });
        Assert.True((await line.ConnectAsync(default)).IsSuccess);
        for (var i = 0; i < 4; i++) Assert.True(line.Send([0, 0, 0, 13]).IsSuccess);
        await Until(() => ncp.Written.Count >= 33);
        await Task.Delay(30);
        // What herdsman's test "Allows sending up to TX_K frames before receiving ACK" expects.
        Assert.Equal("1ac038bc7e" + "8070787e" + "004221a8597c057e" + "104221a859785f7e" + "204221a85974b17e", Text(ncp));
    }

    [Fact]
    public async Task A_stick_that_misses_the_first_resets_is_asked_again()
    {
        await using var line = new AshLink(new FakeNcp { IgnoredResets = 2 }, NullLogger.Instance, Fast);
        Assert.True((await line.ConnectAsync(default)).IsSuccess);
        await using var dead = new AshLink(new FakeNcp { IgnoredResets = 99 }, NullLogger.Instance, Fast);
        var r = await dead.ConnectAsync(default);
        Assert.Equal(DeviceProtocolsErrors.Timeout, r.Error!.Code);
    }

    [Fact]
    public async Task A_lost_frame_is_sent_again_with_its_number_and_the_mark()
    {
        var ncp = new FakeNcp();
        ncp.Lose.Add(0);
        await using var line = new AshLink(ncp, NullLogger.Instance, Fast);
        var received = new TaskCompletionSource<byte[]>();
        line.Received += d => received.TrySetResult(d);
        await line.ConnectAsync(default);
        line.Send([1, 0, 0, 14]);
        var answer = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal([1, 0x80, 0, 14, 2, 0x30, 0x74], answer);
        var frames = Parse(Text(ncp), out _).Where(f => f.Type == AshFrameType.Data).ToList();
        Assert.Equal([(0, false), (0, true)], frames.Select(f => (f.Number, f.IsRepeated)));
    }

    [Fact]
    public async Task A_damaged_frame_is_asked_for_again_and_a_repeated_one_is_taken_once()
    {
        var ncp = new FakeNcp();
        await using var line = new AshLink(ncp, NullLogger.Instance, Fast);
        List<byte[]> received = [];
        line.Received += d => { lock (received) received.Add(d); };
        await line.ConnectAsync(default);
        var good = AshFrame.Encode(0x00, AshFrame.Mix([9, 0x90, 1, 0x19, 0]));
        var bad = good.ToArray();
        bad[2] ^= 1;
        ncp.Raw(bad);
        await Until(() => Parse(Text(ncp), out _).Any(f => f.Type == AshFrameType.Nak && f.AckNumber == 0));
        var again = AshFrame.Encode(0x08, AshFrame.Mix([9, 0x90, 1, 0x19, 0]));
        ncp.Raw(again);
        ncp.Raw(again);
        await Until(() => Parse(Text(ncp), out _).Count(f => f.Type == AshFrameType.Ack && f.AckNumber == 1) == 2);
        Assert.Single(received);
    }

    [Theory]
    [InlineData("1ac1020b0a527e", "started again")]
    [InlineData("c20203d20a7e", "error 0x03")] // herdsman's RCED_ERROR_WATCHDOG_BYTES
    [InlineData(null, "closed")]
    public async Task The_end_of_the_line_is_told_once(string? raw, string why)
    {
        var ncp = new FakeNcp();
        await using var line = new AshLink(ncp, NullLogger.Instance, Fast);
        List<string> reasons = [];
        line.Failed += r => { lock (reasons) reasons.Add(r); };
        await line.ConnectAsync(default);
        if (raw is null) ncp.Unplug();
        else ncp.Raw(raw + raw);
        await Until(() => !line.IsConnected && reasons.Count > 0);
        await Task.Delay(30);
        Assert.Contains(why, Assert.Single(reasons));
        Assert.Equal(DeviceProtocolsErrors.NotConnected, line.Send([1, 2, 3]).Error!.Code);
    }

    [Fact]
    public async Task A_stick_that_confirms_nothing_any_more_is_given_up()
    {
        var ncp = new FakeNcp();
        for (var i = 0; i < 1000; i++) ncp.Lose.Add(i);
        await using var line = new AshLink(ncp, NullLogger.Instance, Fast);
        var failed = new TaskCompletionSource<string>();
        line.Failed += r => failed.TrySetResult(r);
        await line.ConnectAsync(default);
        line.Send([1, 2, 3]);
        Assert.Contains("does not answer", await failed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(6, Parse(Text(ncp), out _).Count(f => f.Type == AshFrameType.Data)); // the first time, and five more
    }
}
