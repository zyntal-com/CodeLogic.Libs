using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

namespace DeviceProtocols.Tests.Cc;

public class VersionInterviewTests
{
    private static ManagementInterviewFake Root(Dictionary<CommandClasses, byte?> versions, bool softwareGet = true, params CommandClasses[] supported)
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Version, 3, supported)
        {
            Responder = get => get switch
            {
                VersionCommandClassGet g => versions.TryGetValue(g.RequestedCc, out var v) && v is { } version
                    ? new VersionCommandClassReport(g.RequestedCc, version) : null,
                VersionGet => new VersionReport(ZWaveLibraryType.EnhancedSlave, "7.18", ["1.2"], 1),
                VersionCapabilitiesGet => new VersionCapabilitiesReport(softwareGet),
                VersionZWaveSoftwareGet => new VersionZWaveSoftwareReport { SdkVersion = "7.18.1" },
                _ => null,
            },
        };
        return ctx;
    }

    [Fact]
    public void Root_interview_queries_versions_of_every_supported_cc()
    {
        var ctx = Root(new()
        {
            [CommandClasses.Version] = 3,
            [CommandClasses.Basic] = 2,
            [CommandClasses.BinarySwitch] = 2,
            [CommandClasses.Meter] = 0,
            [CommandClasses.Association] = null, // timeout
        }, true, CommandClasses.Version, CommandClasses.BinarySwitch, CommandClasses.Meter, CommandClasses.Association, CommandClasses.IPAssociation);

        ctx.Interview();

        var queried = ctx.SentOf<VersionCommandClassGet>().Select(g => g.RequestedCc).ToList();
        // Version first, Basic (not in the NIF) before the others, CCs we don't implement are skipped.
        Assert.Equal([CommandClasses.Version, CommandClasses.Basic, CommandClasses.BinarySwitch, CommandClasses.Meter, CommandClasses.Association], queried);
        Assert.Equal(3, ctx.Versions[CommandClasses.Version]);
        Assert.Equal(2, ctx.Versions[CommandClasses.Basic]);
        Assert.Equal(2, ctx.Versions[CommandClasses.BinarySwitch]);
        Assert.Equal(1, ctx.Versions[CommandClasses.Association]);
        Assert.Equal(0, ctx.Versions[CommandClasses.Meter]);
        Assert.False(ctx.SupportChanges[CommandClasses.Meter]);
        Assert.DoesNotContain(CommandClasses.Meter, ctx.Supported);
        // Basic support is decided by the Basic interview.
        Assert.False(ctx.SupportChanges.ContainsKey(CommandClasses.Basic));

        Assert.Single(ctx.SentOf<VersionGet>());
        Assert.Single(ctx.SentOf<VersionCapabilitiesGet>());
        Assert.Single(ctx.SentOf<VersionZWaveSoftwareGet>());
        Assert.Equal("7.18", ctx.Values[VersionCc.RootValue("protocolVersion")]);
        Assert.Equal("7.18.1", ctx.Values[VersionCc.RootValue("sdkVersion")]);
    }

    [Fact]
    public void Critical_and_secure_ccs_reported_as_unsupported_are_kept()
    {
        var ctx = Root(new()
        {
            [CommandClasses.Version] = 2,
            [CommandClasses.ManufacturerSpecific] = 0,
            [CommandClasses.Security] = 0,
            [CommandClasses.Security2] = 0,
        }, true, CommandClasses.Version, CommandClasses.ManufacturerSpecific, CommandClasses.Security, CommandClasses.Security2);
        ctx.GrantedClasses.Add(SecurityClass.S0Legacy);

        ctx.Interview();

        Assert.Equal(1, ctx.Versions[CommandClasses.ManufacturerSpecific]);
        Assert.Equal(1, ctx.Versions[CommandClasses.Security]);
        // No S2 class granted: S2 is really unsupported.
        Assert.Equal(0, ctx.Versions[CommandClasses.Security2]);
        Assert.False(ctx.SupportChanges[CommandClasses.Security2]);
        Assert.False(ctx.SupportChanges.ContainsKey(CommandClasses.Security));
        // Version CC version 2: no capabilities query.
        Assert.Empty(ctx.SentOf<VersionCapabilitiesGet>());
    }

    [Fact]
    public void Software_get_is_skipped_when_not_supported()
    {
        var ctx = Root(new() { [CommandClasses.Version] = 3 }, false, CommandClasses.Version);
        ctx.Interview();
        Assert.Single(ctx.SentOf<VersionCapabilitiesGet>());
        Assert.Empty(ctx.SentOf<VersionZWaveSoftwareGet>());
    }

    [Fact]
    public void Endpoint_interview_only_queries_ccs_the_root_lacks()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Version, 3, CommandClasses.BinarySwitch, CommandClasses.Meter)
        {
            EndpointIndex = 1,
            Responder = get => get is VersionCommandClassGet g ? new VersionCommandClassReport(g.RequestedCc, 2) : null,
        };
        ctx.RootVersions[CommandClasses.Basic] = 2;
        ctx.RootVersions[CommandClasses.BinarySwitch] = 2;

        ctx.Interview();

        Assert.Equal([CommandClasses.Meter], ctx.SentOf<VersionCommandClassGet>().Select(g => g.RequestedCc));
        Assert.Empty(ctx.SentOf<VersionGet>());
        Assert.Empty(ctx.SentOf<VersionCapabilitiesGet>());
        Assert.Equal(2, ctx.Versions[CommandClasses.Meter]);
    }

    [Fact]
    public void Version_is_interviewed_after_manufacturer_specific()
    {
        Assert.Equal(CommandClasses.ManufacturerSpecific, Assert.Single(CcRegistry.Get(CommandClasses.Version)!.Interviewer!.DependsOn));
    }
}

