using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

// Ported from zwave-js cc/src/cc/NoOperationCC.ts, BasicCC.ts (v2), VersionCC.ts (v3), ManufacturerSpecificCC.ts (v2),
// ZWavePlusCC.ts (v2), ApplicationStatusCC.ts (v1), DeviceResetLocallyCC.ts (v1), HailCC.ts (v1).

// ── No Operation (0x00) ──────────────────────────────────────────────────────

/// <summary>No Operation CC (0x00): an empty frame, used to ping nodes.</summary>
public static class NoOperationCc
{
    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.NoOperation, 1,
        new Dictionary<byte, CcParser> { [0] = (_, _) => new NoOperation() }) { NeverSecure = true };
}

/// <summary>The No Operation frame (just the CC byte).</summary>
public sealed class NoOperation : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.NoOperation;

    /// <inheritdoc/>
    public override byte Command => 0;
}

// ── Basic (0x20) ─────────────────────────────────────────────────────────────

/// <summary>Basic CC (0x20): the generic level every device maps somewhere.</summary>
public static class BasicCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"currentValue".</summary>
    public static ValueId CurrentValue(byte endpoint = 0) => new(CommandClasses.Basic, endpoint, "currentValue");
    /// <summary>"targetValue".</summary>
    public static ValueId TargetValue(byte endpoint = 0) => new(CommandClasses.Basic, endpoint, "targetValue");
    /// <summary>"duration".</summary>
    public static ValueId DurationValue(byte endpoint = 0) => new(CommandClasses.Basic, endpoint, "duration");
    /// <summary>"restorePrevious".</summary>
    public static ValueId RestorePrevious(byte endpoint = 0) => new(CommandClasses.Basic, endpoint, "restorePrevious");
    /// <summary>"event": a Basic Set received from the node.</summary>
    public static ValueId Event(byte endpoint = 0) => new(CommandClasses.Basic, endpoint, "event");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Basic, 2, new Dictionary<byte, CcParser>
    {
        [Set] = BasicSet.Parse,
        [Get] = (_, _) => new BasicGet(),
        [Report] = BasicReport.Parse,
    })
    {
        Interviewer = new BasicInterviewer(),
        SetValue = (id, value, _) => id.Property switch
        {
            "targetValue" => new BasicSet((byte)Math.Clamp(Cch.ToInt(value), 0, 255)),
            "restorePrevious" => new BasicSet(0xFF),
            _ => null,
        },
        PollValue = id => id.Property is "currentValue" or "targetValue" or "duration" ? new BasicGet() : null,
        CurrentValueFor = id => id.Property == "targetValue" ? CurrentValue(id.Endpoint) : null,
    };

    internal static ValueMetadata TargetValueMetadata { get; } = ValueMetadata.Number("Target value", 0, 255);

    private static ValueMetadata RestorePreviousMetadata { get; } = ValueMetadata.WriteOnly(ValueKind.Boolean, "Restore previous value") with
    {
        States = new Dictionary<long, string> { [1] = "Restore" },
    };

    private sealed class BasicInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // Assume that Basic CC is supported (it is never in the NIF), so its values are handled correctly.
            ctx.SetSupported(CommandClasses.Basic, true);
            ctx.Log("querying Basic CC state...");
            var resp = await ctx.GetAsync(new BasicGet(), ct).ConfigureAwait(false);
            if (resp.IsFailure || resp.Value!.CurrentValue is null)
            {
                // SDS14223: no Basic Report means Basic CC is not supported.
                ctx.Log("No response to Basic Get command, assuming Basic CC is unsupported...");
                ctx.SetSupported(CommandClasses.Basic, false);
                return Result.Success();
            }
            // The writeable values exist on every version, also when the report does not carry them.
            ctx.SetMetadata(TargetValue(ctx.EndpointIndex), TargetValueMetadata);
            ctx.SetMetadata(RestorePrevious(ctx.EndpointIndex), RestorePreviousMetadata);
            return Result.Success();
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct) =>
            (await ctx.GetAsync(new BasicGet(), ct).ConfigureAwait(false)).Ok();
    }
}

/// <summary>Sets the level (0–99, 0xFF = restore the last level).</summary>
/// <param name="targetValue">The level.</param>
public sealed class BasicSet(byte targetValue) : CommandClass
{
    /// <summary>The level.</summary>
    public byte TargetValue => targetValue;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Basic;

    /// <inheritdoc/>
    public override byte Command => BasicCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(targetValue);

    /// <summary>A Basic Set from a node is reported as the stateless "event" value.</summary>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("event"), (int)targetValue,
            new ValueMetadata { Kind = ValueKind.Number, Label = "Event value", Min = 0, Max = 255, Stateless = true }, IsEvent: true);
    }

    internal static BasicSet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Asks for the level.</summary>
public sealed class BasicGet : CcGet<BasicReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Basic;

    /// <inheritdoc/>
    public override byte Command => BasicCc.Get;
}

