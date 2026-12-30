using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ThermostatFanModeCC.ts (implemented version 5).

/// <summary>Thermostat Fan Mode CC (0x44): the fan mode of a thermostat and (version 3) whether the fan is off.</summary>
public static class ThermostatFanModeCc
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

    /// <summary>Fan mode names as zwave-js <c>ThermostatFanMode</c>.</summary>
    public static IReadOnlyDictionary<int, string> ModeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Auto low",
        [0x01] = "Low",
        [0x02] = "Auto high",
        [0x03] = "High",
        [0x04] = "Auto medium",
        [0x05] = "Medium",
        [0x06] = "Circulation",
        [0x07] = "Humidity circulation",
        [0x08] = "Left and right",
        [0x09] = "Up and down",
        [0x0A] = "Quiet",
        [0x0B] = "External circulation",
    };

    /// <summary>"off" (version 3).</summary>
    public static ValueId TurnedOff(byte endpoint = 0) => new(CommandClasses.ThermostatFanMode, endpoint, "off");
    /// <summary>"mode".</summary>
    public static ValueId FanMode(byte endpoint = 0) => new(CommandClasses.ThermostatFanMode, endpoint, "mode");
    /// <summary>"supportedModes" (internal).</summary>
    public static ValueId SupportedFanModes(byte endpoint = 0) => new(CommandClasses.ThermostatFanMode, endpoint, "supportedModes");

    /// <summary>Metadata of "mode", optionally restricted to the supported modes.</summary>
    public static ValueMetadata FanModeMetadata(IEnumerable<int>? supported = null) =>
        ValueMetadata.Number("Thermostat fan mode", 0, 255) with { States = Sg2.States(ModeNames, supported) };

    /// <summary>The definition.</summary>
    /// <remarks>
    /// Both values travel in one command, so setting "mode" keeps the stored "off" flag and setting "off" keeps the
    /// stored mode (<see cref="ArgumentException"/> when it is not known yet), as in zwave-js. A
    /// <see cref="ThermostatFanModeValue"/> sets both at once and is accepted for either property.
    /// </remarks>
    public static CcDefinition Definition { get; } = new(CommandClasses.ThermostatFanMode, 5, new Dictionary<byte, CcParser>
    {
        [Set] = ThermostatFanModeSet.Parse,
        [Get] = (_, _) => new ThermostatFanModeGet(),
        [Report] = ThermostatFanModeReport.Parse,
        [SupportedGet] = (_, _) => new ThermostatFanModeSupportedGet(),
        [SupportedReport] = ThermostatFanModeSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) => id.Property switch
        {
            "mode" or "off" when value is ThermostatFanModeValue v => new ThermostatFanModeSet(v.Mode, v.Off),
            "mode" => new ThermostatFanModeSet(Sg2.Member(ModeNames, value, "thermostat fan mode"),
                Sg2.Stored(options, TurnedOff(id.Endpoint)) as bool?),
            "off" => SetOff(id, Cch.ToBool(value), options),
            _ => null,
        },
        PollValue = id => id.Property is "mode" or "off" ? new ThermostatFanModeGet() : null,
    };

    private static ThermostatFanModeSet SetOff(ValueId id, bool off, ValueSetOptions options) =>
        Sg2.Number(Sg2.Stored(options, FanMode(id.Endpoint))) is { } mode
            ? new ThermostatFanModeSet((byte)mode, off)
            : throw new ArgumentException("The \"off\" property cannot be changed before the fan mode is known!");

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported thermostat fan modes...");
            var supported = await ctx.GetAsync(new ThermostatFanModeSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsFailure)
            {
                ctx.Log("Querying supported thermostat fan modes timed out, skipping interview...");
                return supported.Ok();
            }
            var modes = supported.Value!.SupportedModes;
            ctx.Log("received supported thermostat fan modes: " + string.Join(", ", modes.Select(m => Sg2.Name(ModeNames, m))));
            // ThermostatFanModeCCSupportedReport.persistValues: restrict the mode states to the supported ones.
            ctx.SetMetadata(FanMode(ctx.EndpointIndex), FanModeMetadata(modes));
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying current thermostat fan mode...");
            var report = await ctx.GetAsync(new ThermostatFanModeGet(), ct).ConfigureAwait(false);
            if (report.IsSuccess)
                ctx.Log($"received current thermostat fan mode: {Sg2.Name(ModeNames, report.Value!.Mode)}{(report.Value.Off == true ? " (turned off)" : "")}");
            return Result.Success();
        }
    }
}

