using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

namespace DeviceProtocols.Tests.Cc;

/// <summary>Behaviour of the management and encapsulation CCs that has to match zwave-js.</summary>
public class ManagementParityTests
{
    private static UnknownCommand Rejected(string hex, byte version = 1)
    {
        var unknown = Assert.IsType<UnknownCommand>(CcRegistry.Parse(Convert.FromHexString(hex), 2, CcTest.Context(version)));
        Assert.NotNull(unknown.Reason);
        return unknown;
    }

    // ── Basic ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(255, "2001FF")]
    [InlineData(55, "200137")]
    public void Basic_target_value_covers_the_whole_byte(int value, string expected) =>
        Assert.Equal(expected, CcTest.Hex(CcRegistry.Get(CommandClasses.Basic)!.SetValue!(BasicCc.TargetValue(), value, ValueSetOptions.None)!));

    [Fact]
    public void Basic_report_always_has_three_fields()
    {
        Assert.Equal("200337FEFE", CcTest.Hex(new BasicReport(55)));
        Assert.Equal("2003374201", CcTest.Hex(new BasicReport(55, 66, Duration.FromTime(TimeSpan.FromSeconds(1)))));
    }

    [Fact]
    public void Basic_report_with_an_unknown_target_stores_it_and_a_reserved_level_is_rejected()
    {
        var values = CcTest.Values(CcTest.Parse<BasicReport>("200337FE00"));
        Assert.True(values.ContainsKey(BasicCc.TargetValue()));
        Assert.Null(values[BasicCc.TargetValue()]);
        Assert.False(CcTest.Values(CcTest.Parse<BasicReport>("200337")).ContainsKey(BasicCc.TargetValue()));
        Rejected("200364");
        Assert.Null(CcTest.Parse<BasicReport>("2003FE").CurrentValue);
    }

