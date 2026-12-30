using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ThermostatModeCC.ts (implemented version 3).

/// <summary>Thermostat Mode CC (0x40): the operating mode of a thermostat.</summary>
public static class ThermostatModeCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x04;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x05;

    /// <summary>The mode "Manufacturer specific" (0x1F), the only one that carries manufacturer data.</summary>
    public const byte ManufacturerSpecific = 0x1F;

    /// <summary>Mode names as zwave-js <c>ThermostatMode</c>.</summary>
    public static IReadOnlyDictionary<int, string> ModeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Off",
        [0x01] = "Heat",
        [0x02] = "Cool",
        [0x03] = "Auto",
        [0x04] = "Auxiliary",
        [0x05] = "Resume (on)",
        [0x06] = "Fan",
        [0x07] = "Furnace",
        [0x08] = "Dry",
        [0x09] = "Moist",
        [0x0A] = "Auto changeover",
        [0x0B] = "Energy heat",
        [0x0C] = "Energy cool",
        [0x0D] = "Away",
        [0x0F] = "Full power",
        [0x1F] = "Manufacturer specific",
    };

    /// <summary>"mode".</summary>
    public static ValueId Mode(byte endpoint = 0) => new(CommandClasses.ThermostatMode, endpoint, "mode");
    /// <summary>"manufacturerData" (version 3).</summary>
    public static ValueId ManufacturerData(byte endpoint = 0) => new(CommandClasses.ThermostatMode, endpoint, "manufacturerData");
    /// <summary>"supportedModes" (internal).</summary>
    public static ValueId SupportedModes(byte endpoint = 0) => new(CommandClasses.ThermostatMode, endpoint, "supportedModes");

    /// <summary>Metadata of "mode", optionally restricted to the supported modes.</summary>
    public static ValueMetadata ModeMetadata(IEnumerable<int>? supported = null) =>
        ValueMetadata.Number("Thermostat mode", 0, 255) with { States = Sg2.States(ModeNames, supported) };

    /// <summary>Metadata of "manufacturerData".</summary>
    public static ValueMetadata ManufacturerDataMetadata { get; } = new() { Kind = ValueKind.Buffer, Label = "Manufacturer data" };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ThermostatMode, 3, new Dictionary<byte, CcParser>
    {
        [Set] = ThermostatModeSet.Parse,
        [Get] = (_, _) => new ThermostatModeGet(),
        [Report] = ThermostatModeReport.Parse,
        [SupportedGet] = (_, _) => new ThermostatModeSupportedGet(),
        [SupportedReport] = ThermostatModeSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) => id.Property == "mode" ? new ThermostatModeSet(Sg2.Member(ModeNames, value, "thermostat mode")) : null,
        PollValue = id => id.Property == "mode" ? new ThermostatModeGet() : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported thermostat modes...");
            var supported = await ctx.GetAsync(new ThermostatModeSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsFailure)
            {
                ctx.Log("Querying supported thermostat modes timed out, skipping interview...");
                return supported.Ok();
            }
            var modes = supported.Value!.SupportedModes;
            ctx.Log("received supported thermostat modes: " + string.Join(", ", modes.Select(m => Sg2.Name(ModeNames, m))));
            // ThermostatModeCCSupportedReport.persistValues: restrict the mode states to the supported ones.
            ctx.SetMetadata(Mode(ctx.EndpointIndex), ModeMetadata(modes));
            if (ctx.Version >= 3) ctx.SetMetadata(ManufacturerData(ctx.EndpointIndex), ManufacturerDataMetadata);
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying current thermostat mode...");
            var report = await ctx.GetAsync(new ThermostatModeGet(), ct).ConfigureAwait(false);
            if (report.IsSuccess) ctx.Log("received current thermostat mode: " + Sg2.Name(ModeNames, report.Value!.Mode));
            return Result.Success();
        }
    }
}

