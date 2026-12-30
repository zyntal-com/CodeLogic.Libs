using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ThermostatSetbackCC.ts (implemented version 1).

/// <summary>Thermostat Setback CC (0x47): energy-saving offsets from the setpoint.</summary>
/// <remarks>zwave-js defines no values for this CC (type and state must be set together), so reports store nothing.</remarks>
public static class ThermostatSetbackCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>Setback type names as zwave-js <c>SetbackType</c>.</summary>
    public static IReadOnlyDictionary<int, string> TypeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "None",
        [0x01] = "Temporary",
        [0x02] = "Permanent",
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ThermostatSetback, 1, new Dictionary<byte, CcParser>
    {
        [Set] = ThermostatSetbackSet.Parse,
        [Get] = (_, _) => new ThermostatSetbackGet(),
        [Report] = ThermostatSetbackReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying the current thermostat state...");
            var report = await ctx.GetAsync(new ThermostatSetbackGet(), ct);
            if (report.IsSuccess)
                ctx.Log($"received current state: setback type: {Sg2.Name(TypeNames, report.Value!.SetbackType)}, setback state: {report.Value.SetbackState}");
            return Result.Success();
        }),
        PollValue = id => id.Property is "setbackType" or "setbackState" ? new ThermostatSetbackGet() : null,
    };
}

/// <summary>Special setback states.</summary>
public enum SetbackSpecialState : byte
{
    /// <summary>Frost protection (0x79).</summary>
    FrostProtection = 0x79,
    /// <summary>Energy saving (0x7A).</summary>
    EnergySaving = 0x7A,
    /// <summary>Unused (0x7F).</summary>
    Unused = 0x7F,
}

/// <summary>A setback state: an offset from the setpoint in Kelvin (-12.8 to 12, steps of 0.1) or a special state.</summary>
/// <remarks>Ported from zwave-js <c>SetbackState</c> with <c>encodeSetbackState</c> / <c>decodeSetbackState</c> (cc/src/lib/serializers.ts).</remarks>
public readonly record struct SetbackState
{
    private SetbackState(double? kelvin, SetbackSpecialState? special)
    {
        Kelvin = kelvin;
        Special = special;
    }

    /// <summary>The offset in Kelvin, when not a special state.</summary>
    public double? Kelvin { get; }

    /// <summary>The special state, when it is one.</summary>
    public SetbackSpecialState? Special { get; }

    /// <summary>An offset in Kelvin.</summary>
    public static SetbackState FromKelvin(double kelvin) => new(kelvin, null);

    /// <summary>A special state.</summary>
    public static SetbackState FromSpecial(SetbackSpecialState special) => new(null, special);

    /// <summary>Encodes as one signed byte (offsets are clamped to -12.8..12).</summary>
    public byte Encode() => Special is { } s
        ? (byte)s
        : (byte)(sbyte)Math.Floor(Math.Clamp(Kelvin ?? 0, -12.8, 12) * 10 + 0.5); // JS Math.round

    /// <summary>
    /// Decodes one byte; null for an unknown special value (above 120). Values up to 120 are tenths of a Kelvin.
    /// </summary>
    public static SetbackState? Decode(byte b)
    {
        var val = (sbyte)b;
        if (val > 120) return Enum.IsDefined((SetbackSpecialState)b) ? FromSpecial((SetbackSpecialState)b) : null;
        return FromKelvin(val / 10.0);
    }

    /// <summary>Decodes like zwave-js Thermostat Setback: an unknown special value is kept as its raw number.</summary>
    internal static SetbackState DecodeOrRaw(byte b) => Decode(b) ?? FromKelvin((sbyte)b);

    /// <summary>The zwave-js name of a special state ("Frost Protection", "Energy Saving", "Unused").</summary>
    public static string SpecialName(SetbackSpecialState special) => special switch
    {
        SetbackSpecialState.FrostProtection => "Frost Protection",
        SetbackSpecialState.EnergySaving => "Energy Saving",
        SetbackSpecialState.Unused => "Unused",
        _ => special.ToString(),
    };

    /// <summary>The state as zwave-js stores it in a value: the offset as a number, or the special state's name.</summary>
    public object AsValue() => Special is { } s ? SpecialName(s) : Kelvin ?? 0;

    /// <inheritdoc/>
    public override string ToString() => Special is { } s ? SpecialName(s) : $"{(Kelvin ?? 0).ToString(CultureInfo.InvariantCulture)} K";
}

/// <summary>Sets the setback.</summary>
/// <param name="setbackType">The type (see <see cref="ThermostatSetbackCc.TypeNames"/>).</param>
/// <param name="setbackState">The state.</param>
public sealed class ThermostatSetbackSet(byte setbackType, SetbackState setbackState) : CommandClass
{
    /// <summary>The type.</summary>
    public byte SetbackType => setbackType;

    /// <summary>The state.</summary>
    public SetbackState SetbackState => setbackState;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetback;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetbackCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(setbackType & 0x03)).Byte(setbackState.Encode());

    internal static ThermostatSetbackSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = (byte)(r.ReadByte() & 0x03);
        return new ThermostatSetbackSet(type, SetbackState.DecodeOrRaw(r.ReadByte()));
    }
}

/// <summary>Asks for the setback.</summary>
public sealed class ThermostatSetbackGet : CcGet<ThermostatSetbackReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetback;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetbackCc.Get;
}

/// <summary>The setback.</summary>
/// <param name="setbackType">The type.</param>
/// <param name="setbackState">The state.</param>
public sealed class ThermostatSetbackReport(byte setbackType, SetbackState setbackState) : CommandClass
{
    /// <summary>The type.</summary>
    public byte SetbackType => setbackType;

    /// <summary>The state.</summary>
    public SetbackState SetbackState => setbackState;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetback;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetbackCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(setbackType & 0x03)).Byte(setbackState.Encode());

    internal static ThermostatSetbackReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = (byte)(r.ReadByte() & 0x03);
        return new ThermostatSetbackReport(type, SetbackState.DecodeOrRaw(r.ReadByte()));
    }
}
