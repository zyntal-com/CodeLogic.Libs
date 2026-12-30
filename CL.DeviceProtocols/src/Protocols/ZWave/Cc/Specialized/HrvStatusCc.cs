using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, section 2.2.45); zwave-js does not have this command class.

/// <summary>HRV Status CC (0x37): readings of a heat recovery ventilation system.</summary>
public static class HrvStatusCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x01;
    /// <summary>Report.</summary>
    public const byte Report = 0x02;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x03;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x04;

    /// <summary>Names of the status parameters.</summary>
    public static IReadOnlyDictionary<int, string> ParameterNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Outdoor air temperature",
        [0x01] = "Supply air temperature",
        [0x02] = "Exhaust air temperature",
        [0x03] = "Discharge air temperature",
        [0x04] = "Room temperature",
        [0x05] = "Relative humidity in room",
        [0x06] = "Remaining filter life",
    };

    /// <summary>"supportedParameters": the status parameters the device has.</summary>
    public static ValueId SupportedParameters(byte endpoint = 0) => new(CommandClasses.HRVStatus, endpoint, "supportedParameters");
    /// <summary>"value" for a status parameter (see <see cref="ParameterNames"/>).</summary>
    public static ValueId StatusValue(int parameter, byte endpoint = 0) => new(CommandClasses.HRVStatus, endpoint, "value", Cch.Key(parameter));

    /// <summary>The unit of a parameter's scale, or null when it is not defined.</summary>
    public static string? ScaleUnit(int parameter, int scale) => (parameter, scale) switch
    {
        ( >= 0x00 and <= 0x04, 0) => "°C",
        ( >= 0x00 and <= 0x04, 1) => "°F",
        (0x05 or 0x06, 0) => "%",
        _ => null,
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.HRVStatus, 1, new Dictionary<byte, CcParser>
    {
        [Get] = HrvStatusGet.Parse,
        [Report] = HrvStatusReport.Parse,
        [SupportedGet] = (_, _) => new HrvStatusSupportedGet(),
        [SupportedReport] = HrvStatusSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        PollValue = id => id.Property == "value" && id.KeyAsInt() is >= 0 and <= 255 and var p ? new HrvStatusGet((byte)p) : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported ventilation status parameters...");
            var supported = await ctx.GetAsync(new HrvStatusSupportedGet(), ct).ConfigureAwait(false);
            return supported.IsFailure ? supported.Ok() : await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            foreach (var parameter in Sg2.Numbers(ctx.GetValue(SupportedParameters(ctx.EndpointIndex))) ?? [])
            {
                ctx.Log($"querying ventilation status ({Sg2.Name(ParameterNames, parameter)})...");
                await ctx.GetAsync(new HrvStatusGet((byte)parameter), ct).ConfigureAwait(false);
            }
            return Result.Success();
        }
    }
}

/// <summary>Asks for one status parameter.</summary>
/// <param name="parameter">The parameter (see <see cref="HrvStatusCc.ParameterNames"/>).</param>
public sealed class HrvStatusGet(byte parameter) : CcGet<HrvStatusReport>
{
    /// <summary>The parameter.</summary>
    public byte Parameter => parameter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVStatus;

    /// <inheritdoc/>
    public override byte Command => HrvStatusCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(parameter);

    /// <inheritdoc/>
    protected override bool Matches(HrvStatusReport report) => report.Parameter == parameter;

    internal static HrvStatusGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The value of one status parameter.</summary>
/// <param name="parameter">The parameter (see <see cref="HrvStatusCc.ParameterNames"/>).</param>
/// <param name="value">The value.</param>
/// <param name="scale">The scale (see <see cref="HrvStatusCc.ScaleUnit"/>).</param>
public sealed class HrvStatusReport(byte parameter, double value, byte scale = 0) : CommandClass
{
    /// <summary>The parameter.</summary>
    public byte Parameter => parameter;

    /// <summary>The value.</summary>
    public double Reading => value;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVStatus;

    /// <inheritdoc/>
    public override byte Command => HrvStatusCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(parameter).WriteFloatWithScale(value, scale);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(HrvStatusCc.StatusValue(parameter, EndpointIndex), value,
            ValueMetadata.ReadOnlyNumber(Sg2.Name(HrvStatusCc.ParameterNames, parameter), unit: HrvStatusCc.ScaleUnit(parameter, scale)));
    }

    internal static HrvStatusReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var (value, scale, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new HrvStatusReport(p[0], value, scale);
    }
}

/// <summary>Asks which status parameters the device has.</summary>
public sealed class HrvStatusSupportedGet : CcGet<HrvStatusSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVStatus;

    /// <inheritdoc/>
    public override byte Command => HrvStatusCc.SupportedGet;
}

/// <summary>The status parameters of the device.</summary>
/// <param name="parameters">The parameters (see <see cref="HrvStatusCc.ParameterNames"/>).</param>
public sealed class HrvStatusSupportedReport(IReadOnlyList<int> parameters) : CommandClass
{
    /// <summary>The parameters.</summary>
    public IReadOnlyList<int> Parameters => parameters;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVStatus;

    /// <inheritdoc/>
    public override byte Command => HrvStatusCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(Sg2.ToBitMask(parameters));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(HrvStatusCc.SupportedParameters(EndpointIndex), parameters);
    }

    internal static HrvStatusSupportedReport Parse(CcFrame frame, CcContext context) => new(Sg2.FromBitMask(frame.Payload.Span));
}
