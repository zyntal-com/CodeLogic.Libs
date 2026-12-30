using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;

namespace DeviceProtocols.Tests;

/// <summary>DSK strings and SmartStart QR codes. QR vectors come from zwave-js <c>core/src/qr/parse.test.ts</c>.</summary>
public class DskQrCodeTests
{
    private const string ExampleDsk = "51525-35455-41424-34445-31323-33435-21222-32425";

    // ── DSK ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Dsk_round_trips()
    {
        var bytes = Dsk.Parse(ExampleDsk).ValueOrThrow();
        Assert.Equal("C9458A7FA1D0868D7A5B829B52E67EA9", Convert.ToHexString(bytes));
        Assert.Equal(ExampleDsk, Dsk.Format(bytes));
        Assert.Equal("00000-00000-00000-00000-00000-00000-00000-00001", Dsk.Format([.. new byte[15], 1]));
    }

    [Theory]
    [InlineData("51525-35455-41424-34445-31323-33435-21222")] // 7 groups
    [InlineData("51525-35455-41424-34445-31323-33435-21222-3242")] // short group
    [InlineData("51525-35455-41424-34445-31323-33435-21222-65536")] // > 0xFFFF
    [InlineData("51525 35455 41424 34445 31323 33435 21222 32425")] // wrong separator
    [InlineData("5152a-35455-41424-34445-31323-33435-21222-32425")]
    [InlineData("")]
    [InlineData(null)]
    public void Dsk_rejects_malformed_strings(string? dsk)
    {
        Assert.False(Dsk.IsValid(dsk));
        Assert.Equal(ZWaveErrors.DskInvalid, Dsk.Parse(dsk).Error?.Code);
    }

    [Fact]
    public void Dsk_format_needs_16_bytes() =>
        Assert.Throws<ArgumentException>(() => Dsk.Format(new byte[15]));

    [Fact]
    public void Dsk_from_a_DSK_only_QR_code()
    {
        Assert.Equal(ExampleDsk, Dsk.TryParseFromQrCodeString($"  zws2dsk:{ExampleDsk}\n"));
        Assert.Equal(ExampleDsk, Dsk.TryParseFromQrCodeString(ExampleDsk));
        Assert.Null(Dsk.TryParseFromQrCodeString("zws2dsk:12345"));
    }

    [Fact]
    public void Pin_is_the_first_DSK_group()
    {
        var bytes = Dsk.Parse(ExampleDsk).ValueOrThrow();
        Assert.Equal(51525, Dsk.Pin(bytes));
        Assert.Equal("00042", Dsk.FormatPin(42));
        Assert.Equal(51525, Dsk.ParsePin(" 51525 ").ValueOrThrow());
        Assert.True(Dsk.ParsePin("65536").IsFailure);
        Assert.True(Dsk.ParsePin("1234").IsFailure);

        // The node hides the PIN bytes in its Public Key Report; the user's PIN completes the key.
        var key = bytes.ToArray();
        key[0] = key[1] = 0;
        Dsk.ApplyPin(key, 51525);
        Assert.Equal(bytes, key);
    }

    // ── QR codes (zwave-js parse.test.ts) ───────────────────────────────────────

    private const string AcmeDimmer =
        "900132782003515253545541424344453132333435212223242500100435301537022065520001000000300578";

    private static void AssertAcmeDimmer(QrProvisioningInformation r, QrCodeVersion version = QrCodeVersion.SmartStart, string appVersion = "2.66")
    {
        Assert.Equal(version, r.Version);
        Assert.Equal([SecurityClass.S2Unauthenticated, SecurityClass.S2Authenticated], r.RequestedSecurityClasses);
        Assert.Equal(ExampleDsk, r.Dsk);
        Assert.Equal(appVersion, r.ApplicationVersion);
        Assert.Equal(0x11, r.GenericDeviceClass);
        Assert.Equal(0x01, r.SpecificDeviceClass);
        Assert.Equal(0x0601, r.InstallerIconType);
        Assert.Equal(0xFFF0, r.ManufacturerId);
        Assert.Equal(0x0064, r.ProductType);
        Assert.Equal(0x0003, r.ProductId);
        Assert.Null(r.Uuid);
        Assert.Null(r.MaxInclusionRequestInterval);
        Assert.Null(r.SupportedProtocols);
        Assert.Empty(r.UnknownBlocks);
    }

    [Fact]
    public void Qr_Acme_Light_Dimmer() => AssertAcmeDimmer(QrCode.Parse(AcmeDimmer).ValueOrThrow());

    [Fact]
    public void Qr_Acme_Light_Dimmer_without_SmartStart() =>
        AssertAcmeDimmer(QrCode.Parse("900032782003515253545541424344453132333435212223242500100435301537022065520001000000300578").ValueOrThrow(),
            QrCodeVersion.S2);

    [Fact]
    public void Qr_Oscorp_Door_Lock_with_UUID()
    {
        var r = QrCode.Parse(
            "9001346230075152535455414243444531323334352122232425001016387007680220655210100000017002880642002122232425414243444511121314153132333435")
            .ValueOrThrow();
        Assert.Equal(QrCodeVersion.SmartStart, r.Version);
        Assert.Equal([SecurityClass.S2Unauthenticated, SecurityClass.S2Authenticated, SecurityClass.S2AccessControl], r.RequestedSecurityClasses);
        Assert.Equal(ExampleDsk, r.Dsk);
        Assert.Equal("52e67ea9a1d0868d2b717ab77a5b829b", r.Uuid);
        Assert.Equal("1.32", r.ApplicationVersion);
        Assert.Equal(0x40, r.GenericDeviceClass);
        Assert.Equal(0x03, r.SpecificDeviceClass);
        Assert.Equal(0x0300, r.InstallerIconType);
        Assert.Equal(0xFFF1, r.ManufacturerId);
        Assert.Equal(0x03E8, r.ProductType);
        Assert.Equal(0x0011, r.ProductId);
    }

