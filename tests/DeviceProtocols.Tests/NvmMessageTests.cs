using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace DeviceProtocols.Tests;

/// <summary>
/// NVM Serial API messages. zwave-js has no *.test.ts for these, so the byte vectors follow its encoders and parsers
/// (serial/src/serialapi/nvm/*.ts).
/// </summary>
public class NvmMessageTests
{
    private static string PayloadOf(SerialApiRequest request) => Convert.ToHexString(request.ToMessage(new SerialApiContext()).Payload.Span);

    private static SerialMessage Response(FunctionType function, string hex) => new(MessageType.Response, function, Convert.FromHexString(hex));

    private static T ParseResponse<T>(SerialApiRequest request, string hex)
    {
        var message = Response(request.Function, hex);
        Assert.True(request.IsExpectedResponse(message));
        return Assert.IsType<T>(request.ParseResponse(message, new SerialApiContext()));
    }

    // ── 500 series ──────────────────────────────────────────────────────────

    [Fact]
    public void GetNvmId_skips_the_first_byte()
    {
        Assert.Equal("", PayloadOf(new GetNvmIdRequest()));
        var r = ParseResponse<GetNvmIdResponse>(new GetNvmIdRequest(), "00EF8012");
        Assert.Equal(0xEF, r.NvmManufacturerId);
        Assert.Equal(NvmType.Flash, r.MemoryType);
        Assert.Equal(NvmSize.Size256KB, r.MemorySize);
        Assert.Equal(256 * 1024, r.ByteCount);
    }

    [Theory]
    [InlineData(NvmSize.Size16KB, 16 * 1024)]
    [InlineData(NvmSize.Size128KB, 128 * 1024)]
    [InlineData(NvmSize.Size16MB, 16 * 1024 * 1024)]
    [InlineData(NvmSize.Unknown, null)]
    [InlineData((NvmSize)0x05, null)]
    public void NvmSize_to_bytes(NvmSize size, int? expected) => Assert.Equal(expected, NvmSizes.ToByteCount(size));