public class BatteryWakeUpInterviewTests
{
    [Fact]
    public void Battery_v1_queries_the_level_only()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Battery, 1, CommandClasses.Battery)
        {
            Responder = get => get is BatteryGet ? new BatteryReport(55) : null,
        };
        ctx.Interview();
        Assert.IsType<BatteryGet>(Assert.Single(ctx.Sent));
        Assert.Equal(55, ctx.Values[new ValueId(CommandClasses.Battery, 0, "level")]);
    }

    [Fact]
    public void Battery_v2_also_queries_the_health()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Battery, 2, CommandClasses.Battery)
        {
            Responder = get => get switch
            {
                BatteryGet => CcTest.Parse<BatteryReport>("8003370000", 2),
                BatteryHealthGet => new BatteryHealthReport(90, 21.5),
                _ => null,
            },
        };
        var refresh = CcRegistry.Get(CommandClasses.Battery)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None).GetAwaiter().GetResult();
        Assert.False(refresh.IsFailure);
        Assert.Equal(2, ctx.Sent.Count);
        Assert.IsType<BatteryHealthGet>(ctx.Sent[1]);
        Assert.Equal(90, ctx.Values[new ValueId(CommandClasses.Battery, 0, "maximumCapacity")]);
        Assert.Equal(21.5, ctx.Values[new ValueId(CommandClasses.Battery, 0, "temperature")]);
    }

    private static ManagementInterviewFake WakeUp(byte version, Func<CommandClass, CommandClass?> responder, ushort nodeId = 2, bool listening = false) =>
        new(CommandClasses.WakeUp, version, CommandClasses.WakeUp) { Responder = responder, NodeId = nodeId, IsListeningOrFlirs = listening };

    [Fact]
    public void Wake_up_points_notifications_at_the_controller_and_keeps_the_interval()
    {
        var ctx = WakeUp(2, get => get switch
        {
            WakeUpIntervalCapabilitiesGet => new WakeUpIntervalCapabilitiesReport(600, 86400, 3600, 60),
            WakeUpIntervalGet => new WakeUpIntervalReport(7200, 5),
            _ => null,
        });
        ctx.Interview();

        var set = Assert.Single(ctx.SentOf<WakeUpIntervalSet>());
        Assert.Equal(7200u, set.WakeUpInterval);
        Assert.Equal(1, set.ControllerNodeId);
        Assert.Equal(1, ctx.Values[WakeUpCc.ControllerNodeId]);
        Assert.Equal(86400, ctx.Values[new ValueId(CommandClasses.WakeUp, 0, "maxWakeUpInterval")]);
    }

    [Fact]
    public void Wake_up_interval_is_clamped_but_never_is_kept()
    {
        var clamped = WakeUp(2, get => get switch
        {
            WakeUpIntervalCapabilitiesGet => new WakeUpIntervalCapabilitiesReport(600, 3600, 1800, 60),
            WakeUpIntervalGet => new WakeUpIntervalReport(60, 0),
            _ => null,
        });
        clamped.Interview();
        Assert.Equal(600u, Assert.Single(clamped.SentOf<WakeUpIntervalSet>()).WakeUpInterval);

        var never = WakeUp(2, get => get switch
        {
            WakeUpIntervalCapabilitiesGet => new WakeUpIntervalCapabilitiesReport(600, 3600, 1800, 60),
            WakeUpIntervalGet => new WakeUpIntervalReport(0, 0),
            _ => null,
        });
        never.Interview();
        Assert.Equal(0u, Assert.Single(never.SentOf<WakeUpIntervalSet>()).WakeUpInterval);
    }

    [Fact]
    public void Wake_up_without_a_report_leaves_the_interval_alone()
    {
        // zwave-js writes 6 hours here; on a real LC-13 (at most 900 s) one lost answer was enough for that.
        var ctx = WakeUp(1, _ => null);
        ctx.Interview(fails: true);
        Assert.Equal(3, ctx.SentOf<WakeUpIntervalGet>().Count());
        Assert.Empty(ctx.SentOf<WakeUpIntervalSet>());
    }

    [Fact]
    public void Wake_up_already_pointing_at_us_is_left_alone()
    {
        var ctx = WakeUp(1, get => get is WakeUpIntervalGet ? new WakeUpIntervalReport(3600, 1) : null);
        ctx.Interview();
        Assert.Empty(ctx.SentOf<WakeUpIntervalSet>());
    }

    [Fact]
    public void Wake_up_is_skipped_for_the_controller_endpoints_and_listening_nodes()
    {
        var own = WakeUp(2, _ => null, nodeId: 1);
        own.Interview();
        Assert.Empty(own.Sent);

        var listening = WakeUp(2, _ => null, listening: true);
        listening.Interview();
        Assert.Empty(listening.Sent);

        var endpoint = new ManagementInterviewFake(CommandClasses.WakeUp, 2, CommandClasses.WakeUp) { EndpointIndex = 1 };
        endpoint.Interview();
        Assert.Empty(endpoint.Sent);
    }
}