/// <summary>The level.</summary>
/// <param name="currentValue">0–99, null when unknown.</param>
/// <param name="targetValue">Target (v2).</param>
/// <param name="duration">Remaining duration (v2).</param>
public sealed class BasicReport(int? currentValue, int? targetValue = null, Duration? duration = null) : CommandClass
{
    /// <summary>Current level.</summary>
    public int? CurrentValue => currentValue;

    /// <summary>Target level.</summary>
    public int? TargetValue => targetValue;

    /// <summary>Remaining duration.</summary>
    public Duration? RemainingDuration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Basic;

    /// <inheritdoc/>
    public override byte Command => BasicCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        // Always all three fields, unknown when not given: version 1 nodes ignore what they do not know.
        writer.Byte((byte)(currentValue ?? 0xFE)).Byte((byte)(targetValue ?? 0xFE))
            .Byte((duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Unknown).Encode());
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("currentValue"), currentValue, ValueMetadata.ReadOnlyNumber("Current value", 0, 99));
        // A version 2 report (with a duration) can also say that the target is unknown.
        if (targetValue is not null || duration is not null)
            yield return new ValueUpdate(Value("targetValue"), targetValue, BasicCc.TargetValueMetadata);
        if (duration is not null)
            yield return new ValueUpdate(Value("duration"), duration, new ValueMetadata { Kind = ValueKind.Duration, Label = "Remaining duration" });
    }

    internal static BasicReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var level = r.ReadByte();
        if (level is > 99 and < 0xFE) throw new ArgumentException($"Invalid Basic value {level}.");
        var current = CcEncoding.ParseLevel(level) as int?;
        if (r.Remaining >= 2)
            return new BasicReport(current, CcEncoding.ParseLevel(r.ReadByte()) as int?, global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(r.ReadByte()));
        return new BasicReport(current);
    }
}

// ── Version (0x86) ───────────────────────────────────────────────────────────