    [Fact]
    public void Basic_interview_decides_the_support()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Basic, 1) { Responder = _ => new BasicReport(10) };
        ctx.Interview();
        Assert.Contains(CommandClasses.Basic, ctx.Supported);
        Assert.True(ctx.Metadata[BasicCc.TargetValue()].Writeable);
        Assert.True(ctx.Metadata[BasicCc.RestorePrevious()].Writeable);

        foreach (var answer in new CommandClass?[] { null, new BasicReport(null) })
        {
            ctx = new ManagementInterviewFake(CommandClasses.Basic, 1) { Responder = _ => answer };
            ctx.Interview();
            Assert.DoesNotContain(CommandClasses.Basic, ctx.Supported);
        }
    }

    // ── Version ─────────────────────────────────────────────────────────────

    [Fact]
    public void Version_report_always_has_hardware_version_and_firmware_count()
    {
        Assert.Equal("86120107010203" + "0000", CcTest.Hex(new VersionReport(ZWaveLibraryType.StaticController, "7.1", ["2.3"], null)));
        Assert.Equal("86120107010203" + "05010405", CcTest.Hex(new VersionReport(ZWaveLibraryType.StaticController, "7.1", ["2.3", "4.5"], 5)));
    }

    [Fact]
    public void Version_software_report_serializes()
    {
        var report = new VersionZWaveSoftwareReport
        {
            SdkVersion = "7.18.3",
            ApplicationFrameworkApiVersion = "10.18.3",
            ApplicationFrameworkBuildNumber = 273,
            ApplicationVersion = "1.2.0",
            ApplicationBuildNumber = 43707,
        };
        const string hex = "8618" + "071203" + "0A12030111" + "0000000000" + "0000000000" + "010200AABB";
        Assert.Equal(hex, CcTest.Hex(report));
        var parsed = CcTest.Parse<VersionZWaveSoftwareReport>(hex);
        Assert.Equal("10.18.3", parsed.ApplicationFrameworkApiVersion);
        Assert.Null(parsed.HostInterfaceVersion);
        Assert.Equal((ushort?)43707, parsed.ApplicationBuildNumber);
    }

    [Fact]
    public void Version_interview_asks_for_controlled_ccs_without_promoting_them()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Version, 1, CommandClasses.BinarySwitch)
        {
            Responder = get => get is VersionCommandClassGet g ? new VersionCommandClassReport(g.RequestedCc, 2) : null,
        };
        ctx.Controlled.Add(CommandClasses.MultilevelSwitch);
        ctx.Interview();
        Assert.Equal(2, ctx.Versions[CommandClasses.MultilevelSwitch]);
        Assert.DoesNotContain(CommandClasses.MultilevelSwitch, ctx.Supported);
    }

    // ── Manufacturer Specific, Application Status, Device Reset Locally ─────

    [Fact]
    public void Device_specific_report_serializes_text_and_bytes()
    {
        Assert.Equal("72070103414243", CcTest.Hex(new ManufacturerSpecificDeviceSpecificReport(DeviceIdType.SerialNumber, "ABC")));
        Assert.Equal("7207022201AB", CcTest.Hex(new ManufacturerSpecificDeviceSpecificReport(DeviceIdType.PseudoRandom, [0x01, 0xAB])));
        Assert.Equal("72070122" + "01AB", CcTest.Hex(CcTest.Parse<ManufacturerSpecificDeviceSpecificReport>("7207012201AB")));
        // At most 31 bytes.
        Assert.Equal("7207011F" + string.Concat(Enumerable.Repeat("41", 31)),
            CcTest.Hex(new ManufacturerSpecificDeviceSpecificReport(DeviceIdType.SerialNumber, new string('A', 40))));
    }

    [Fact]
    public void Device_specific_report_is_validated_and_cut_at_nul()
    {
        Rejected("7207000141"); // factory default is not a report type
        Rejected("72070100"); // empty
        var report = CcTest.Parse<ManufacturerSpecificDeviceSpecificReport>("7207010441420043");
        Assert.Equal("AB", report.DeviceId);
        Assert.Equal("SerialNumber", Assert.Single(report.GetValues()).Id.PropertyKey);
    }

    [Fact]
    public void Application_status_accepts_a_missing_wait_time_and_only_status_zero()
    {
        Assert.Equal(0, CcTest.Parse<ApplicationBusy>("220100").WaitTime);
        Assert.Equal(0, CcTest.Parse<ApplicationBusy>("22010005").WaitTime);
        Assert.Equal(5, CcTest.Parse<ApplicationBusy>("22010105").WaitTime);
        Rejected("220201");
    }

    [Fact]
    public void Device_reset_locally_with_a_payload_is_rejected() => Rejected("5A0101");

    // ── Battery ─────────────────────────────────────────────────────────────

    private static ValueId Battery(string property) => new(CommandClasses.Battery, 0, property);

    [Fact]
    public void Battery_levels_above_100_are_rejected()
    {
        Rejected("800365");
        Rejected("8005" + "50"); // the health report needs the temperature field
    }

    [Fact]
    public void Battery_low_warning_keeps_the_last_level()
    {
        var values = CcTest.Values(CcTest.Parse<BatteryReport>("8003FF"));
        Assert.False(values.ContainsKey(Battery("level")));
        Assert.Equal(true, values[Battery("isLow")]);
    }

    [Fact]
    public void Battery_disconnected_clears_level_and_charging_status()
    {
        var report = CcTest.Parse<BatteryReport>("8003006001", 2);
        var values = CcTest.Values(report);
        Assert.Null(values[Battery("level")]);
        Assert.Null(values[Battery("chargingStatus")]);
        Assert.Equal(true, values[Battery("rechargeable")]);
        Assert.Equal("Charging", report.GetValues().Single(v => v.Id == Battery("chargingStatus")).Metadata!.States![1]);
        // CC:0080.02.03.11.010
        Assert.Equal("8003000001", CcTest.Hex(new BatteryReport(80) { ChargingStatus = BatteryChargingStatus.Discharging, Disconnected = true }));
    }

    [Fact]
    public void Battery_fields_of_later_versions_are_only_stored_when_supported()
    {
        // "Disconnected" in the trailing bytes of a version 1 node means nothing.
        var v1 = CcTest.Values(CcTest.Parse<BatteryReport>("8003374001"));
        Assert.Equal(55, v1[Battery("level")]);
        Assert.False(v1.ContainsKey(Battery("chargingStatus")));

        Assert.False(CcTest.Values(CcTest.Parse<BatteryReport>("8003374002", 2)).ContainsKey(Battery("lowTemperatureStatus")));
        Assert.Equal(true, CcTest.Values(CcTest.Parse<BatteryReport>("8003374002", 3))[Battery("lowTemperatureStatus")]);
    }

    [Theory]
    [InlineData("80035F", 7, true)]
    [InlineData("80035F", 8, false)] // the node idles it itself
    [InlineData("800359", 7, false)]
    [InlineData("8003FF", 7, false)]
    public void Full_battery_idles_the_level_notification(string hex, byte version, bool idles)
    {
        var status = NotificationCc.NotificationVariable("Power Management", "Battery level status");
        var updates = CcTest.Parse<BatteryReport>(hex, version).GetValues(id => id == status ? 1 : null).ToList();
        Assert.Equal(idles, updates.Any(u => u.Id == status && u.Value is 0));
        Assert.DoesNotContain(CcTest.Parse<BatteryReport>(hex, version).GetValues(_ => null), u => u.Id == status);
    }

    [Fact]
    public void Battery_values_can_all_be_polled()
    {
        var poll = CcRegistry.Get(CommandClasses.Battery)!.PollValue!;
        foreach (var p in new[] { "level", "chargingStatus", "rechargeable", "backup", "overheating", "lowFluid", "rechargeOrReplace", "lowTemperatureStatus", "disconnected" })
            Assert.IsType<BatteryGet>(poll(Battery(p)));
        Assert.IsType<BatteryHealthGet>(poll(Battery("maximumCapacity")));
        Assert.IsType<BatteryHealthGet>(poll(Battery("temperature")));
        Assert.Null(poll(Battery("other")));
    }

    // ── Wake Up ─────────────────────────────────────────────────────────────

    [Fact]
    public void Wake_up_interval_metadata_uses_the_capabilities()
    {
        var stored = CcTest.Values(new WakeUpIntervalCapabilitiesReport(600, 86400, 3600, 60));
        var md = new WakeUpIntervalReport(7200, 1).GetValues(id => stored.GetValueOrDefault(id)).Single(v => v.Id == WakeUpCc.WakeUpInterval).Metadata!;
        Assert.Equal(0, md.Min);
        Assert.Equal(86400, md.Max);
        Assert.Equal(3600, md.Default);
        Assert.Equal("Disabled", md.States![0]);

        var plain = new WakeUpIntervalReport(7200, 1).GetValues(_ => null).Single(v => v.Id == WakeUpCc.WakeUpInterval).Metadata!;
        Assert.Equal(0xFFFFFF, plain.Max);
        Assert.Null(plain.States);
    }

    // ── Association ─────────────────────────────────────────────────────────

    [Fact]
    public void Lifeline_group_follows_zwave_plus_of_the_root_device()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Association, 2, CommandClasses.Association) { EndpointIndex = 1 };
        Assert.Empty(AssociationLifeline.LifelineGroupIds(ctx));
        ctx.RootVersions[CommandClasses.ZWavePlusInfo] = 2;
        Assert.Equal([1], AssociationLifeline.LifelineGroupIds(ctx));
    }

    // ── Multi Channel ───────────────────────────────────────────────────────

    [Fact]
    public void Multi_channel_reports_serialize()
    {
        Assert.Equal("6008C00300", CcTest.Hex(new MultiChannelEndPointReport(true, true, 3, null)));
        Assert.Equal("600F04010B", CcTest.Hex(new MultiChannelAggregatedMembersReport(4, [1, 2, 4])));
        Assert.Equal("600F04020101", CcTest.Hex(new MultiChannelAggregatedMembersReport(4, [1, 9])));
        Assert.Equal("600F040100", CcTest.Hex(new MultiChannelAggregatedMembersReport(4, [])));
        // The source endpoint survives a round trip.
        Assert.Equal("600D0300250300", CcTest.Hex(CcTest.Parse<MultiChannelEncapsulation>("600D0300250300")));
    }

    [Fact]
    public void Multi_channel_answers_come_from_the_addressed_endpoint()
    {
        var sent = new MultiChannelEncapsulation(new BasicGet(), 2);
        Assert.True(sent.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulation>("600D0200200332")));
        Assert.False(sent.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulation>("600D0300200332")));
        Assert.False(sent.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulation>("600D02002002")));
        // GH#938: also a version 1 answer.
        Assert.True(sent.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulationV1>("600602200332")));

        // A command to several endpoints is never answered.
        var mask = new MultiChannelEncapsulation(new BasicGet(), 0, [1, 2, 3]);
        Assert.False(mask.ExpectsReport);
        Assert.False(mask.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulation>("600D0200200332")));

        var v1 = new MultiChannelEncapsulationV1(new BasicGet(), 2);
        Assert.True(v1.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulationV1>("600602200332")));
        Assert.False(v1.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulationV1>("600603200332")));
    }

    [Fact]
    public void Multi_channel_v1_frame_in_v2_format_is_understood()
    {
        var parsed = CcTest.Parse<MultiChannelEncapsulationV1>("60060200250300");
        Assert.Equal(2, Assert.IsType<BinarySwitchReport>(parsed.Encapsulated).EndpointIndex);
    }

    [Theory]
    [InlineData("60042500")]
    [InlineData("6005250300")]
    public void Multi_channel_v1_discovery_has_exact_lengths(string hex) => Rejected(hex);

    [Fact]
    public void End_point_find_segments_merge()
    {
        var merged = MultiChannelEndPointFindReport.Merge(
            [CcTest.Parse<MultiChannelEndPointFindReport>("600C01FFFF0102"), CcTest.Parse<MultiChannelEndPointFindReport>("600C00FFFF03")]);
        Assert.Equal([1, 2, 3], merged.FoundEndpoints);
        Assert.Equal(0, merged.ReportsToFollow);
        Assert.Equal(2, merged.NodeId);
    }

    [Fact]
    public void End_point_find_is_only_sent_from_version_3()
    {
        foreach (var version in new byte[] { 2, 3 })
        {
            var ctx = new ManagementInterviewFake(CommandClasses.MultiChannel, version, CommandClasses.MultiChannel)
            {
                Responder = get => get switch
                {
                    MultiChannelEndPointGet => new MultiChannelEndPointReport(false, true, 2, null),
                    MultiChannelCapabilityGet g => new MultiChannelCapabilityReport(g.RequestedEndpoint, false, false, new DeviceClass(0, 0x10, 1),
                        new CommandClassList([CommandClasses.BinarySwitch], [])),
                    _ => null,
                },
            };
            ctx.Interview();
            Assert.Equal(version >= 3 ? 1 : 0, ctx.SentOf<MultiChannelEndPointFind>().Count);
            Assert.Equal(new byte[] { 1, 2 }, ctx.Values[MultiChannelCc.EndpointIndizes]);
            // Identical endpoints are asked once.
            Assert.Single(ctx.SentOf<MultiChannelCapabilityGet>());
            Assert.Equal(new[] { CommandClasses.BinarySwitch }, ctx.Values[MultiChannelCc.EndpointCcs(2)]);
        }
    }

    [Fact]
    public void Multi_channel_v1_discovery_asks_every_cc_that_can_be_on_an_endpoint()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.MultiChannel, 1, CommandClasses.MultiChannel, CommandClasses.Version,
            CommandClasses.BinarySwitch, CommandClasses.CentralScene, CommandClasses.FirmwareUpdateMetaData, CommandClasses.NodeNamingAndLocation)
        {
            Responder = get => get is MultiChannelGetV1 g ? new MultiChannelReportV1(g.RequestedCc, g.RequestedCc == CommandClasses.BinarySwitch ? (byte)2 : (byte)1) : null,
        };
        ctx.Interview();
        Assert.Equal([CommandClasses.Version, CommandClasses.BinarySwitch], ctx.SentOf<MultiChannelGetV1>().Select(g => g.RequestedCc));
        Assert.Equal(new byte[] { 1, 2 }, ctx.Values[MultiChannelCc.EndpointIndizes]);
        Assert.Equal(new[] { CommandClasses.BinarySwitch }, ctx.Values[MultiChannelCc.EndpointCcs(2)]);
        Assert.Equal(2, ctx.Values[new ValueId(CommandClasses.MultiChannel, 0, "individualEndpointCount")]);
        Assert.Equal(false, ctx.Values[new ValueId(CommandClasses.MultiChannel, 0, "endpointsHaveIdenticalCapabilities")]);
    }

    // ── Supervision, Transport Service, Security ────────────────────────────

    [Fact]
    public void Supervision_get_ignores_a_wrong_length_byte()
    {
        Assert.IsType<BinarySwitchSet>(CcTest.Parse<SupervisionGet>("6C0185092501FF").Encapsulated);
        Rejected("6C018500");
    }

    [Fact]
    public void Transport_service_subsequent_segment_with_header_extension_round_trips()
    {
        var hex = CcTest.Hex(new TransportServiceSubsequentSegment(300, 39, 3, [1, 2, 3], [0xAA, 0xBB]));
        Assert.StartsWith("55E12C382702AABB010203", hex);
        var parsed = CcTest.Parse<TransportServiceSubsequentSegment>(hex);
        Assert.Equal([0xAA, 0xBB], parsed.HeaderExtension!);
        Assert.Equal([1, 2, 3], parsed.PartialDatagram);
        Assert.Equal(39, parsed.DatagramOffset);

        Rejected(CcTest.Hex(new TransportServiceSubsequentSegment(300, 39, 3, new byte[40])));
    }

    [Fact]
    public void S0_nonce_and_key_lengths_are_validated()
    {
        Assert.Throws<ArgumentException>(() => new SecurityNonceReport(new byte[7]));
        Assert.Throws<ArgumentException>(() => new SecurityNetworkKeySet(new byte[15]));
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void S0_halves_merge_only_within_their_sequence(byte secondCounter, bool merges)
    {
        var key = new byte[16];
        var manager = new SecurityManagerS0(key, 1, TimeSpan.FromSeconds(5));
        var context = new CcContext { OwnNodeId = 1, SecurityManagerS0 = manager, GetSupportedVersion = (_, _, _) => 1 };

        SecurityCommandEncapsulation Half(byte control, params byte[] part)
        {
            var nonce = manager.GenerateNonce(2)!;
            byte[] iv = [1, 2, 3, 4, 5, 6, 7, 8];
            var encrypted = S0Crypto.Ofb(manager.EncryptionKey, [.. iv, .. nonce], [control, .. part]);
            byte[] auth = [.. iv, .. nonce, 0x81, 2, 1, (byte)encrypted.Length, .. encrypted];
            byte[] frame = [0x98, 0x81, .. iv, .. encrypted, nonce[0], .. S0Crypto.ComputeMac(auth, manager.AuthKey)];
            return Assert.IsType<SecurityCommandEncapsulation>(CcRegistry.Parse(frame, 2, context));
        }

        var first = Half(0x10 | 3, 0x25, 0x01);
        var second = Half((byte)(0x30 | secondCounter), 0xFF);
        Assert.True(first.ExpectMoreMessages);
        if (merges)
        {
            second.MergePartial(first, context);
            Assert.IsType<BinarySwitchSet>(second.Encapsulated);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => second.MergePartial(first, context));
        }
    }

    [Fact]
    public void S2_key_commands_name_exactly_one_key()
    {
        Assert.Equal(SecurityClass.S0Legacy, CcTest.Parse<Security2NetworkKeyGet>("9F0980").RequestedKey);
        Rejected("9F0909"); // a known and an unknown bit
        Rejected("9F0903");
    }

    [Fact]
    public void S2_multicast_group_is_found_after_an_unknown_critical_extension()
    {
        const byte group = 7;
        var manager = new SecurityManager2();
        manager.StorePeerMpan(2, group, new byte[16]);
        var context = new CcContext { OwnNodeId = 1, HomeId = 1, SecurityManager2 = manager, GetSupportedVersion = (_, _, _) => 1 };
        // Unknown critical extension (more to follow), then MGRP, then 8 tag bytes.
        byte[] frame = [0x9F, 0x03, 0x05, 0x01, 0x02, 0xFF, 0x03, 0x43, group, .. new byte[8]];
        var unknown = Assert.IsType<UnknownCommand>(CcRegistry.Parse(frame, 2, context, frameType: FrameType.Multicast));
        Assert.Equal("Invalid S2 extension.", unknown.Reason);
    }
}
