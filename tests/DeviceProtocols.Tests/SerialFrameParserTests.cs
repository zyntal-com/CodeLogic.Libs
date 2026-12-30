using CL.DeviceProtocols.Protocols.ZWave.Serial;

namespace DeviceProtocols.Tests;

public class SerialFrameParserTests
{
    [Fact]
    public void Emits_control_bytes_and_complete_data_frames()
    {
        var parser = new SerialFrameParser();
        var frames = parser.Push([0x06, 0x01, 0x05, 0x00, 0x47, 0x04, 0x20, 0x99, 0x15, 0x18]);
        Assert.Equal([SerialFrameKind.Ack, SerialFrameKind.Data, SerialFrameKind.Nak, SerialFrameKind.Can], frames.Select(f => f.Kind));
        Assert.Equal(7, frames[1].Bytes.Length);
        Assert.Equal(0, parser.Buffered);
    }

    [Fact]
    public void Keeps_a_partial_frame_until_the_rest_arrives()
    {
        var parser = new SerialFrameParser();
        Assert.Empty(parser.Push([0x01, 0x05, 0x00]));
        Assert.Equal(3, parser.Buffered);
        var frames = parser.Push([0x47, 0x04, 0x20, 0x99]);
        Assert.Single(frames);
        Assert.Equal(SerialFrameKind.Data, frames[0].Kind);
    }

    [Fact]
    public void Discards_garbage_up_to_the_next_header()
    {
        var parser = new SerialFrameParser();
        var frames = parser.Push([0xAA, 0xBB, 0x06]);
        Assert.Equal(2, frames.Count);
        Assert.Equal(SerialFrameKind.Discarded, frames[0].Kind);
        Assert.Equal([0xAA, 0xBB], frames[0].Bytes.ToArray());
        Assert.Equal(SerialFrameKind.Ack, frames[1].Kind);
    }

    [Fact]
    public void Noise_before_the_first_reset_ack_does_not_hide_it()
    {
        var parser = new SerialFrameParser { IgnoreAckHighNibble = true };
        var frames = parser.Push([0x42, 0x86, 0x86]);
        Assert.Equal([SerialFrameKind.Discarded, SerialFrameKind.Ack, SerialFrameKind.Discarded], frames.Select(f => f.Kind));
        Assert.False(parser.IgnoreAckHighNibble);
    }

    [Fact]
    public void Accepts_an_ACK_with_a_corrupted_high_nibble_once_when_asked()
    {
        var parser = new SerialFrameParser { IgnoreAckHighNibble = true };
        Assert.Equal(SerialFrameKind.Ack, Assert.Single(parser.Push([0x86])).Kind);
        Assert.False(parser.IgnoreAckHighNibble);
        Assert.Equal(SerialFrameKind.Discarded, Assert.Single(parser.Push([0x86])).Kind);
    }
}