/// <summary>Version CC (0x86). Its interview is part of the node interview (it decides the CC versions).</summary>
public static class VersionCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x11;
    /// <summary>Report.</summary>
    public const byte Report = 0x12;
    /// <summary>CommandClassGet.</summary>
    public const byte CommandClassGet = 0x13;
    /// <summary>CommandClassReport.</summary>
    public const byte CommandClassReport = 0x14;
    /// <summary>CapabilitiesGet.</summary>
    public const byte CapabilitiesGet = 0x15;
    /// <summary>CapabilitiesReport.</summary>
    public const byte CapabilitiesReport = 0x16;
    /// <summary>ZWaveSoftwareGet.</summary>
    public const byte ZWaveSoftwareGet = 0x17;
    /// <summary>ZWaveSoftwareReport.</summary>
    public const byte ZWaveSoftwareReport = 0x18;

    /// <summary>A root value of the CC.</summary>
    public static ValueId RootValue(string property) => new(CommandClasses.Version, 0, property);

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Version, 3, new Dictionary<byte, CcParser>
    {
        [Get] = (_, _) => new VersionGet(),
        [Report] = VersionReport.Parse,
        [CommandClassGet] = (f, _) => new VersionCommandClassGet((CommandClasses)f.Reader().ReadByte()),
        [CommandClassReport] = VersionCommandClassReport.Parse,
        [CapabilitiesGet] = (_, _) => new VersionCapabilitiesGet(),
        [CapabilitiesReport] = VersionCapabilitiesReport.Parse,
        [ZWaveSoftwareGet] = (_, _) => new VersionZWaveSoftwareGet(),
        [ZWaveSoftwareReport] = VersionZWaveSoftwareReport.Parse,
    })
    {
        Interviewer = new VersionInterviewer(),
    };

    /// <summary>
    /// Interview of Version CC (zwave-js <c>VersionCC.interview</c>): on the root the Version CC version and the node
    /// versions, then the version of every supported CC (recorded with <see cref="ICcInterviewContext.SetVersion"/>;
    /// version 0 marks the CC unsupported), then on version 3 the capabilities and Z-Wave software versions.
    /// </summary>
    /// <remarks>
    /// zwave-js sends all queries through the root device's API, also when interviewing an endpoint; the interview
    /// context decides how commands of an endpoint interview are addressed. Controlled-only CCs are not queried: the
    /// context only lists supported CCs.
    /// </remarks>
    private sealed class VersionInterviewer : ICcInterviewer
    {
        // zwave-js: Version is the second CC after Manufacturer Specific.
        public IReadOnlyList<CommandClasses> DependsOn { get; } = [CommandClasses.ManufacturerSpecific];

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            var versionCcVersion = ctx.Version;

            // Version information only changes with firmware updates and is only relevant on the root.
            if (ctx.EndpointIndex == 0)
            {
                if (await QueryCcVersionAsync(ctx, CommandClasses.Version, ct).ConfigureAwait(false) is { } vv)
                    versionCcVersion = Math.Min(vv, Definition.ImplementedVersion);

                ctx.Log("querying node versions...");
                var versions = await ctx.GetAsync(new VersionGet(), ct).ConfigureAwait(false);
                if (versions.IsSuccess)
                {
                    var r = versions.Value!;
                    ctx.Log($"received response for node versions: library type {r.LibraryType}, protocol version {r.ProtocolVersion}, "
                        + $"firmware versions {string.Join(", ", r.FirmwareVersions)}"
                        + (r.HardwareVersion is { } hw ? $", hardware version {hw}" : ""));
                }
            }

            ctx.Log("querying CC versions...");
            List<CommandClasses> toQuery = [];
            // Basic CC is not in the NIF: query it on the root, or on an endpoint when the root does not support it.
            if (ctx.EndpointIndex == 0 || ctx.CcContext.GetSupportedVersion(ctx.NodeId, 0, CommandClasses.Basic) == 0)
                toQuery.Add(CommandClasses.Basic);
            foreach (var cc in ctx.SupportedCommandClasses.ToList())
            {
                if (cc is CommandClasses.Version or CommandClasses.Basic) continue;
                // Skip endpoint CCs that the root device also supports.
                if (ctx.EndpointIndex > 0 && ctx.CcContext.GetSupportedVersion(ctx.NodeId, 0, cc) > 0) continue;
                toQuery.Add(cc);
            }
            // CCs the node only controls have a version too (they stay controlled).
            foreach (var cc in CcRegistry.Definitions.Select(d => d.CommandClass).Where(c => ctx.Controls(c) && !ctx.Supports(c)).Order())
            {
                if (cc is CommandClasses.Version or CommandClasses.Basic) continue;
                if (ctx.EndpointIndex > 0 && ctx.CcContext.GetSupportedVersion(ctx.NodeId, 0, cc) > 0) continue;
                toQuery.Add(cc);
            }
            foreach (var cc in toQuery) await QueryCcVersionAsync(ctx, cc, ct).ConfigureAwait(false);

            // Capabilities (root only, version 3).
            if (ctx.EndpointIndex == 0 && versionCcVersion >= 3)
            {
                ctx.Log("querying if Z-Wave Software Get is supported...");
                var caps = await ctx.GetAsync(new VersionCapabilitiesGet(), ct).ConfigureAwait(false);
                if (caps.IsSuccess)
                {
                    var supported = caps.Value!.SupportsZWaveSoftwareGet;
                    ctx.Log($"Z-Wave Software Get is{(supported ? "" : " not")} supported");
                    if (supported)
                    {
                        ctx.Log("querying Z-Wave software versions...");
                        await ctx.GetAsync(new VersionZWaveSoftwareGet(), ct).ConfigureAwait(false);
                        ctx.Log("received Z-Wave software versions");
                    }
                }
            }
            return Result.Success();
        }

        /// <summary>Queries and records the version of one CC; returns the recorded version (null: skipped).</summary>
        private static async Task<byte?> QueryCcVersionAsync(ICcInterviewContext ctx, CommandClasses cc, CancellationToken ct)
        {
            var what = ctx.EndpointIndex == 0 ? "node" : "endpoint";
            // Only query CCs we implement.
            if ((CcRegistry.Get(cc, ctx.NodeId, ctx.CcContext)?.ImplementedVersion ?? 0) == 0)
            {
                ctx.Log($"  skipping query for {cc} ({Hex(cc)}) because max implemented version is 0");
                return null;
            }
            ctx.Log($"  querying the CC version for {cc}...");
            // The root device answers for the command classes of its endpoints too.
            var resp = await (ctx.Root ?? ctx).GetAsync(new VersionCommandClassGet(cc), ct).ConfigureAwait(false);
            if (resp.IsFailure)
            {
                ctx.Log($"CC version query for {cc} timed out - assuming the {what} supports version 1...");
                ctx.SetVersion(cc, 1);
                return 1;
            }
            var v = resp.Value!.CcVersion;
            if (v > 0)
            {
                ctx.SetVersion(cc, v);
                // Basic CC support is decided later (Basic interview); controlled-only CCs stay controlled.
                if (cc != CommandClasses.Basic && !(ctx.Controls(cc) && !ctx.Supports(cc))) ctx.SetSupported(cc, true);
                ctx.Log($"  supports CC {cc} ({Hex(cc)}) in version {v}");
                return v;
            }
            // We were lied to: the NIF said this CC is supported. Critical CCs are assumed to be version 1.
            if (cc is CommandClasses.Version or CommandClasses.ManufacturerSpecific)
            {
                ctx.Log($"  claims NOT to support CC {cc} ({Hex(cc)}), but it must. Assuming the {what} supports version 1...");
                ctx.SetVersion(cc, 1);
                return 1;
            }
            if ((cc == CommandClasses.Security && ctx.CcContext.HasSecurityClass(ctx.NodeId, SecurityClass.S0Legacy) == true)
                || (cc == CommandClasses.Security2
                    && SecurityClasses.Order.Any(sc => sc.IsS2() && ctx.CcContext.HasSecurityClass(ctx.NodeId, sc) == true)))
            {
                ctx.Log($"  claims NOT to support CC {cc} ({Hex(cc)}), but it is known to support it. Assuming the {what} supports version 1...");
                ctx.SetVersion(cc, 1);
                return 1;
            }
            ctx.Log($"  does NOT support CC {cc} ({Hex(cc)})");
            ctx.SetVersion(cc, 0);
            ctx.SetSupported(cc, false);
            return 0;
        }

        private static string Hex(CommandClasses cc) =>
            "0x" + ((ushort)cc).ToString((ushort)cc >= 0xF100 ? "x4" : "x2", System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>Asks for library, protocol and firmware versions.</summary>
public sealed class VersionGet : CcGet<VersionReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.Get;
}

