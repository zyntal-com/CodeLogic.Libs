using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests;

public class SerialMessageTests
{
    // Real frames captured from OpenZWave (from zwave-js Message.test.ts).
    public static TheoryData<string> OzwFrames =>
    [
        "0109001303020000250BCA",
        "01050047042099",
        "010600460C0D328C",
        "010A001303038E020425400B",
    ];

    [Theory]
    [MemberData(nameof(OzwFrames))]
    public void Round_trips_real_frames(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        var message = SerialMessage.Parse(bytes).ValueOrThrow();
        Assert.Equal(bytes, message.Serialize().ValueOrThrow());
    }

    [Fact]
    public void Serializes_an_empty_payload()
    {
        var bytes = new SerialMessage(MessageType.Request, (FunctionType)0xFF, ReadOnlyMemory<byte>.Empty).Serialize().ValueOrThrow();
        Assert.Equal([0x01, 0x03, 0x00, 0xFF, 0x03], bytes);
    }

    [Fact]
    public void Rejects_a_payload_that_does_not_fit_the_length_byte()
    {
        var tooLong = new SerialMessage(MessageType.Request, (FunctionType)0xFF, new byte[253]).Serialize();
        Assert.True(tooLong.IsFailure);
        Assert.Equal(CL.DeviceProtocols.Protocols.ZWave.ZWaveErrors.PayloadTooLong, tooLong.Error!.Code);
        Assert.Equal(0xFF, new SerialMessage(MessageType.Request, (FunctionType)0xFF, new byte[252]).Serialize().ValueOrThrow()[1]);
    }

    [Theory]
    [InlineData("01020000", CL.DeviceProtocols.Protocols.ZWave.ZWaveErrors.FrameTruncated)]
    [InlineData("0003000000", CL.DeviceProtocols.Protocols.ZWave.ZWaveErrors.FrameInvalid)]
    [InlineData("0104000000", CL.DeviceProtocols.Protocols.ZWave.ZWaveErrors.FrameTruncated)]
    [InlineData("0105004704209A", CL.DeviceProtocols.Protocols.ZWave.ZWaveErrors.FrameInvalid)]
    public void Reports_broken_frames(string hex, string code)
    {
        var result = SerialMessage.Parse(Convert.FromHexString(hex));
        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error!.Code);
    }
}
