using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/EnergyProductionCC.ts (implemented version 1).

/// <summary>Energy Production CC (0x90): power and energy produced by e.g. a solar inverter.</summary>
public static class EnergyProductionCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>Parameter names as zwave-js <c>EnergyProductionParameter</c>.</summary>
    public static IReadOnlyDictionary<int, string> ParameterNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Power",
        [0x01] = "Production Total",
        [0x02] = "Production Today",
        [0x03] = "Total Time",
    };

    /// <summary>"value" for a parameter.</summary>
    public static ValueId ProductionValue(int parameter, byte endpoint = 0) =>
        new(CommandClasses.EnergyProduction, endpoint, "value", Cch.Key(parameter));

    /// <summary>The unit of a parameter's scale (zwave-js <c>getEnergyProductionScale</c>; "unknown" when not defined).</summary>
    public static string ScaleUnit(int parameter, int scale) => (parameter, scale) switch
    {
        (0x00, 0x00) => "W",
        (0x01, 0x00) => "Wh",
        (0x02, 0x00) => "Wh",
        (0x03, 0x00) => "seconds",
        (0x03, 0x01) => "hours",
        _ => "unknown",
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.EnergyProduction, 1, new Dictionary<byte, CcParser>
    {
        [Get] = EnergyProductionGet.Parse,
        [Report] = EnergyProductionReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            for (byte parameter = 0x00; parameter <= 0x03; parameter++)
            {
                ctx.Log($"querying energy production ({Sg2.Name(ParameterNames, parameter)})...");
                await ctx.GetAsync(new EnergyProductionGet(parameter), ct);
            }
            return Result.Success();
        }),
        // zwave-js passes the property instead of the key to get(); the parameter is the property key.
        PollValue = id => id.Property == "value" && id.KeyAsInt() is { } p ? new EnergyProductionGet((byte)p) : null,
    };
}

/// <summary>Asks for one parameter.</summary>
/// <param name="parameter">The parameter (see <see cref="EnergyProductionCc.ParameterNames"/>).</param>
public sealed class EnergyProductionGet(byte parameter) : CcGet<EnergyProductionReport>
{
    /// <summary>The parameter.</summary>
    public byte Parameter => parameter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EnergyProduction;

    /// <inheritdoc/>
    public override byte Command => EnergyProductionCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(parameter);

    /// <inheritdoc/>
    protected override bool Matches(EnergyProductionReport report) => report.Parameter == parameter;

    internal static EnergyProductionGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The value of one parameter.</summary>
/// <param name="parameter">The parameter.</param>
/// <param name="value">The value.</param>
/// <param name="scale">The scale (see <see cref="EnergyProductionCc.ScaleUnit"/>).</param>
public sealed class EnergyProductionReport(byte parameter, double value, byte scale) : CommandClass
{
    /// <summary>The parameter.</summary>
    public byte Parameter => parameter;

    /// <summary>The value.</summary>
    public double ProductionValue => value;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <summary>The unit of the scale.</summary>
    public string Unit => EnergyProductionCc.ScaleUnit(parameter, scale);

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EnergyProduction;

    /// <inheritdoc/>
    public override byte Command => EnergyProductionCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(parameter).WriteFloatWithScale(value, scale);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("value", Cch.Key(parameter)), value,
            ValueMetadata.ReadOnlyNumber(Sg2.Name(EnergyProductionCc.ParameterNames, parameter), unit: Unit));
    }

    internal static EnergyProductionReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var (v, s, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new EnergyProductionReport(p[0], v, s);
    }
}