/// <summary>Library type, protocol version, firmware versions, hardware version.</summary>
/// <param name="libraryType">Library type.</param>
/// <param name="protocolVersion">"major.minor".</param>
/// <param name="firmwareVersions">Firmware 0 first, then additional firmware targets.</param>
/// <param name="hardwareVersion">Hardware version (v2).</param>
public sealed class VersionReport(ZWaveLibraryType libraryType, string protocolVersion, IReadOnlyList<string> firmwareVersions, byte? hardwareVersion)
    : CommandClass
{
    /// <summary>Library type.</summary>
    public ZWaveLibraryType LibraryType => libraryType;

    /// <summary>Protocol version.</summary>
    public string ProtocolVersion => protocolVersion;

    /// <summary>Firmware versions.</summary>
    public IReadOnlyList<string> FirmwareVersions => firmwareVersions;

    /// <summary>Hardware version.</summary>
    public byte? HardwareVersion => hardwareVersion;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)libraryType);
        WriteVersion(writer, protocolVersion);
        WriteVersion(writer, firmwareVersions[0]);
        // The hardware version and the firmware count are always written (0 when not given), as zwave-js does.
        writer.Byte(hardwareVersion ?? 0).Byte((byte)(firmwareVersions.Count - 1));
        foreach (var fw in firmwareVersions.Skip(1)) WriteVersion(writer, fw);
    }

    private static ValueMetadata LibraryTypeMetadata { get; } = ValueMetadata.ReadOnlyNumber("Library type") with
    {
        States = new Dictionary<long, string>
        {
            [0] = "Unknown", [1] = "Static Controller", [2] = "Controller", [3] = "Enhanced Slave", [4] = "Slave", [5] = "Installer",
            [6] = "Routing Slave", [7] = "Bridge Controller", [8] = "Device under Test", [9] = "N/A", [10] = "AV Remote", [11] = "AV Device",
        },
    };

    private static void WriteVersion(PayloadWriter writer, string version)
    {
        var parts = version.Split('.');
        writer.Byte(byte.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture))
            .Byte(byte.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(new(Cc, 0, "libraryType"), (int)libraryType, LibraryTypeMetadata);
        yield return new ValueUpdate(new(Cc, 0, "protocolVersion"), protocolVersion, new ValueMetadata { Kind = ValueKind.String, Label = "Z-Wave protocol version" });
        yield return new ValueUpdate(new(Cc, 0, "firmwareVersions"), firmwareVersions, new ValueMetadata { Kind = ValueKind.Any, Label = "Z-Wave chip firmware versions" });
        if (hardwareVersion is not null)
            yield return new ValueUpdate(new(Cc, 0, "hardwareVersion"), (int)hardwareVersion, ValueMetadata.ReadOnlyNumber("Z-Wave chip hardware version"));
    }

    internal static VersionReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var lib = (ZWaveLibraryType)r.ReadByte();
        var protocol = $"{r.ReadByte()}.{r.ReadByte()}";
        List<string> firmware = [$"{r.ReadByte()}.{r.ReadByte()}"];
        byte? hw = null;
        if (r.Remaining >= 2)
        {
            hw = r.ReadByte();
            var extra = r.ReadByte();
            for (var i = 0; i < extra; i++) firmware.Add($"{r.ReadByte()}.{r.ReadByte()}");
        }
        return new VersionReport(lib, protocol, firmware, hw);
    }
}

/// <summary>Asks which version of a CC the node supports.</summary>
/// <param name="requestedCc">The CC.</param>
public sealed class VersionCommandClassGet(CommandClasses requestedCc) : CcGet<VersionCommandClassReport>
{
    /// <summary>The CC.</summary>
    public CommandClasses RequestedCc => requestedCc;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.CommandClassGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)requestedCc);

    /// <inheritdoc/>
    protected override bool Matches(VersionCommandClassReport report) => report.RequestedCc == requestedCc;
}

/// <summary>The supported version of a CC (0 = not supported).</summary>
/// <param name="requestedCc">The CC.</param>
/// <param name="ccVersion">Its version.</param>
public sealed class VersionCommandClassReport(CommandClasses requestedCc, byte ccVersion) : CommandClass
{
    /// <summary>The CC.</summary>
    public CommandClasses RequestedCc => requestedCc;

    /// <summary>Its version.</summary>
    public byte CcVersion => ccVersion;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.CommandClassReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)requestedCc).Byte(ccVersion);

    internal static VersionCommandClassReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new VersionCommandClassReport((CommandClasses)r.ReadByte(), r.ReadByte());
    }
}

/// <summary>Asks which Version CC commands are supported (v3).</summary>
public sealed class VersionCapabilitiesGet : CcGet<VersionCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.CapabilitiesGet;
}

