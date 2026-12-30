using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Firmware Update Meta Data CC (zwave-js cc/src/cc/FirmwareUpdateMetaDataCC.ts and
// zwave-js/src/lib/test/cc/FirmwareUpdateMetaDataCC.test.ts).
public class FirmwareUpdateMetaDataCcTests
{
    [Fact]
    public void Is_registered_with_version_8() => Assert.Equal(8, CcRegistry.ImplementedVersion(CommandClasses.FirmwareUpdateMetaData));

    [Fact]
    public void Report_v2_survives_a_round_trip()
    {
        // zwave-js "the Report command (V2+) should survive a round trip"
        var report = new FirmwareUpdateFragmentReport(0x1234, true, new byte[] { 1, 2, 3, 4, 5 });
        var hex = CcTest.Hex(report, version: 2);
        Assert.StartsWith("7A06" + "9234" + "0102030405", hex);
        Assert.Equal(2 + 2 + 5 + 2, hex.Length / 2);

        var parsed = CcTest.Parse<FirmwareUpdateFragmentReport>(hex);
        Assert.Equal(0x1234, parsed.ReportNumber);
        Assert.True(parsed.IsLast);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, parsed.FirmwareData.ToArray());
        Assert.True(parsed.IsChecksumValid);
    }

    [Fact]
    public void Report_checksum_covers_the_cc_header()
    {
        var report = new FirmwareUpdateFragmentReport(1, false, new byte[] { 0xAA });
        var bytes = Convert.FromHexString(CcTest.Hex(report, version: 2));
        Assert.Equal(Crc16.Compute(bytes.AsSpan(0, bytes.Length - 2)), (ushort)((bytes[^2] << 8) | bytes[^1]));

        bytes[4] ^= 0xFF; // corrupt the data
        Assert.False(CcTest.Parse<FirmwareUpdateFragmentReport>(Convert.ToHexString(bytes)).IsChecksumValid);
    }

    [Fact]
    public void Report_v1_has_no_checksum() =>
        Assert.Equal("7A060001AA", CcTest.Hex(new FirmwareUpdateFragmentReport(1, false, new byte[] { 0xAA }), version: 1));

    [Fact]
    public void Report_without_known_version_uses_the_implemented_one()
    {
        var report = new FirmwareUpdateFragmentReport(1, false, new byte[] { 0xAA }) { NodeId = 2 };
        Assert.Equal(7, report.Serialize(new CcContext()).Length);
    }

    [Fact]
    public void MetaData_report_v1_has_a_single_upgradable_firmware()
    {
        var r = CcTest.Parse<FirmwareUpdateMetaDataReport>("7A02" + "0086" + "0102" + "ABCD");
        Assert.Equal(0x0086, r.ManufacturerId);
        Assert.Equal(0x0102, r.FirmwareId);
        Assert.Equal(0xABCD, r.Checksum);
        Assert.True(r.FirmwareUpgradable);
        Assert.Null(r.MaxFragmentSize);
        Assert.Empty(r.AdditionalFirmwareIds);
        Assert.True(new FirmwareUpdateMetaDataGet().IsExpectedReport(r));
    }

    [Fact]
    public void MetaData_report_v8_parses_targets_and_capabilities()
    {
        // upgradable, 2 extra targets, max fragment 0x0028, IDs 0x0011 0x0022, hw 3, caps: continues|activation|nonSecure|resume
        var r = CcTest.Parse<FirmwareUpdateMetaDataReport>("7A02" + "0086" + "0102" + "ABCD" + "FF" + "02" + "0028" + "0011" + "0022" + "03" + "0F");
        Assert.True(r.FirmwareUpgradable);
        Assert.Equal((ushort)0x28, r.MaxFragmentSize);
        Assert.Equal(new ushort[] { 0x11, 0x22 }, r.AdditionalFirmwareIds);
        Assert.Equal((byte)3, r.HardwareVersion);
        Assert.True(r.ContinuesToFunction);
        Assert.True(r.SupportsActivation);
        Assert.True(r.SupportsNonSecureTransfer);
        Assert.True(r.SupportsResuming);

        var values = CcTest.Values(r);
        Assert.Equal(true, values[FirmwareUpdateMetaDataCc.FirmwareUpgradable]);
        Assert.Equal(new[] { 0x11, 0x22 }, values[FirmwareUpdateMetaDataCc.AdditionalFirmwareIds]);
        Assert.Equal(true, values[FirmwareUpdateMetaDataCc.SupportsResuming]);
    }

    [Fact]
    public void MetaData_report_serializes_like_zwave_js()
    {
        var r = new FirmwareUpdateMetaDataReport(0xFFFF, false) { HardwareVersion = 0, AdditionalFirmwareIds = [0] };
        Assert.Equal("7A02" + "FFFF" + "0000" + "0000" + "00" + "01" + "00FF" + "0000" + "00" + "00", CcTest.Hex(r));
        var back = CcTest.Parse<FirmwareUpdateMetaDataReport>(CcTest.Hex(r));
        Assert.False(back.FirmwareUpgradable);
        Assert.Equal(new ushort[] { 0 }, back.AdditionalFirmwareIds);
        Assert.False(back.ContinuesToFunction);
    }

    [Fact]
    public void MetaData_report_with_truncated_target_list_is_unknown() =>
        Assert.NotNull(CcTest.Parse<UnknownCommand>("7A02" + "0086" + "0102" + "ABCD" + "FF" + "02" + "0028" + "0011").Reason);

    [Fact]
    public void Request_get_serializes_all_fields()
    {
        Assert.Equal("7A03" + "0086" + "0102" + "ABCD" + "00" + "0020" + "00",
            CcTest.Hex(new FirmwareUpdateRequestGet(0x86, 0x102, 0xABCD)));
        var full = new FirmwareUpdateRequestGet(0x86, 0x102, 0xABCD)
        {
            FirmwareTarget = 1, FragmentSize = 40, Activation = true, NonSecureTransfer = true, Resume = true, HardwareVersion = 7,
        };
        Assert.Equal("7A03" + "0086" + "0102" + "ABCD" + "01" + "0028" + "07" + "07", CcTest.Hex(full));
        var parsed = CcTest.Parse<FirmwareUpdateRequestGet>(CcTest.Hex(full));
        Assert.Equal((byte)1, parsed.FirmwareTarget);
        Assert.Equal((ushort)40, parsed.FragmentSize);
        Assert.True(parsed.Activation);
        Assert.True(parsed.NonSecureTransfer);
        Assert.True(parsed.Resume);
        Assert.Equal((byte)7, parsed.HardwareVersion);
    }

    [Fact]
    public void Request_report_flags()
    {
        var r = CcTest.Parse<FirmwareUpdateRequestReport>("7A04FF06");
        Assert.Equal(FirmwareUpdateRequestStatus.Ok, r.Status);
        Assert.True(r.Resume);
        Assert.True(r.NonSecureTransfer);
        Assert.Null(CcTest.Parse<FirmwareUpdateRequestReport>("7A0403").Resume);
        Assert.Equal("7A040300", CcTest.Hex(new FirmwareUpdateRequestReport(FirmwareUpdateRequestStatus.ErrorNotUpgradable)));
        Assert.True(new FirmwareUpdateRequestGet(1, 2, 3).IsExpectedReport(r));
    }

    [Fact]
    public void Fragment_get_masks_the_report_number()
    {
        var get = CcTest.Parse<FirmwareUpdateFragmentGet>("7A0502" + "8005");
        Assert.Equal(2, get.NumReports);
        Assert.Equal(5, get.ReportNumber);
        Assert.Equal("7A05020005", CcTest.Hex(new FirmwareUpdateFragmentGet(2, 5)));
    }

    [Fact]
    public void Status_report_with_and_without_wait_time()
    {
        var r = CcTest.Parse<FirmwareUpdateStatusReport>("7A07FF001E");
        Assert.Equal(FirmwareUpdateStatus.OkRestartPending, r.Status);
        Assert.Equal((ushort)30, r.WaitTime);
        var old = CcTest.Parse<FirmwareUpdateStatusReport>("7A0700");
        Assert.Equal(FirmwareUpdateStatus.ErrorChecksum, old.Status);
        Assert.Null(old.WaitTime);
        Assert.Equal("7A07010000", CcTest.Hex(new FirmwareUpdateStatusReport(FirmwareUpdateStatus.ErrorTransmissionFailed)));
    }

    [Fact]
    public void Activation_set_and_report()
    {
        Assert.Equal("7A08" + "0086" + "0102" + "ABCD" + "01", CcTest.Hex(new FirmwareUpdateActivationSet(0x86, 0x102, 0xABCD, 1)));
        Assert.Equal("7A08" + "0086" + "0102" + "ABCD" + "0102", CcTest.Hex(new FirmwareUpdateActivationSet(0x86, 0x102, 0xABCD, 1) { HardwareVersion = 2 }));
        var r = CcTest.Parse<FirmwareUpdateActivationReport>("7A09" + "0086" + "0102" + "ABCD" + "01" + "FF" + "02");
        Assert.Equal(FirmwareUpdateActivationStatus.Ok, r.ActivationStatus);
        Assert.Equal((byte)2, r.HardwareVersion);
        Assert.True(new FirmwareUpdateActivationSet(0x86, 0x102, 0xABCD, 1).IsExpectedReport(r));
    }

    [Fact]
    public void Prepare_get_and_report()
    {
        Assert.Equal("7A0A" + "0086" + "0102" + "00" + "0028" + "03", CcTest.Hex(new FirmwareUpdatePrepareGet(0x86, 0x102, 0, 40, 3)));
        var get = CcTest.Parse<FirmwareUpdatePrepareGet>("7A0A" + "0086" + "0102" + "00" + "0028" + "03");
        Assert.Equal((ushort)40, get.FragmentSize);
        var r = CcTest.Parse<FirmwareUpdatePrepareReport>("7A0B03ABCD");
        Assert.Equal(FirmwareDownloadStatus.ErrorNotDownloadable, r.Status);
        Assert.Equal(0xABCD, r.Checksum);
    }

    [Fact]
    public void Interview_reads_the_meta_data_on_the_root_only()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.FirmwareUpdateMetaData, 8, CommandClasses.FirmwareUpdateMetaData)
        {
            Responder = cc => cc is FirmwareUpdateMetaDataGet
                ? new FirmwareUpdateMetaDataReport(0x86, true) { AdditionalFirmwareIds = [0x11], SupportsResuming = true, ContinuesToFunction = false, SupportsActivation = false, SupportsNonSecureTransfer = false }
                : null,
        };
        ctx.Interview();
        Assert.Single(ctx.SentOf<FirmwareUpdateMetaDataGet>());
        Assert.Equal(true, ctx.Values[FirmwareUpdateMetaDataCc.FirmwareUpgradable]);
        Assert.Equal(new[] { 0x11 }, ctx.Values[FirmwareUpdateMetaDataCc.AdditionalFirmwareIds]);

        var endpoint = new ManagementInterviewFake(CommandClasses.FirmwareUpdateMetaData, 8) { EndpointIndex = 1 };
        endpoint.Interview();
        Assert.Empty(endpoint.Sent);
    }

    [Fact]
    public void Interview_timeout_is_not_an_error()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.FirmwareUpdateMetaData, 8);
        ctx.Interview();
        Assert.Contains(ctx.LogLines, l => l.Contains("timed out", StringComparison.Ordinal));
    }
}
