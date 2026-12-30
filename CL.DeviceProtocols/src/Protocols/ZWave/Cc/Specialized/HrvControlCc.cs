using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, section 2.2.46); zwave-js does not have this command class.

/// <summary>What can be controlled by hand in a ventilation system.</summary>
[Flags]
public enum HrvManualControls : byte
{
    /// <summary>Nothing.</summary>
    None = 0,
    /// <summary>The bypass can be opened and closed.</summary>
    BypassOpenClose = 0x01,
    /// <summary>The bypass has an automatic mode.</summary>
    BypassAuto = 0x02,
    /// <summary>The bypass can be opened partly.</summary>
    ModulatedBypass = 0x04,
    /// <summary>The ventilation rate can be set.</summary>
    VentilationRate = 0x08,
}

/// <summary>HRV Control CC (0x39): mode, bypass and ventilation rate of a heat recovery ventilation system.</summary>
/// <remarks>The device ignores bypass and ventilation rate unless it is in mode <see cref="Manual"/>.</remarks>
public static class HrvControlCc
{
    /// <summary>Mode Set.</summary>
    public const byte ModeSet = 0x01;
    /// <summary>Mode Get.</summary>
    public const byte ModeGet = 0x02;
    /// <summary>Mode Report.</summary>
    public const byte ModeReport = 0x03;
    /// <summary>Bypass Set.</summary>
    public const byte BypassSet = 0x04;
    /// <summary>Bypass Get.</summary>
    public const byte BypassGet = 0x05;
    /// <summary>Bypass Report.</summary>
    public const byte BypassReport = 0x06;
    /// <summary>Ventilation Rate Set.</summary>
    public const byte VentilationRateSet = 0x07;
    /// <summary>Ventilation Rate Get.</summary>
    public const byte VentilationRateGet = 0x08;
    /// <summary>Ventilation Rate Report.</summary>
    public const byte VentilationRateReport = 0x09;
    /// <summary>Mode Supported Get.</summary>
    public const byte ModeSupportedGet = 0x0A;
    /// <summary>Mode Supported Report.</summary>
    public const byte ModeSupportedReport = 0x0B;

    /// <summary>The mode in which bypass and ventilation rate can be set.</summary>
    public const byte Manual = 0x04;
    /// <summary>Bypass value: automatic.</summary>
    public const byte BypassAutomatic = 0xFE;
    /// <summary>Bypass value: open. Ventilation rate: on.</summary>
    public const byte FullyOn = 0xFF;