/// <summary>A fan mode with the off flag, for <see cref="CcDefinition.SetValue"/>.</summary>
/// <param name="Mode">The fan mode.</param>
/// <param name="Off">Whether the fan is off (version 3).</param>
public readonly record struct ThermostatFanModeValue(byte Mode, bool? Off);

/// <summary>Sets the fan mode.</summary>
/// <param name="mode">The mode (see <see cref="ThermostatFanModeCc.ModeNames"/>).</param>
/// <param name="off">Turn the fan off (version 3).</param>
public sealed class ThermostatFanModeSet(byte mode, bool? off = null) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <summary>Whether to turn the fan off.</summary>
    public bool? Off => off;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatFanMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatFanModeCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((off == true ? 0x80 : 0) | (mode & 0x0F)));

    internal static ThermostatFanModeSet Parse(CcFrame frame, CcContext context)
    {
        var b = frame.Reader().ReadByte();
        return new ThermostatFanModeSet((byte)(b & 0x0F), (b & 0x80) != 0);
    }
}

/// <summary>Asks for the fan mode.</summary>
public sealed class ThermostatFanModeGet : CcGet<ThermostatFanModeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatFanMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatFanModeCc.Get;
}

/// <summary>The fan mode.</summary>
/// <param name="mode">The mode.</param>
/// <param name="off">Whether the fan is off (null when the node's version is below 3).</param>
public sealed class ThermostatFanModeReport(byte mode, bool? off = null) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <summary>Whether the fan is off.</summary>
    public bool? Off => off;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatFanMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatFanModeCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((off == true ? 0x80 : 0) | (mode & 0x0F)));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("mode"), (int)mode, ThermostatFanModeCc.FanModeMetadata());
        if (off is not null) yield return new ValueUpdate(Value("off"), off, ValueMetadata.Boolean("Thermostat fan turned off"));
    }

    /// <summary>The values with the mode states restricted to the stored supported modes (zwave-js keeps the metadata of the Supported Report).</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        var supported = Sg2.Numbers(storedValue(Value("supportedModes")));
        foreach (var update in GetValues())
            yield return update.Id.Property == "mode" ? update with { Metadata = ThermostatFanModeCc.FanModeMetadata(supported) } : update;
    }

    internal static ThermostatFanModeReport Parse(CcFrame frame, CcContext context)
    {
        var b = frame.Reader().ReadByte();
        // The off flag exists from version 3; zwave-js only persists it then (unknown versions count as 1).
        var version = Math.Max((byte)1, context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, CommandClasses.ThermostatFanMode));
        return new ThermostatFanModeReport((byte)(b & 0x0F), version >= 3 ? (b & 0x80) != 0 : null);
    }
}

/// <summary>Asks for the supported fan modes.</summary>
public sealed class ThermostatFanModeSupportedGet : CcGet<ThermostatFanModeSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatFanMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatFanModeCc.SupportedGet;
}

/// <summary>The supported fan modes.</summary>
/// <param name="supportedModes">The modes.</param>
public sealed class ThermostatFanModeSupportedReport(IReadOnlyList<int> supportedModes) : CommandClass
{
    /// <summary>The modes.</summary>
    public IReadOnlyList<int> SupportedModes => supportedModes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatFanMode;

    /// <inheritdoc/>
    public override byte Command => ThermostatFanModeCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Bytes(BitMask.Encode(supportedModes, supportedModes.Count == 0 ? 0 : supportedModes.Max(), 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedModes"), supportedModes);
    }

    internal static ThermostatFanModeSupportedReport Parse(CcFrame frame, CcContext context) => new(BitMask.Parse(frame.Payload.Span, 0));
}