/// <summary>Whether Z-Wave Software Get is supported.</summary>
/// <param name="supportsZWaveSoftwareGet">Supported.</param>
public sealed class VersionCapabilitiesReport(bool supportsZWaveSoftwareGet) : CommandClass
{
    /// <summary>Supported.</summary>
    public bool SupportsZWaveSoftwareGet => supportsZWaveSoftwareGet;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.CapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((supportsZWaveSoftwareGet ? 0b100 : 0) | 0b11));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(new(Cc, 0, "supportsZWaveSoftwareGet"), supportsZWaveSoftwareGet,
            new ValueMetadata { Kind = ValueKind.Boolean, Readable = false });
    }

    internal static VersionCapabilitiesReport Parse(CcFrame frame, CcContext context) => new((frame.Reader().ReadByte() & 0b100) != 0);
}

/// <summary>Asks for detailed software versions (v3).</summary>
public sealed class VersionZWaveSoftwareGet : CcGet<VersionZWaveSoftwareReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.ZWaveSoftwareGet;
}

/// <summary>Detailed software versions; "unused" fields are null.</summary>
public sealed class VersionZWaveSoftwareReport : CommandClass
{
    /// <summary>SDK version.</summary>
    public string? SdkVersion { get; init; }
    /// <summary>Application framework API version.</summary>
    public string? ApplicationFrameworkApiVersion { get; init; }
    /// <summary>Application framework build number.</summary>
    public ushort? ApplicationFrameworkBuildNumber { get; init; }
    /// <summary>Host interface (Serial API) version.</summary>
    public string? HostInterfaceVersion { get; init; }
    /// <summary>Host interface build number.</summary>
    public ushort? HostInterfaceBuildNumber { get; init; }
    /// <summary>Z-Wave protocol version.</summary>
    public string? ZWaveProtocolVersion { get; init; }
    /// <summary>Protocol build number.</summary>
    public ushort? ZWaveProtocolBuildNumber { get; init; }
    /// <summary>Application version.</summary>
    public string? ApplicationVersion { get; init; }
    /// <summary>Application build number.</summary>
    public ushort? ApplicationBuildNumber { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Version;

    /// <inheritdoc/>
    public override byte Command => VersionCc.ZWaveSoftwareReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        WriteVersion(writer, SdkVersion);
        WriteVersion(writer, ApplicationFrameworkApiVersion);
        writer.UInt16(ApplicationFrameworkApiVersion is null ? (ushort)0 : ApplicationFrameworkBuildNumber ?? 0);
        WriteVersion(writer, HostInterfaceVersion);
        writer.UInt16(HostInterfaceVersion is null ? (ushort)0 : HostInterfaceBuildNumber ?? 0);
        WriteVersion(writer, ZWaveProtocolVersion);
        writer.UInt16(ZWaveProtocolVersion is null ? (ushort)0 : ZWaveProtocolBuildNumber ?? 0);
        WriteVersion(writer, ApplicationVersion);
        writer.UInt16(ApplicationVersion is null ? (ushort)0 : ApplicationBuildNumber ?? 0);
    }

    // "major[.minor[.patch]]", missing parts are 0; null (unused) is 0.0.0.
    private static void WriteVersion(PayloadWriter writer, string? version)
    {
        var parts = version?.Split('.') ?? [];
        for (var i = 0; i < 3; i++)
            writer.Byte(i < parts.Length ? byte.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture) : (byte)0);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var md = new ValueMetadata { Kind = ValueKind.String };
        var num = new ValueMetadata { Kind = ValueKind.Number };
        yield return new ValueUpdate(new(Cc, 0, "sdkVersion"), SdkVersion, md with { Label = "SDK version" });
        if (ApplicationFrameworkApiVersion is not null)
        {
            yield return new ValueUpdate(new(Cc, 0, "applicationFrameworkAPIVersion"), ApplicationFrameworkApiVersion, md with { Label = "Z-Wave application framework API version" });
            yield return new ValueUpdate(new(Cc, 0, "applicationFrameworkBuildNumber"), (int?)ApplicationFrameworkBuildNumber, num with { Label = "Z-Wave application framework API build number" });
        }
        if (HostInterfaceVersion is not null)
        {
            yield return new ValueUpdate(new(Cc, 0, "serialAPIVersion"), HostInterfaceVersion, md with { Label = "Serial API version" });
            yield return new ValueUpdate(new(Cc, 0, "serialAPIBuildNumber"), (int?)HostInterfaceBuildNumber, num with { Label = "Serial API build number" });
        }
        if (ZWaveProtocolVersion is not null)
        {
            yield return new ValueUpdate(new(Cc, 0, "zWaveProtocolVersion"), ZWaveProtocolVersion, md with { Label = "Z-Wave protocol version" });
            yield return new ValueUpdate(new(Cc, 0, "zWaveProtocolBuildNumber"), (int?)ZWaveProtocolBuildNumber, num with { Label = "Z-Wave protocol build number" });
        }
        if (ApplicationVersion is not null)
        {
            yield return new ValueUpdate(new(Cc, 0, "applicationVersion"), ApplicationVersion, md with { Label = "Application version" });
            yield return new ValueUpdate(new(Cc, 0, "applicationBuildNumber"), (int?)ApplicationBuildNumber, num with { Label = "Application build number" });
        }
    }

    internal static VersionZWaveSoftwareReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 23) throw new PayloadTooShortException(23, p.Length);
        static string? V(ReadOnlySpan<byte> b) => b[0] == 0 && b[1] == 0 && b[2] == 0 ? null : $"{b[0]}.{b[1]}.{b[2]}";
        static ushort U(ReadOnlySpan<byte> b) => (ushort)((b[0] << 8) | b[1]);
        var af = V(p[3..]);
        var hi = V(p[8..]);
        var zw = V(p[13..]);
        var app = V(p[18..]);
        return new VersionZWaveSoftwareReport
        {
            SdkVersion = V(p),
            ApplicationFrameworkApiVersion = af,
            ApplicationFrameworkBuildNumber = af is null ? null : U(p[6..]),
            HostInterfaceVersion = hi,
            HostInterfaceBuildNumber = hi is null ? null : U(p[11..]),
            ZWaveProtocolVersion = zw,
            ZWaveProtocolBuildNumber = zw is null ? null : U(p[16..]),
            ApplicationVersion = app,
            ApplicationBuildNumber = app is null ? null : U(p[21..]),
        };
    }
}