/// <summary>Sets the thermostat mode.</summary>
/// <param name="mode">The mode (see <see cref="ThermostatModeCc.ModeNames"/>).</param>
/// <param name="manufacturerData">Data for mode <see cref="ThermostatModeCc.ManufacturerSpecific"/> (at most 7 bytes are sent).</param>
public sealed class ThermostatModeSet(byte mode, byte[]? manufacturerData = null) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <summary>Manufacturer data (mode "Manufacturer specific" only).</summary>
    public byte[]? ManufacturerData => manufacturerData;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatModeCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var data = mode == ThermostatModeCc.ManufacturerSpecific && manufacturerData is not null
            ? manufacturerData.AsSpan(0, Math.Min(7, manufacturerData.Length))
            : [];
        writer.Byte((byte)((data.Length << 5) + (mode & 0x1F))).Bytes(data);
    }

    internal static ThermostatModeSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadByte();
        var mode = (byte)(first & 0x1F);
        if (mode != ThermostatModeCc.ManufacturerSpecific) return new ThermostatModeSet(mode);
        return new ThermostatModeSet(mode, r.ReadBytes((first >> 5) & 0x07).ToArray());
    }
}

/// <summary>Asks for the thermostat mode.</summary>
public sealed class ThermostatModeGet : CcGet<ThermostatModeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatModeCc.Get;
}

/// <summary>The thermostat mode.</summary>
/// <param name="mode">The mode.</param>
/// <param name="manufacturerData">Manufacturer data (mode "Manufacturer specific", version 3).</param>
public sealed class ThermostatModeReport(byte mode, byte[]? manufacturerData = null) : CommandClass
{
    // "manufacturerData" is a value from version 3; an older node's report is parsed the same but not stored.
    private bool _belowVersion3;

    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <summary>Manufacturer data.</summary>
    public byte[]? ManufacturerData => manufacturerData;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatModeCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var data = mode == ThermostatModeCc.ManufacturerSpecific && manufacturerData is not null
            ? manufacturerData.AsSpan(0, Math.Min(7, manufacturerData.Length))
            : [];
        writer.Byte((byte)((data.Length << 5) + (mode & 0x1F))).Bytes(data);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        // Without stored data every known mode is a state; see the overload for the supported ones.
        yield return new ValueUpdate(Value("mode"), (int)mode, ThermostatModeCc.ModeMetadata());
        if (manufacturerData is not null && !_belowVersion3)
            yield return new ValueUpdate(Value("manufacturerData"), manufacturerData, ThermostatModeCc.ManufacturerDataMetadata);
    }

    /// <summary>
    /// The values with the mode states restricted to the stored supported modes. A known mode the node did not report as
    /// supported is added to them, since some devices use one anyway (zwave-js <c>persistValues</c>).
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        var supported = Sg2.Numbers(storedValue(Value("supportedModes")));
        if (supported is not null && ThermostatModeCc.ModeNames.ContainsKey(mode) && !supported.Contains(mode))
        {
            supported = Sg2.List(supported.Append(mode).Order());
            yield return new ValueUpdate(Value("supportedModes"), supported);
        }
        foreach (var update in GetValues())
            yield return update.Id.Property == "mode" ? update with { Metadata = ThermostatModeCc.ModeMetadata(supported) } : update;
    }

    internal static ThermostatModeReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadByte();
        var mode = (byte)(first & 0x1F);
        if (mode != ThermostatModeCc.ManufacturerSpecific) return new ThermostatModeReport(mode);
        var version = Math.Max((byte)1, context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, CommandClasses.ThermostatMode));
        return new ThermostatModeReport(mode, r.ReadBytes(first >> 5).ToArray()) { _belowVersion3 = version < 3 };
    }
}

/// <summary>Asks for the supported modes.</summary>
public sealed class ThermostatModeSupportedGet : CcGet<ThermostatModeSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatModeCc.SupportedGet;
}

/// <summary>The supported modes.</summary>
/// <param name="supportedModes">The modes.</param>
public sealed class ThermostatModeSupportedReport(IReadOnlyList<int> supportedModes) : CommandClass
{
    /// <summary>The modes.</summary>
    public IReadOnlyList<int> SupportedModes => supportedModes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatModeCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Bytes(BitMask.Encode(supportedModes, ThermostatModeCc.ManufacturerSpecific, 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedModes"), supportedModes);
    }

    internal static ThermostatModeSupportedReport Parse(CcFrame frame, CcContext context) =>
        new(BitMask.Parse(frame.Payload.Span, 0));
}
