using CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

namespace DeviceProtocols.Tests.Zigbee.ZStack;

public sealed class MtFrameTests
{
    // From a real stick with Z-Stack 1.2, in zigbee-herdsman test/adapter/z-stack/znp.test.ts: its version, and another answer.
    private static readonly byte[] Version = Convert.FromHexString("FE0E610202000206 03D9143401 0200000000 92".Replace(" ", ""));
    private static readonly byte[] Other = Convert.FromHexString("FE0361080001553E");

    [Fact]
    public void Frames_are_cut_wherever_the_pieces_end()
    {
        var all = (byte[])[.. Version, .. Other];
        for (var cut = 0; cut <= all.Length; cut++)
        {
            var p = new MtParser();
            var frames = (List<MtFrame>)[.. p.Push(all.AsSpan(0, cut)), .. p.Push(all.AsSpan(cut))];
            Assert.Equal([(MtType.Answer, MtSystem.Sys, 2, 14), (MtType.Answer, MtSystem.Sys, 8, 3)], frames.Select(f => (f.Type, f.System, (int)f.Command, f.Data.Length)));
            Assert.Equal(Version, frames[0].ToBytes());
        }
    }

    [Fact]
    public void After_rubbish_it_goes_on_with_the_next_good_frame()
    {
        var broken = (byte[])[.. Version];
        broken[6] ^= 1;
        // A start byte that is none and says that much more follows; a frame with a wrong sum, whose bytes hide a good one.
        Assert.Equal(2, new MtParser().Push([7, 0xFE, 0xFF, .. broken, .. Version, 0x3E, .. Other]).Count);
        Assert.Single(new MtParser().Push([0xFE, 9, .. Other, 0, 0, 0, 0]));
        Assert.Empty(new MtParser().Push([1, 2, 3]));
    }

    [Theory]
    [InlineData("ping", 1, 1)]
    [InlineData("deviceInfo", 7, 0)]
    public void Frames_are_written_as_herdsman_writes_them(string name, int system, int command) =>
        Assert.Equal(ZStackVectors.Command(name), new MtFrame(MtType.Request, (MtSystem)system, (byte)command, []).ToBytes());

    [Fact]
    public void Structures_are_read_in_both_forms()
    {
        // The same network from an 8 bit chip and from another one, in zigbee-herdsman test/adapter/z-stack/structs.test.ts.
        var packed = Convert.FromHexString("fb050279147900640000000105018f0700020d1e00001500000000000000000000ffff08000020000f0f0400010000000100000000779fd609004b1200010000000000000000000000000000000000000000000000000000000000000000000000003c0c0001780a010000060200");
        var aligned = Convert.FromHexString("fb050279147900640000000105018f000700020d1e000000150000000000000000000000ffff0800000020000f0f0400010000000100000000779fd609004b1200010000000000000000000000000000000000000000000000000000000000000000000000003c0c0001780a0100000006020000");
        Assert.Equal((110, 116), (NvLayout.Network.Packed, NvLayout.Network.Aligned));
        Assert.Equal(packed, NvLayout.Network.Unpack(aligned));
        Assert.Equal(aligned, NvLayout.Network.Pack(packed, true));
        Assert.Equal("00FF00000000000000000000", Convert.ToHexString(NvLayout.Address.Pack(NvLayout.Address.New(), true)));
        Assert.Equal("FEFF00000000", Convert.ToHexString(NvLayout.KeyOwner.Pack(NvLayout.KeyOwner.New(), true)));
        Assert.False(NvFields.IsThere(packed));
    }
}
