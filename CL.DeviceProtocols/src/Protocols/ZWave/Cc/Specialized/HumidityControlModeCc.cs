using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/HumidityControlModeCC.ts (implemented version 1).

/// <summary>Humidity Control Mode CC (0x6D): the mode of a humidifier / dehumidifier.</summary>
public static class HumidityControlModeCc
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

    /// <summary>Mode names as zwave-js <c>HumidityControlMode</c>.</summary>
    public static IReadOnlyDictionary<int, string> ModeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Off",
        [0x01] = "Humidify",
        [0x02] = "De-humidify",
        [0x03] = "Auto",
    };

    /// <summary>"mode".</summary>
    public static ValueId Mode(byte endpoint = 0) => new(CommandClasses.HumidityControlMode, endpoint, "mode");
    /// <summary>"supportedModes" (internal).</summary>
    public static ValueId SupportedModes(byte endpoint = 0) => new(CommandClasses.HumidityControlMode, endpoint, "supportedModes");

    /// <summary>Metadata of "mode", optionally restricted to the supported modes.</summary>
    public static ValueMetadata ModeMetadata(IEnumerable<int>? supported = null) =>
        ValueMetadata.Number("Humidity control mode", 0, 255) with { States = Sg2.States(ModeNames, supported) };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.HumidityControlMode, 1, new Dictionary<byte, CcParser>
    {
        [Set] = HumidityControlModeSet.Parse,
        [Get] = (_, _) => new HumidityControlModeGet(),
        [Report] = HumidityControlModeReport.Parse,
        [SupportedGet] = (_, _) => new HumidityControlModeSupportedGet(),
        [SupportedReport] = HumidityControlModeSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) => id.Property == "mode" ? new HumidityControlModeSet(Sg2.Member(ModeNames, value, "humidity control mode")) : null,
        PollValue = id => id.Property == "mode" ? new HumidityControlModeGet() : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported humidity control modes...");
            var supported = await ctx.GetAsync(new HumidityControlModeSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsFailure)
            {
                ctx.Log("Querying supported humidity control modes timed out, skipping interview...");
                return supported.Ok();
            }
            var modes = supported.Value!.SupportedModes;
            ctx.Log("received supported humidity control modes: " + string.Join(", ", modes.Select(m => Sg2.Name(ModeNames, m))));
            // HumidityControlModeCCSupportedReport.persistValues: restrict the mode states to the supported ones.
            ctx.SetMetadata(Mode(ctx.EndpointIndex), ModeMetadata(modes));
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying current humidity control mode...");
            var report = await ctx.GetAsync(new HumidityControlModeGet(), ct).ConfigureAwait(false);
            if (report.IsSuccess) ctx.Log("received current humidity control mode: " + Sg2.Name(ModeNames, report.Value!.Mode));
            return Result.Success();
        }
    }
}

/// <summary>Sets the mode.</summary>
/// <param name="mode">The mode (see <see cref="HumidityControlModeCc.ModeNames"/>).</param>
public sealed class HumidityControlModeSet(byte mode) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlMode;

    /// <inheritdoc/>
    public override byte Command => HumidityControlModeCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(mode & 0x0F));

    internal static HumidityControlModeSet Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}

/// <summary>Asks for the mode.</summary>
public sealed class HumidityControlModeGet : CcGet<HumidityControlModeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlMode;

    /// <inheritdoc/>
    public override byte Command => HumidityControlModeCc.Get;
}

/// <summary>The mode.</summary>
/// <param name="mode">The mode.</param>
public sealed class HumidityControlModeReport(byte mode) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlMode;

    /// <inheritdoc/>
    public override byte Command => HumidityControlModeCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(mode & 0x0F));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("mode"), (int)mode, HumidityControlModeCc.ModeMetadata());
    }

    /// <summary>The values with the mode states restricted to the stored supported modes (zwave-js keeps the metadata of the Supported Report).</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        var supported = Sg2.Numbers(storedValue(Value("supportedModes")));
        foreach (var update in GetValues())
            yield return update.Id.Property == "mode" ? update with { Metadata = HumidityControlModeCc.ModeMetadata(supported) } : update;
    }

    internal static HumidityControlModeReport Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}

/// <summary>Asks for the supported modes.</summary>
public sealed class HumidityControlModeSupportedGet : CcGet<HumidityControlModeSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlMode;

    /// <inheritdoc/>
    public override byte Command => HumidityControlModeCc.SupportedGet;
}

/// <summary>The supported modes (Off is always included).</summary>
/// <param name="supportedModes">The modes.</param>
public sealed class HumidityControlModeSupportedReport(IReadOnlyList<int> supportedModes) : CommandClass
{
    /// <summary>The modes.</summary>
    public IReadOnlyList<int> SupportedModes => supportedModes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlMode;

    /// <inheritdoc/>
    public override byte Command => HumidityControlModeCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Bytes(BitMask.Encode(supportedModes, supportedModes.Count == 0 ? 0 : supportedModes.Max(), 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedModes"), supportedModes);
    }

    internal static HumidityControlModeSupportedReport Parse(CcFrame frame, CcContext context)
    {
        if (frame.Payload.Length < 1) throw new PayloadTooShortException(1, 0);
        var modes = BitMask.Parse(frame.Payload.Span, 0);
        if (!modes.Contains(0)) modes.Insert(0, 0);
        return new HumidityControlModeSupportedReport(modes);
    }
}