    public static TheoryData<string> AcmeVariants => new()
    {
        $"\t{AcmeDimmer}  ",
        $"some garbage text before {AcmeDimmer}",
        $"{AcmeDimmer} some garbage after",
        $"{AcmeDimmer}123456789",
        AcmeDimmer[..20] + " " + AcmeDimmer[20..40] + " " + AcmeDimmer[40..],
        AcmeDimmer[..30] + "\n" + AcmeDimmer[30..60] + "\n" + AcmeDimmer[60..],
        AcmeDimmer[..10] + " " + AcmeDimmer[10..30] + "\n" + AcmeDimmer[30..50] + "\t" + AcmeDimmer[50..],
        AcmeDimmer[..14] + AcmeDimmer + AcmeDimmer[5..] + "90",
    };

    [Theory]
    [MemberData(nameof(AcmeVariants))]
    public void Qr_finds_the_code_in_noisy_input(string input) => AssertAcmeDimmer(QrCode.Parse(input).ValueOrThrow());

    [Fact]
    public void Qr_stops_at_an_invalid_character_in_the_application_version() =>
        // 577 instead of 578 because of the truncation, as in zwave-js.
        AssertAcmeDimmer(QrCode.Parse(
            "9001468690035152535455414243444531323334352122232425001004353015370220655200010000003577.9999999999999").ValueOrThrow(),
            appVersion: "2.65");

    [Fact]
    public void Qr_stops_at_an_invalid_character_after_a_complete_code() =>
        AssertAcmeDimmer(QrCode.Parse(
            "900140985003515253545541424344453132333435212223242500100435301537022065520001000000300578.9999999999999").ValueOrThrow());

    [Theory]
    [InlineData("90ab000000000000000000000000000000000000000000000000")] // non-digits
    [InlineData("1100000000000000000000000000000000000000000000000000")] // does not start with 90
    [InlineData("900012345001")] // too short
    [InlineData("900199999003090360850151462432730701509765221393752300100179303072022000881000020000900257")] // checksum
    [InlineData("9001327820035152535455414243444531323334352122232425001004353015370220655200010000003577.9999999999999")] // checksum vs raw input
    [InlineData("900149438003515253545541424344.53132333435212223242500100435301537022065520001000000300578")] // invalid char in the DSK
    [InlineData("90013670400351525354554142434445313233343521222324250010043530153702206552000100000.9999999999999")] // product ID incomplete
    [InlineData("9001036400035152535455414243444531323334352122232425001004353015370220655200010000003.9999999999999")] // version without digits
    [InlineData("900143877003515253545541424344453132333435212223242500100435.9999999999999")] // ProductType TLV incomplete
    [InlineData("90010876000351525354554142434445313233343521222324250010043530153702176552000100000035.9999999999999")] // ProductId length
    [InlineData(null)]
    public void Qr_rejects_invalid_codes(string? qr) => Assert.Equal(ZWaveErrors.QrCodeInvalid, QrCode.Parse(qr).Error?.Code);

    // ── Optional TLV blocks (codes built here, checksum computed as the format defines) ─────

    private const string AcmeBody = "003515253545541424344453132333435212223242500100435301537022065520001000000300578";

    private static string MakeQr(string body, string version = "01")
    {
        var hash = SHA1.HashData(Encoding.ASCII.GetBytes(body));
        return "90" + version + BinaryPrimitives.ReadUInt16BigEndian(hash).ToString("D5") + body;
    }

    [Fact]
    public void Qr_helper_reproduces_the_zwave_js_checksum() => Assert.Equal(AcmeDimmer, MakeQr(AcmeBody));

    [Fact]
    public void Qr_parses_optional_blocks_and_keeps_unknown_non_critical_ones()
    {
        // MaxInclusionRequestInterval (type 2 → "04"), 05 × 128 s; SupportedProtocols (type 4 → "08"), Z-Wave + LR;
        // unknown non-critical type 10 ("20") with three digits.
        var r = QrCode.Parse(MakeQr(AcmeBody + "040205" + "080203" + "2003123")).ValueOrThrow();
        Assert.Equal(640, r.MaxInclusionRequestInterval);
        Assert.Equal([ZWaveProtocol.ZWave, ZWaveProtocol.LongRange], r.SupportedProtocols);
        Assert.Equal("123", r.UnknownBlocks[10]);
        Assert.Equal(0xFFF0, r.ManufacturerId);
    }

    [Fact]
    public void Qr_rejects_unknown_critical_blocks_and_missing_required_ones()
    {
        // Type 10, critical ("21").
        Assert.Equal(ZWaveErrors.QrCodeInvalid, QrCode.Parse(MakeQr(AcmeBody + "2103123")).Error?.Code);
        // No ProductId block.
        Assert.Equal(ZWaveErrors.QrCodeInvalid, QrCode.Parse(MakeQr(AcmeBody[..^24])).Error?.Code);
        // S0 alone is a valid request (bit 7 → keys 128).
        Assert.Equal([SecurityClass.S0Legacy], QrCode.Parse(MakeQr("128" + AcmeBody[3..])).ValueOrThrow().RequestedSecurityClasses);
        // Bit 3 is no security class.
        Assert.Equal(ZWaveErrors.QrCodeInvalid, QrCode.Parse(MakeQr("008" + AcmeBody[3..])).Error?.Code);
    }
}
