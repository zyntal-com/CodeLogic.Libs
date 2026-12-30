using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests;

// Vectors from zwave-js packages/core/src/util/firmware.test.ts, plus synthetic files per format.
public class FirmwareFileTests
{
    private const string Hex = ":0400000001020304F2\n:00000001FF\n";

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    [Fact]
    public void Hex_file_is_extracted()
    {
        var image = FirmwareFile.Extract(Ascii(Hex), FirmwareFileFormat.Hex).ValueOrThrow();
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, image.Data.ToArray());
        Assert.Null(image.FirmwareTarget);
    }

    [Theory]
    [InlineData(":0400000001020304F3\n:00000001FF\n")] // wrong checksum
    [InlineData(":0400000001020304F2\n")] // no EOF record
    [InlineData(Hex + ":0400000001020304F2\n")] // data after the EOF record
    public void Invalid_hex_files_are_rejected(string invalid)
    {
        var r = FirmwareFile.Extract(Ascii(invalid), FirmwareFileFormat.Hex);
        Assert.True(r.IsFailure);
        Assert.Equal(ZWaveErrors.FirmwareFileInvalid, r.Error!.Code);
    }

    [Fact]
    public void Hex_gaps_are_filled_and_extended_addresses_apply()
    {
        // 2 bytes at 0x0000, then 1 byte at 0x0004; then extended linear address 0x0001 → 1 byte at 0x10000.
        var text = ":02000000AABB99\n:01000400CC2F\n:020000040001F9\n:01000000DD22\n:00000001FF\n";
        var data = FirmwareFile.Extract(Ascii(text), FirmwareFileFormat.Hex).ValueOrThrow().Data.ToArray();
        Assert.Equal(0x10001, data.Length);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xFF, 0xFF, 0xCC }, data[..5]);
        Assert.Equal(0xDD, data[0x10000]);
    }

    [Fact]
    public void Ota_falls_back_to_binary_when_not_hex()
    {
        var binary = new byte[] { 0x00, 0x01, 0x80, 0xFF };
        Assert.Equal(binary, FirmwareFile.Extract(binary, FirmwareFileFormat.Ota).ValueOrThrow().Data.ToArray());
        var ascii = Ascii("hello");
        Assert.Equal(ascii, FirmwareFile.Extract(ascii, FirmwareFileFormat.Otz).ValueOrThrow().Data.ToArray());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, FirmwareFile.Extract(Ascii(Hex), FirmwareFileFormat.Otz).ValueOrThrow().Data.ToArray());
    }

    private static byte[] GeckoFile()
    {
        var data = new byte[64];
        BinaryPrimitives.WriteUInt32BigEndian(data, 0xEB17A603);
        return data;
    }

    [Fact]
    public void Formats_are_guessed()
    {
        Assert.Equal(FirmwareFileFormat.Bin, FirmwareFile.GuessFormat("FW.BIN", [1]).ValueOrThrow());
        Assert.Equal(FirmwareFileFormat.Hex, FirmwareFile.GuessFormat("a.hex", [1]).ValueOrThrow());
        Assert.Equal(FirmwareFileFormat.Ota, FirmwareFile.GuessFormat("a.ota", [1]).ValueOrThrow());
        Assert.Equal(FirmwareFileFormat.Otz, FirmwareFile.GuessFormat("a.otz", [1]).ValueOrThrow());
        Assert.Equal(FirmwareFileFormat.Gecko, FirmwareFile.GuessFormat("a.gbl", GeckoFile()).ValueOrThrow());
        Assert.True(FirmwareFile.GuessFormat("a.gbl", new byte[64]).IsFailure);
        Assert.Equal(FirmwareFileFormat.Hec, FirmwareFile.GuessFormat("a.hec", Ascii("HSENC2abc")).ValueOrThrow());
        Assert.True(Aeotec.Matches("U.EXE", Ascii("MZ...Zensys.ZWave...")));
        Assert.False(Aeotec.Matches("u.exe", Ascii("MZ")));
        Assert.True(FirmwareFile.GuessFormat("u.exe", Ascii("MZ")).IsFailure);
        Assert.True(FirmwareFile.GuessFormat("readme.txt", [1]).IsFailure);
    }

    [Fact]
    public void Encrypted_hec_files_are_not_supported()
    {
        var r = FirmwareFile.Extract(Ascii("HSENC2abc"), FirmwareFileFormat.Hec);
        Assert.Equal(ZWaveErrors.FirmwareFileInvalid, r.Error!.Code);
    }

    [Fact]
    public void Unzip_returns_null_for_data_that_is_not_a_zip() => Assert.Null(FirmwareFile.TryUnzip(GeckoFile()));

    private static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }
        }
        return ms.ToArray();
    }

    [Fact]
    public void Unzip_extracts_a_single_firmware_file()
    {
        var gecko = GeckoFile();
        var result = FirmwareFile.TryUnzip(Zip(("firmware.gbl", gecko), ("readme.txt", [1, 2])));
        Assert.NotNull(result);
        Assert.Equal("firmware.gbl", result.Value.FileName);
        Assert.Equal(FirmwareFileFormat.Gecko, result.Value.Format);
        Assert.Equal(gecko, result.Value.RawData);

        Assert.Null(FirmwareFile.TryUnzip(Zip(("a.gbl", gecko), ("b.bin", [1]))));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, FirmwareFile.Load("update.zip", Zip(("fw.hex", Ascii(Hex)))).ValueOrThrow().Data.ToArray());
        Assert.Equal(new byte[] { 9 }, FirmwareFile.Load("fw.bin", [9]).ValueOrThrow().Data.ToArray());
    }

    private static readonly CL.DeviceProtocols.Catalog.Aeotec.AeotecFirmwareFormat Aeotec = new();

    private static byte[] AeotecExe(byte[] firmware, string name, byte? targetByte = null, bool withCrc = false)
    {
        var prefix = Ascii("MZ" + new string('x', 30) + "Zensys.ZWave" + (withCrc ? "ImageCalcCrc16" : ""));
        var nameBytes = new byte[256];
        var offset = 0;
        if (targetByte is { } t) nameBytes[offset++] = t;
        Ascii(name).CopyTo(nameBytes, offset);
        var control = new List<byte>();
        if (withCrc)
        {
            var crc = Crc16.Compute(nameBytes, Crc16.Compute(firmware, 0xFE95));
            control.Add((byte)(crc >> 8));
            control.Add((byte)crc);
        }
        var start = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(start, (uint)prefix.Length);
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)firmware.Length);
        return [.. prefix, .. firmware, .. nameBytes, .. control, .. start, .. length];
    }

    [Fact]
    public void Aeotec_updater_is_extracted_with_its_target()
    {
        var fw = new byte[] { 1, 2, 3, 4, 5, 6 };
        var image = Aeotec.Extract("u.exe", AeotecExe(fw, "ZW100_EU__TargetZWave__V1_10")).ValueOrThrow();
        Assert.Equal(fw, image.Data.ToArray());
        Assert.Equal((byte)0, image.FirmwareTarget);

        var mcu = Aeotec.Extract("u.exe", AeotecExe(fw, "ZW100__TargetMcu2__", withCrc: true)).ValueOrThrow();
        Assert.Equal((byte)2, mcu.FirmwareTarget);

        var byByte = Aeotec.Extract("u.exe", AeotecExe(fw, "Plain name", targetByte: 1)).ValueOrThrow();
        Assert.Equal((byte)1, byByte.FirmwareTarget);
        Assert.Null(Aeotec.Extract("u.exe", AeotecExe(fw, "Plain name")).ValueOrThrow().FirmwareTarget);
    }

    [Fact]
    public void Aeotec_updater_with_bad_checksum_or_name_is_rejected()
    {
        var fw = new byte[] { 1, 2, 3, 4, 5, 6 };
        var exe = AeotecExe(fw, "ZW100__TargetMcu2__", withCrc: true);
        exe[^10] ^= 0xFF;
        Assert.True(Aeotec.Extract("u.exe", exe).IsFailure);
        Assert.True(Aeotec.Extract("u.exe", AeotecExe(fw, "bad/name")).IsFailure);
        Assert.True(Aeotec.Extract("u.exe", Ascii("not an exe")).IsFailure);
    }

    [Fact]
    public void Formats_of_device_libs_are_read_also_from_a_zip()
    {
        CL.DeviceProtocols.Catalog.Aeotec.AeotecFirmwareFormat.Register();
        var exe = AeotecExe([1, 2, 3], "ZW100__TargetMcu2__");
        Assert.Equal((byte)2, FirmwareFile.Load("update.exe", exe).ValueOrThrow().FirmwareTarget);
        Assert.Equal((byte)2, FirmwareFile.Load("update.zip", Zip(("readme.txt", [1]), ("update.ex_", exe))).ValueOrThrow().FirmwareTarget);

        FirmwareFile.Register(new DeviceProtocols.TestDevice.AcmeFirmware());
        FirmwareFile.Register(new DeviceProtocols.TestDevice.AcmeFirmware()); // twice does no harm
        Assert.Equal(new byte[] { 9 }, FirmwareFile.Load("a.zip", Zip(("fw.acme", Ascii("ACME\t")))).ValueOrThrow().Data.ToArray());
        Assert.Contains("no image", FirmwareFile.Load("fw.acme", Ascii("ACME")).Error!.Message);
        Assert.Equal(new byte[] { 9 }, FirmwareFile.Load("fw.bin", [9]).ValueOrThrow().Data.ToArray());
    }
}