    [Fact]
    public void ExtNvm_requests_use_24_bit_offsets()
    {
        Assert.Equal("1234560102", PayloadOf(new ExtNvmReadLongBufferRequest(0x123456, 0x0102)));
        Assert.Equal("010203", PayloadOf(new ExtNvmReadLongByteRequest(0x010203)));
        Assert.Equal("0000100002AABB", PayloadOf(new ExtNvmWriteLongBufferRequest(0x10, new byte[] { 0xAA, 0xBB })));
        Assert.Equal("0000017F", PayloadOf(new ExtNvmWriteLongByteRequest(1, 0x7F)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new ExtNvmReadLongBufferRequest(0x1000000, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExtNvmReadLongBufferRequest(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExtNvmReadLongByteRequest(0x1000000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExtNvmWriteLongBufferRequest(0, ReadOnlyMemory<byte>.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExtNvmWriteLongByteRequest(0x1000000, 0));
    }

    [Fact]
    public void ExtNvm_responses()
    {
        var read = ParseResponse<ExtNvmReadLongBufferResponse>(new ExtNvmReadLongBufferRequest(0, 3), "AABBCC");
        Assert.Equal("AABBCC", Convert.ToHexString(read.Buffer.Span));
        Assert.Equal(0x42, ParseResponse<ExtNvmReadLongByteResponse>(new ExtNvmReadLongByteRequest(0), "42").Value);
        Assert.True(ParseResponse<ExtNvmWriteLongBufferResponse>(new ExtNvmWriteLongBufferRequest(0, new byte[] { 1 }), "01").IsOk);
        Assert.False(ParseResponse<ExtNvmWriteLongBufferResponse>(new ExtNvmWriteLongBufferRequest(0, new byte[] { 1 }), "00").IsOk);
        Assert.False(ParseResponse<ExtNvmWriteLongByteResponse>(new ExtNvmWriteLongByteRequest(0, 1), "00").IsOk);
    }

    // ── 700 series ──────────────────────────────────────────────────────────

    [Fact]
    public void NvmOperations_requests()
    {
        Assert.Equal("00", PayloadOf(new NvmOperationsOpenRequest()));
        Assert.Equal("01201234", PayloadOf(new NvmOperationsReadRequest(0x1234, 0x20)));
        Assert.Equal("02030100010203", PayloadOf(new NvmOperationsWriteRequest(0x0100, new byte[] { 1, 2, 3 })));
        Assert.Equal("03", PayloadOf(new NvmOperationsCloseRequest()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NvmOperationsWriteRequest(0, new byte[256]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NvmOperationsWriteRequest(0, ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void NvmOperations_responses()
    {
        var open = ParseResponse<NvmOperationsResponse>(new NvmOperationsOpenRequest(), "00004000");
        Assert.True(open.IsOk);
        Assert.Equal(0x4000, open.OffsetOrSize);
        Assert.True(open.Buffer.IsEmpty);

        var read = ParseResponse<NvmOperationsResponse>(new NvmOperationsReadRequest(0x10, 3), "FF030010AABBCC");
        Assert.True(read.IsOk);
        Assert.True(read.EndOfFile);
        Assert.Equal(0x10, read.OffsetOrSize);
        Assert.Equal("AABBCC", Convert.ToHexString(read.Buffer.Span));

        // The write response has the length, but no data.
        var write = ParseResponse<NvmOperationsResponse>(new NvmOperationsWriteRequest(0x10, new byte[] { 1, 2 }), "00020010");
        Assert.True(write.Buffer.IsEmpty);

        var error = ParseResponse<NvmOperationsResponse>(new NvmOperationsReadRequest(0, 1), "0300");
        Assert.False(error.IsOk);
        Assert.Equal(NvmOperationStatus.OperationInterference, error.Status);
        Assert.Equal(0, error.OffsetOrSize);

        Assert.Throws<PayloadTooShortException>(() => new NvmOperationsOpenRequest().ParseResponse(Response(FunctionType.NvmOperations, "00"), new SerialApiContext()));
    }

    [Fact]
    public void ExtendedNvmOperations_requests_and_responses()
    {
        Assert.Equal("00", PayloadOf(new ExtendedNvmOperationsOpenRequest()));
        Assert.Equal("011000012345", PayloadOf(new ExtendedNvmOperationsReadRequest(0x00012345, 0x10)));
        Assert.Equal("02010102030409", PayloadOf(new ExtendedNvmOperationsWriteRequest(0x01020304, new byte[] { 9 })));
        Assert.Equal("03", PayloadOf(new ExtendedNvmOperationsCloseRequest()));

        var open = ParseResponse<ExtendedNvmOperationsResponse>(new ExtendedNvmOperationsOpenRequest(), "0001000200000F");
        Assert.Equal(0x20000u, open.OffsetOrSize);
        Assert.Equal(
            new HashSet<NvmOperationsCommand> { NvmOperationsCommand.Open, NvmOperationsCommand.Read, NvmOperationsCommand.Write, NvmOperationsCommand.Close },
            open.SupportedCommands);

        var read = ParseResponse<ExtendedNvmOperationsResponse>(new ExtendedNvmOperationsReadRequest(0x12345, 2), "000200012345ABCD");
        Assert.Equal(0x12345u, read.OffsetOrSize);
        Assert.Equal("ABCD", Convert.ToHexString(read.BufferOrBitmask.Span));

        var unsupported = ParseResponse<ExtendedNvmOperationsResponse>(new ExtendedNvmOperationsWriteRequest(0, new byte[] { 1 }), "0400");
        Assert.False(unsupported.IsOk);
        Assert.Equal(NvmOperationStatus.SubCommandNotSupported, unsupported.Status);
    }

    // ── 500-series OTW ──────────────────────────────────────────────────────

    [Fact]
    public void FirmwareUpdateNvm_requests()
    {
        Assert.Equal("00", PayloadOf(new FirmwareUpdateNvmInitRequest()));
        Assert.Equal("0101", PayloadOf(new FirmwareUpdateNvmSetNewImageRequest(true)));
        Assert.Equal("0100", PayloadOf(new FirmwareUpdateNvmSetNewImageRequest(false)));
        Assert.Equal("02", PayloadOf(new FirmwareUpdateNvmGetNewImageRequest()));
        Assert.Equal("0301020304001D0F", PayloadOf(new FirmwareUpdateNvmUpdateCrc16Request(0x010203, 0x0400, 0x1D0F)));
        Assert.Equal("04", PayloadOf(new FirmwareUpdateNvmIsValidCrc16Request()));
        Assert.Equal("0500004000020102", PayloadOf(new FirmwareUpdateNvmWriteRequest(0x40, new byte[] { 1, 2 })));
        Assert.Equal(TimeSpan.FromSeconds(30), new FirmwareUpdateNvmIsValidCrc16Request().ResponseTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), new FirmwareUpdateNvmUpdateCrc16Request(0, 1, 0).ResponseTimeout);
    }

    [Fact]
    public void FirmwareUpdateNvm_responses_match_on_the_sub_command()
    {
        var init = new FirmwareUpdateNvmInitRequest();
        Assert.False(init.IsExpectedResponse(Response(FunctionType.FirmwareUpdateNvm, "0501")));
        Assert.True(ParseResponse<FirmwareUpdateNvmInitResponse>(init, "0001").Supported);
        Assert.False(ParseResponse<FirmwareUpdateNvmInitResponse>(init, "0000").Supported);
        Assert.True(ParseResponse<FirmwareUpdateNvmSetNewImageResponse>(new FirmwareUpdateNvmSetNewImageRequest(true), "0101").Changed);
        Assert.True(ParseResponse<FirmwareUpdateNvmGetNewImageResponse>(new FirmwareUpdateNvmGetNewImageRequest(), "0201").NewImage);
        Assert.Equal(0xABCD, ParseResponse<FirmwareUpdateNvmUpdateCrc16Response>(new FirmwareUpdateNvmUpdateCrc16Request(0, 1, 0), "03ABCD").Crc16);
        Assert.True(ParseResponse<FirmwareUpdateNvmIsValidCrc16Response>(new FirmwareUpdateNvmIsValidCrc16Request(), "04011234").IsValid);
        Assert.False(ParseResponse<FirmwareUpdateNvmWriteResponse>(new FirmwareUpdateNvmWriteRequest(0, new byte[] { 1 }), "0500").Overwritten);
    }

    // ── Write trimming ──────────────────────────────────────────────────────

    [Fact]
    public void Last_write_drops_trailing_FF_but_keeps_one_byte()
    {
        byte[] chunk = [1, 2, 0xFF, 0xFF];
        Assert.Equal(4, ZWaveDriver.TrimNvmWriteAtEnd(0, chunk, 100).Length); // not the last chunk
        Assert.Equal(2, ZWaveDriver.TrimNvmWriteAtEnd(96, chunk, 100).Length);
        Assert.Equal(1, ZWaveDriver.TrimNvmWriteAtEnd(96, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 100).Length);
    }
}