// ── Manufacturer Specific (0x72) ─────────────────────────────────────────────

/// <summary>Device ID types (Manufacturer Specific v2).</summary>
public enum DeviceIdType : byte
{
    /// <summary>Factory default.</summary>
    FactoryDefault = 0,
    /// <summary>Serial number.</summary>
    SerialNumber = 1,
    /// <summary>Pseudo-random.</summary>
    PseudoRandom = 2,
}

/// <summary>Manufacturer Specific CC (0x72).</summary>
public static class ManufacturerSpecificCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x04;
    /// <summary>Report.</summary>
    public const byte Report = 0x05;
    /// <summary>DeviceSpecificGet.</summary>
    public const byte DeviceSpecificGet = 0x06;
    /// <summary>DeviceSpecificReport.</summary>
    public const byte DeviceSpecificReport = 0x07;

    /// <summary>"manufacturerId".</summary>
    public static ValueId ManufacturerId { get; } = new(CommandClasses.ManufacturerSpecific, 0, "manufacturerId");
    /// <summary>"productType".</summary>
    public static ValueId ProductType { get; } = new(CommandClasses.ManufacturerSpecific, 0, "productType");
    /// <summary>"productId".</summary>
    public static ValueId ProductId { get; } = new(CommandClasses.ManufacturerSpecific, 0, "productId");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ManufacturerSpecific, 2, new Dictionary<byte, CcParser>
    {
        [Get] = (_, _) => new ManufacturerSpecificGet(),
        [Report] = ManufacturerSpecificReport.Parse,
        [DeviceSpecificGet] = (f, _) => new ManufacturerSpecificDeviceSpecificGet((DeviceIdType)(f.Reader().ReadByte() & 0x07)),
        [DeviceSpecificReport] = ManufacturerSpecificDeviceSpecificReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            if (ctx.EndpointIndex != 0 || ctx.NodeId == ctx.CcContext.OwnNodeId) return Result.Success();
            ctx.Log("querying manufacturer information...");
            var resp = await ctx.GetAsync(new ManufacturerSpecificGet(), ct).ConfigureAwait(false);
            if (resp.IsSuccess)
                ctx.Log($"manufacturer 0x{resp.Value!.ManufacturerId:X4}, product type 0x{resp.Value.ProductType:X4}, product ID 0x{resp.Value.ProductId:X4}");
            return Result.Success();
        }),
    };
}

/// <summary>Asks for manufacturer and product IDs.</summary>
public sealed class ManufacturerSpecificGet : CcGet<ManufacturerSpecificReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ManufacturerSpecific;

    /// <inheritdoc/>
    public override byte Command => ManufacturerSpecificCc.Get;
}

/// <summary>Manufacturer and product IDs.</summary>
/// <param name="manufacturerId">Manufacturer ID.</param>
/// <param name="productType">Product type.</param>
/// <param name="productId">Product ID.</param>
public sealed class ManufacturerSpecificReport(ushort manufacturerId, ushort productType, ushort productId) : CommandClass
{
    /// <summary>Manufacturer ID.</summary>
    public ushort ManufacturerId => manufacturerId;

    /// <summary>Product type.</summary>
    public ushort ProductType => productType;

    /// <summary>Product ID.</summary>
    public ushort ProductId => productId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ManufacturerSpecific;

    /// <inheritdoc/>
    public override byte Command => ManufacturerSpecificCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16(manufacturerId).UInt16(productType).UInt16(productId);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(new(Cc, 0, "manufacturerId"), (int)manufacturerId, ValueMetadata.ReadOnlyNumber("Manufacturer ID", 0, 0xFFFF));
        yield return new ValueUpdate(new(Cc, 0, "productType"), (int)productType, ValueMetadata.ReadOnlyNumber("Product type", 0, 0xFFFF));
        yield return new ValueUpdate(new(Cc, 0, "productId"), (int)productId, ValueMetadata.ReadOnlyNumber("Product ID", 0, 0xFFFF));
    }

    internal static ManufacturerSpecificReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ManufacturerSpecificReport(r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16());
    }
}