    /// <summary>Names of the modes.</summary>
    public static IReadOnlyDictionary<int, string> ModeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Off",
        [0x01] = "Demand / Automatic",
        [0x02] = "Schedule",
        [0x03] = "Energy savings mode",
        [0x04] = "Manual",
    };

    /// <summary>"mode".</summary>
    public static ValueId Mode(byte endpoint = 0) => new(CommandClasses.HRVControl, endpoint, "mode");
    /// <summary>"bypass": 0 closed, 1–99 percent open, 254 automatic, 255 open.</summary>
    public static ValueId Bypass(byte endpoint = 0) => new(CommandClasses.HRVControl, endpoint, "bypass");
    /// <summary>"ventilationRate": 0 off, 1–99 percent, 255 on.</summary>
    public static ValueId VentilationRate(byte endpoint = 0) => new(CommandClasses.HRVControl, endpoint, "ventilationRate");
    /// <summary>"supportedModes".</summary>
    public static ValueId SupportedModes(byte endpoint = 0) => new(CommandClasses.HRVControl, endpoint, "supportedModes");
    /// <summary>"supportedManualControls": the bits of <see cref="HrvManualControls"/>.</summary>
    public static ValueId SupportedManualControls(byte endpoint = 0) => new(CommandClasses.HRVControl, endpoint, "supportedManualControls");

    /// <summary>Metadata of "mode".</summary>
    /// <param name="supportedModes">The modes of the device, or null for all.</param>
    public static ValueMetadata ModeMetadata(IEnumerable<int>? supportedModes = null) =>
        ValueMetadata.Number("Ventilation mode", 0, 31) with { States = Sg2.States(ModeNames, supportedModes) };

    /// <summary>Metadata of "bypass".</summary>
    /// <param name="controls">What the device can do.</param>
    public static ValueMetadata BypassMetadata(HrvManualControls controls)
    {
        var states = new Dictionary<long, string> { [0] = "Closed" };
        if (controls.HasFlag(HrvManualControls.BypassAuto)) states[BypassAutomatic] = "Automatic";
        states[FullyOn] = "Open";
        return ValueMetadata.Number("Bypass", 0, 255) with { States = states, AllowManualEntry = controls.HasFlag(HrvManualControls.ModulatedBypass) };
    }

    /// <summary>Metadata of "ventilationRate".</summary>
    public static ValueMetadata VentilationRateMetadata { get; } = ValueMetadata.Number("Ventilation rate", 0, 255) with
    {
        States = new Dictionary<long, string> { [0] = "Off", [FullyOn] = "On" },
        AllowManualEntry = true,
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.HRVControl, 1, new Dictionary<byte, CcParser>
    {
        [ModeSet] = (f, _) => new HrvControlModeSet((byte)(f.Reader().ReadByte() & 0x1F)),
        [ModeGet] = (_, _) => new HrvControlModeGet(),
        [ModeReport] = (f, _) => new HrvControlModeReport((byte)(f.Reader().ReadByte() & 0x1F)),
        [BypassSet] = (f, _) => new HrvControlBypassSet(f.Reader().ReadByte()),
        [BypassGet] = (_, _) => new HrvControlBypassGet(),
        [BypassReport] = (f, _) => new HrvControlBypassReport(f.Reader().ReadByte()),
        [VentilationRateSet] = (f, _) => new HrvControlVentilationRateSet(f.Reader().ReadByte()),
        [VentilationRateGet] = (_, _) => new HrvControlVentilationRateGet(),
        [VentilationRateReport] = (f, _) => new HrvControlVentilationRateReport(f.Reader().ReadByte()),
        [ModeSupportedGet] = (_, _) => new HrvControlModeSupportedGet(),
        [ModeSupportedReport] = HrvControlModeSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) => id.Property switch
        {
            "mode" => new HrvControlModeSet(Sg2.Member(ModeNames, value, "ventilation mode")),
            "bypass" => new HrvControlBypassSet(Level(value, "Bypass", allowAutomatic: true)),
            "ventilationRate" => new HrvControlVentilationRateSet(Level(value, "Ventilation rate", allowAutomatic: false)),
            _ => null,
        },
        PollValue = id => id.Property switch
        {
            "mode" => new HrvControlModeGet(),
            "bypass" => new HrvControlBypassGet(),
            "ventilationRate" => new HrvControlVentilationRateGet(),
            _ => null,
        },
    };

    // The other values are reserved and must not be sent.
    private static byte Level(object? value, string what, bool allowAutomatic)
    {
        var level = Sg2.InRange(value, 0, 255, what);
        if (level <= 99 || level == FullyOn || (allowAutomatic && level == BypassAutomatic)) return (byte)level;
        throw new ArgumentException($"{what} must be 0 to 99{(allowAutomatic ? ", 254 (automatic)" : "")} or 255, got {level}.");
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported ventilation modes...");
            var supported = await ctx.GetAsync(new HrvControlModeSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsFailure) return supported.Ok();
            ctx.SetMetadata(Mode(ctx.EndpointIndex), ModeMetadata(supported.Value!.SupportedModes));
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying ventilation mode...");
            await ctx.GetAsync(new HrvControlModeGet(), ct).ConfigureAwait(false);
            var controls = (HrvManualControls)(Sg2.Number(ctx.GetValue(SupportedManualControls(ctx.EndpointIndex))) ?? 0);
            if ((controls & (HrvManualControls.BypassOpenClose | HrvManualControls.BypassAuto | HrvManualControls.ModulatedBypass)) != 0)
                await ctx.GetAsync(new HrvControlBypassGet(), ct).ConfigureAwait(false);
            if (controls.HasFlag(HrvManualControls.VentilationRate))
                await ctx.GetAsync(new HrvControlVentilationRateGet(), ct).ConfigureAwait(false);
            return Result.Success();
        }
    }
}

/// <summary>Sets the ventilation mode.</summary>
/// <param name="mode">The mode (see <see cref="HrvControlCc.ModeNames"/>).</param>
public sealed class HrvControlModeSet(byte mode) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.ModeSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(mode & 0x1F));
}

/// <summary>Asks for the ventilation mode.</summary>
public sealed class HrvControlModeGet : CcGet<HrvControlModeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.ModeGet;
}