/// <summary>Asks for a device ID (v2).</summary>
/// <param name="type">Which ID.</param>
public sealed class ManufacturerSpecificDeviceSpecificGet(DeviceIdType type) : CcGet<ManufacturerSpecificDeviceSpecificReport>
{
    /// <summary>Which ID.</summary>
    public DeviceIdType Type => type;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ManufacturerSpecific;

    /// <inheritdoc/>
    public override byte Command => ManufacturerSpecificCc.DeviceSpecificGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)type);
}

/// <summary>A device ID (UTF-8 text, or hex for binary IDs).</summary>
/// <param name="type">Which ID.</param>
/// <param name="deviceId">The ID.</param>
public sealed class ManufacturerSpecificDeviceSpecificReport(DeviceIdType type, string deviceId) : CommandClass
{
    /// <summary>Creates a report with a binary ID; <see cref="DeviceId"/> is its hex form.</summary>
    /// <param name="type">Which ID.</param>
    /// <param name="deviceId">The ID.</param>
    public ManufacturerSpecificDeviceSpecificReport(DeviceIdType type, byte[] deviceId)
        : this(type, "0x" + Convert.ToHexStringLower(deviceId)) => BinaryDeviceId = deviceId;

    /// <summary>Which ID.</summary>
    public DeviceIdType Type => type;

    /// <summary>The ID.</summary>
    public string DeviceId => deviceId;

    /// <summary>The bytes of a binary ID; null when the ID is text.</summary>
    public byte[]? BinaryDeviceId { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ManufacturerSpecific;

    /// <inheritdoc/>
    public override byte Command => ManufacturerSpecificCc.DeviceSpecificReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        // Data format (0 UTF-8, 1 binary) and length share a byte; the length has 5 bits.
        var data = BinaryDeviceId ?? Encoding.UTF8.GetBytes(deviceId);
        var length = Math.Min(data.Length, 0x1F);
        writer.Byte((byte)((byte)type & 0x07)).Byte((byte)((BinaryDeviceId is null ? 0 : 1 << 5) | length)).Bytes(data.AsSpan(0, length));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var name = type.ToString();
        yield return new ValueUpdate(new(Cc, 0, "deviceId", name), deviceId, new ValueMetadata { Kind = ValueKind.String, Label = $"Device ID ({name})" });
    }

    internal static ManufacturerSpecificDeviceSpecificReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = (DeviceIdType)(r.ReadByte() & 0x07);
        var b = r.ReadByte();
        var format = b >> 5;
        // Factory Default can be asked for, but the report names the actual type.
        if (type is not (DeviceIdType.SerialNumber or DeviceIdType.PseudoRandom)) throw new ArgumentException($"Invalid device ID type {(byte)type}.");
        if (format > 1) throw new ArgumentException("Unknown device ID data format.");
        if ((b & 0x1F) == 0) throw new ArgumentException("The device ID is empty.");
        var data = r.ReadBytes(b & 0x1F);
        return format == 0
            ? new ManufacturerSpecificDeviceSpecificReport(type, Group1Helpers.StripControlCharacters(Encoding.UTF8.GetString(data)))
            : new ManufacturerSpecificDeviceSpecificReport(type, data.ToArray());
    }
}

// ── Z-Wave Plus Info (0x5E) ──────────────────────────────────────────────────

/// <summary>Z-Wave Plus Info CC (0x5E).</summary>
public static class ZWavePlusInfoCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x01;
    /// <summary>Report.</summary>
    public const byte Report = 0x02;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ZWavePlusInfo, 2, new Dictionary<byte, CcParser>
    {
        [Get] = (_, _) => new ZWavePlusInfoGet(),
        [Report] = ZWavePlusInfoReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying Z-Wave+ information...");
            await ctx.GetAsync(new ZWavePlusInfoGet(), ct).ConfigureAwait(false);
            return Result.Success();
        }),
    };
}

/// <summary>Asks for the Z-Wave Plus info.</summary>
public sealed class ZWavePlusInfoGet : CcGet<ZWavePlusInfoReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWavePlusInfo;

    /// <inheritdoc/>
    public override byte Command => ZWavePlusInfoCc.Get;
}

/// <summary>Z-Wave Plus version, role, node type and icons.</summary>
/// <param name="zwavePlusVersion">Version.</param>
/// <param name="roleType">Role type.</param>
/// <param name="nodeType">Node type.</param>
/// <param name="installerIcon">Installer icon.</param>
/// <param name="userIcon">User icon.</param>
public sealed class ZWavePlusInfoReport(byte zwavePlusVersion, byte roleType, byte nodeType, ushort installerIcon, ushort userIcon) : CommandClass
{
    /// <summary>Version.</summary>
    public byte ZWavePlusVersion => zwavePlusVersion;
    /// <summary>Role type.</summary>
    public byte RoleType => roleType;
    /// <summary>Node type.</summary>
    public byte NodeType => nodeType;
    /// <summary>Installer icon.</summary>
    public ushort InstallerIcon => installerIcon;
    /// <summary>User icon.</summary>
    public ushort UserIcon => userIcon;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ZWavePlusInfo;

    /// <inheritdoc/>
    public override byte Command => ZWavePlusInfoCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(zwavePlusVersion).Byte(roleType).Byte(nodeType).UInt16(installerIcon).UInt16(userIcon);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var hidden = new ValueMetadata { Kind = ValueKind.Number, Readable = false };
        yield return new ValueUpdate(Value("zwavePlusVersion"), (int)zwavePlusVersion, hidden);
        yield return new ValueUpdate(Value("nodeType"), (int)nodeType, hidden);
        yield return new ValueUpdate(Value("roleType"), (int)roleType, hidden);
        yield return new ValueUpdate(Value("userIcon"), (int)userIcon, hidden);
        yield return new ValueUpdate(Value("installerIcon"), (int)installerIcon, hidden);
    }

    internal static ZWavePlusInfoReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ZWavePlusInfoReport(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadUInt16(), r.ReadUInt16());
    }
}

// ── Application Status (0x22) ────────────────────────────────────────────────

/// <summary>Busy status.</summary>
public enum ApplicationStatusKind : byte
{
    /// <summary>Try again later.</summary>
    TryAgainLater = 0,
    /// <summary>Try again in the given wait time.</summary>
    TryAgainInWaitTime = 1,
    /// <summary>Queued; will be executed later.</summary>
    RequestQueued = 2,
}

/// <summary>Application Status CC (0x22).</summary>
public static class ApplicationStatusCc
{
    /// <summary>Busy.</summary>
    public const byte Busy = 0x01;
    /// <summary>RejectedRequest.</summary>
    public const byte RejectedRequest = 0x02;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ApplicationStatus, 1, new Dictionary<byte, CcParser>
    {
        [Busy] = (f, _) =>
        {
            var r = f.Reader();
            var status = (ApplicationStatusKind)r.ReadByte();
            // The wait time only means something for "try again in N seconds"; some nodes leave it out otherwise.
            return new ApplicationBusy(status, status == ApplicationStatusKind.TryAgainInWaitTime ? r.TryReadByte() ?? 0 : (byte)0);
        },
        // The status field MUST be 0.
        [RejectedRequest] = (f, _) => f.Reader().ReadByte() is var status and 0
            ? new ApplicationRejectedRequest(status)
            : throw new ArgumentException("Invalid status in Application Rejected Request."),
    });
}

/// <summary>The node is busy and did not handle the request.</summary>
/// <param name="status">What to do.</param>
/// <param name="waitTime">Seconds to wait (for <see cref="ApplicationStatusKind.TryAgainInWaitTime"/>).</param>
public sealed class ApplicationBusy(ApplicationStatusKind status, byte waitTime) : CommandClass
{
    /// <summary>What to do.</summary>
    public ApplicationStatusKind Status => status;
    /// <summary>Seconds to wait (0 when not given).</summary>
    public byte WaitTime => waitTime;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ApplicationStatus;

    /// <inheritdoc/>
    public override byte Command => ApplicationStatusCc.Busy;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)status).Byte(waitTime);
}

/// <summary>The node rejected the request.</summary>
/// <param name="status">Status byte (0 = rejected).</param>
public sealed class ApplicationRejectedRequest(byte status) : CommandClass
{
    /// <summary>Status.</summary>
    public byte Status => status;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ApplicationStatus;

    /// <inheritdoc/>
    public override byte Command => ApplicationStatusCc.RejectedRequest;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(status);
}

// ── Device Reset Locally (0x5A) and Hail (0x82) ──────────────────────────────

/// <summary>Device Reset Locally CC (0x5A).</summary>
public static class DeviceResetLocallyCc
{
    /// <summary>Notification.</summary>
    public const byte Notification = 0x01;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.DeviceResetLocally, 1,
        new Dictionary<byte, CcParser>
        {
            // It has no payload; anything else may be a damaged frame, which must not remove the node.
            [Notification] = (f, _) => f.Payload.IsEmpty
                ? new DeviceResetLocallyNotification()
                : throw new ArgumentException("Device Reset Locally Notification must not have a payload."),
        });
}

/// <summary>The node was reset to factory defaults and left the network.</summary>
public sealed class DeviceResetLocallyNotification : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DeviceResetLocally;

    /// <inheritdoc/>
    public override byte Command => DeviceResetLocallyCc.Notification;
}

/// <summary>Hail CC (0x82, obsolete): the node asks to be polled.</summary>
public static class HailCc
{
    /// <summary>Hail.</summary>
    public const byte HailCommand = 0x01;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Hail, 1, new Dictionary<byte, CcParser> { [HailCommand] = (_, _) => new Hail() });
}

/// <summary>The node asks to be polled.</summary>
public sealed class Hail : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Hail;

    /// <inheritdoc/>
    public override byte Command => HailCc.HailCommand;
}