/// <summary>The ventilation mode.</summary>
/// <param name="mode">The mode (see <see cref="HrvControlCc.ModeNames"/>).</param>
public sealed class HrvControlModeReport(byte mode) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.ModeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(mode & 0x1F));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        yield return new ValueUpdate(HrvControlCc.Mode(EndpointIndex), (int)mode,
            HrvControlCc.ModeMetadata(Sg2.Numbers(storedValue(HrvControlCc.SupportedModes(EndpointIndex)))));
    }
}

/// <summary>Sets the bypass. Ignored by the device unless it is in manual mode.</summary>
/// <param name="bypass">0 closed, 1–99 percent open, 254 automatic, 255 open.</param>
public sealed class HrvControlBypassSet(byte bypass) : CommandClass
{
    /// <summary>The bypass.</summary>
    public byte Bypass => bypass;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.BypassSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(bypass);
}

/// <summary>Asks for the bypass.</summary>
public sealed class HrvControlBypassGet : CcGet<HrvControlBypassReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.BypassGet;
}

/// <summary>The bypass.</summary>
/// <param name="bypass">0 closed, 1–99 percent open, 254 automatic, 255 open.</param>
public sealed class HrvControlBypassReport(byte bypass) : CommandClass
{
    /// <summary>The bypass.</summary>
    public byte Bypass => bypass;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.BypassReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(bypass);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        if (bypass is > 99 and < HrvControlCc.BypassAutomatic) yield break; // reserved
        var controls = Sg2.Number(storedValue(HrvControlCc.SupportedManualControls(EndpointIndex))) is { } c
            ? (HrvManualControls)c
            : HrvManualControls.BypassAuto | HrvManualControls.ModulatedBypass;
        yield return new ValueUpdate(HrvControlCc.Bypass(EndpointIndex), (int)bypass, HrvControlCc.BypassMetadata(controls));
    }
}

/// <summary>Sets the ventilation rate. Ignored by the device unless it is in manual mode.</summary>
/// <param name="ventilationRate">0 off, 1–99 percent, 255 on.</param>
public sealed class HrvControlVentilationRateSet(byte ventilationRate) : CommandClass
{
    /// <summary>The rate.</summary>
    public byte VentilationRate => ventilationRate;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.VentilationRateSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(ventilationRate);
}

/// <summary>Asks for the ventilation rate.</summary>
public sealed class HrvControlVentilationRateGet : CcGet<HrvControlVentilationRateReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.VentilationRateGet;
}

/// <summary>The ventilation rate.</summary>
/// <param name="ventilationRate">0 off, 1–99 percent, 255 on.</param>
public sealed class HrvControlVentilationRateReport(byte ventilationRate) : CommandClass
{
    /// <summary>The rate.</summary>
    public byte VentilationRate => ventilationRate;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.VentilationRateReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(ventilationRate);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (ventilationRate is > 99 and < HrvControlCc.FullyOn) yield break; // reserved
        yield return new ValueUpdate(HrvControlCc.VentilationRate(EndpointIndex), (int)ventilationRate, HrvControlCc.VentilationRateMetadata);
    }
}

/// <summary>Asks which modes and manual controls the device has.</summary>
public sealed class HrvControlModeSupportedGet : CcGet<HrvControlModeSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.ModeSupportedGet;
}

/// <summary>The modes and manual controls of the device.</summary>
/// <param name="supportedModes">The modes (see <see cref="HrvControlCc.ModeNames"/>).</param>
/// <param name="manualControls">What can be controlled in manual mode.</param>
public sealed class HrvControlModeSupportedReport(IReadOnlyList<int> supportedModes, HrvManualControls manualControls) : CommandClass
{
    /// <summary>The modes.</summary>
    public IReadOnlyList<int> SupportedModes => supportedModes;

    /// <summary>What can be controlled in manual mode.</summary>
    public HrvManualControls ManualControls => manualControls;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HRVControl;

    /// <inheritdoc/>
    public override byte Command => HrvControlCc.ModeSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((byte)manualControls & 0x0F)).Bytes(Sg2.ToBitMask(supportedModes));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(HrvControlCc.SupportedModes(EndpointIndex), supportedModes);
        yield return new ValueUpdate(HrvControlCc.SupportedManualControls(EndpointIndex), (int)manualControls);
    }

    internal static HrvControlModeSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var controls = (HrvManualControls)(r.ReadByte() & 0x0F);
        return new HrvControlModeSupportedReport(Sg2.FromBitMask(r.ReadRest()), controls);
    }
}
