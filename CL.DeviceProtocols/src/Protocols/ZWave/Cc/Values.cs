using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

/// <summary>Identifies one value of a node: CC, endpoint, property and optional key.</summary>
/// <remarks>Ported from zwave-js <c>ValueID</c>. Property keys are kept as strings (numbers in invariant form).</remarks>
/// <param name="CommandClass">The CC.</param>
/// <param name="Endpoint">The endpoint.</param>
/// <param name="Property">The property, e.g. "currentValue".</param>
/// <param name="PropertyKey">The sub-key, e.g. a sensor type or parameter number.</param>
public readonly record struct ValueId(CommandClasses CommandClass, byte Endpoint, string Property, string? PropertyKey = null)
{
    /// <inheritdoc/>
    public override string ToString() =>
        $"{CommandClass}[{Endpoint}].{Property}{(PropertyKey is null ? "" : $"[{PropertyKey}]")}";
}

/// <summary>The kind of a value.</summary>
public enum ValueKind : byte
{
    /// <summary>Anything.</summary>
    Any,
    /// <summary>A bool.</summary>
    Boolean,
    /// <summary>A number.</summary>
    Number,
    /// <summary>A string.</summary>
    String,
    /// <summary>A <see cref="Duration"/>.</summary>
    Duration,
    /// <summary>Bytes.</summary>
    Buffer,
    /// <summary>A list of numbers.</summary>
    NumberArray,
    /// <summary>A color (component → level).</summary>
    Color,
}

/// <summary>Describes a value: kind, access, range, unit and known states.</summary>
public sealed record ValueMetadata
{
    /// <summary>The kind.</summary>
    public ValueKind Kind { get; init; } = ValueKind.Any;

    /// <summary>Can be read.</summary>
    public bool Readable { get; init; } = true;

    /// <summary>Can be set.</summary>
    public bool Writeable { get; init; }

    /// <summary>A label.</summary>
    public string? Label { get; init; }

    /// <summary>A longer description.</summary>
    public string? Description { get; init; }

    /// <summary>Lowest value.</summary>
    public double? Min { get; init; }

    /// <summary>
    /// Whether values other than the <see cref="States"/> may be entered (between <see cref="Min"/> and
    /// <see cref="Max"/>); null when not stated. Set for Configuration parameters, as in zwave-js.
    /// </summary>
    public bool? AllowManualEntry { get; init; }

    /// <summary>Highest value.</summary>
    public double? Max { get; init; }

    /// <summary>Least number of characters or bytes of a <see cref="ValueKind.String"/> or <see cref="ValueKind.Buffer"/>.</summary>
    public int? MinLength { get; init; }

    /// <summary>Greatest number of characters or bytes of a <see cref="ValueKind.String"/> or <see cref="ValueKind.Buffer"/>.</summary>
    public int? MaxLength { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Named states.</summary>
    public IReadOnlyDictionary<long, string>? States { get; init; }

    /// <summary>Default value.</summary>
    public object? Default { get; init; }

    /// <summary>Whether the value is an event (not stored, only reported).</summary>
    public bool Stateless { get; init; }

    /// <summary>A read-only bool.</summary>
    public static ValueMetadata ReadOnlyBoolean(string label) => new() { Kind = ValueKind.Boolean, Label = label };

    /// <summary>A read/write bool.</summary>
    public static ValueMetadata Boolean(string label) => new() { Kind = ValueKind.Boolean, Label = label, Writeable = true };

    /// <summary>A read-only number.</summary>
    public static ValueMetadata ReadOnlyNumber(string label, double? min = null, double? max = null, string? unit = null) =>
        new() { Kind = ValueKind.Number, Label = label, Min = min, Max = max, Unit = unit };

    /// <summary>A read/write number.</summary>
    public static ValueMetadata Number(string label, double? min = null, double? max = null, string? unit = null) =>
        new() { Kind = ValueKind.Number, Label = label, Min = min, Max = max, Unit = unit, Writeable = true };

    /// <summary>A write-only value (e.g. a target).</summary>
    public static ValueMetadata WriteOnly(ValueKind kind, string label) => new() { Kind = kind, Label = label, Readable = false, Writeable = true };
}

/// <summary>
/// A command that carries a "precision/scale/size" number whose encoding can be fixed for devices that accept only
/// one (zwave-js <c>overrideFloatEncoding</c>).
/// </summary>
public interface IFloatEncoded
{
    /// <summary>Decimal places to encode with, or null for as few as the value needs.</summary>
    int? Precision { get; set; }

    /// <summary>Least number of value bytes (1, 2 or 4), or null for the smallest that fits.</summary>
    int? Size { get; set; }
}

/// <summary>A value reported by a command.</summary>
/// <param name="Id">Which value.</param>
/// <param name="Value">The value (null: unknown).</param>
/// <param name="Metadata">Metadata to store, when the report defines it.</param>
/// <param name="IsEvent">An event (e.g. a scene press): raised, not stored.</param>
public sealed record ValueUpdate(ValueId Id, object? Value, ValueMetadata? Metadata = null, bool IsEvent = false);

/// <summary>A transition duration as Z-Wave encodes it.</summary>
/// <remarks>Ported from zwave-js <c>Duration</c>.</remarks>
/// <param name="Kind">Seconds, unknown or the device default.</param>
/// <param name="Value">Length when <see cref="Kind"/> is <see cref="DurationKind.Time"/>.</param>
public readonly record struct Duration(DurationKind Kind, TimeSpan Value = default)
{
    /// <summary>The device's default duration.</summary>
    public static Duration Default => new(DurationKind.Default);

    /// <summary>Unknown.</summary>
    public static Duration Unknown => new(DurationKind.Unknown);

    /// <summary>A length of time (rounded to what the encoding can carry).</summary>
    public static Duration FromTime(TimeSpan value) => new(DurationKind.Time, value);

    /// <summary>Decodes a report byte (0xFE unknown; 0xFF is reserved in reports and read as unknown).</summary>
    public static Duration ParseReport(byte b) => b switch
    {
        <= 0x7F => FromTime(TimeSpan.FromSeconds(b)),
        <= 0xFD => FromTime(TimeSpan.FromMinutes(b - 0x7F)),
        _ => Unknown,
    };

    /// <summary>Decodes a set byte (0xFF device default).</summary>
    public static Duration ParseSet(byte b) => b switch
    {
        0xFF => Default,
        0xFE => FromTime(TimeSpan.FromMinutes(127)), // means "unknown" only in reports
        _ => ParseReport(b),
    };

    /// <summary>Encodes for a set command: up to 127 s in seconds, up to 126 min in minutes, else default.</summary>
    public byte Encode()
    {
        if (Kind == DurationKind.Default) return 0xFF;
        if (Kind == DurationKind.Unknown) return 0xFE;
        var seconds = (int)Math.Round(Value.TotalSeconds);
        if (seconds <= 0x7F) return (byte)Math.Max(0, seconds);
        var minutes = (int)Math.Round(Value.TotalMinutes);
        return minutes <= 0x7E ? (byte)(0x7F + minutes) : (byte)0xFE;
    }

    /// <inheritdoc/>
    public override string ToString() => Kind switch
    {
        DurationKind.Time => Value.TotalSeconds < 60 ? $"{Value.TotalSeconds:0}s" : $"{Value.TotalMinutes:0}min",
        _ => Kind.ToString().ToLowerInvariant(),
    };
}

/// <summary>Kinds of <see cref="Duration"/>.</summary>
public enum DurationKind : byte
{
    /// <summary>A length of time.</summary>
    Time,
    /// <summary>Unknown.</summary>
    Unknown,
    /// <summary>The device default.</summary>
    Default,
}

/// <summary>Encodings shared by many CCs.</summary>
/// <remarks>Ported from zwave-js core/src/values/Primitive.ts.</remarks>
public static class CcEncoding
{
    /// <summary>
    /// Reads a "precision/scale/size" value: one byte with precision (3 bits), scale (2 bits) and size (3 bits),
    /// then a signed big-endian integer of that size.
    /// </summary>
    public static (double Value, byte Scale, int BytesRead) ReadFloatWithScale(ReadOnlySpan<byte> data, bool allowEmpty = false)
    {
        if (data.Length == 0) throw new PayloadTooShortException(1, 0);
        var precision = (data[0] & 0xE0) >> 5;
        var scale = (byte)((data[0] & 0x18) >> 3);
        var size = data[0] & 0x07;
        if (data[0] == 0 && allowEmpty) return (0, scale, 1);
        if (size is < 1 or > 4) throw new PayloadTooShortException(2, data.Length); // invalid size
        if (data.Length < 1 + size) throw new PayloadTooShortException(1 + size, data.Length);
        long raw = size switch
        {
            1 => (sbyte)data[1],
            2 => (short)((data[1] << 8) | data[2]),
            3 => ((sbyte)data[1] << 16) | (data[2] << 8) | data[3],
            _ => (int)((uint)data[1] << 24 | (uint)data[2] << 16 | (uint)data[3] << 8 | data[4]),
        };
        return (Math.Round(raw / Math.Pow(10, precision), precision), scale, 1 + size);
    }

    /// <summary>The smallest precision that represents <paramref name="value"/> exactly (up to 7).</summary>
    public static int GetPrecision(double value)
    {
        for (var p = 0; p < 7; p++)
            if (Math.Abs(Math.Round(value * Math.Pow(10, p)) - value * Math.Pow(10, p)) < 1e-9) return p;
        return 7;
    }

    /// <summary>
    /// Writes a "precision/scale/size" value with the smallest size that fits, or with <paramref name="size"/> bytes when
    /// that is larger (zwave-js <c>encodeFloatWithScale</c> with an override; a size never truncates the value).
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    /// <param name="scale">The scale.</param>
    /// <param name="precision">Decimal places, or null for as few as the value needs.</param>
    /// <param name="size">Least number of value bytes (1, 2 or 4), or null for the smallest that fits.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value does not fit in 4 bytes at the precision.</exception>
    public static PayloadWriter WriteFloatWithScale(this PayloadWriter writer, double value, byte scale, int? precision = null, int? size = null)
    {
        var p = precision ?? GetPrecision(value);
        var raw = RoundHalfUp(value * Math.Pow(10, p));
        // Without a fixed precision, give up decimals until the value fits in 4 bytes.
        while (precision is null && p > 0 && raw is < int.MinValue or > int.MaxValue)
            raw = RoundHalfUp(value * Math.Pow(10, --p));
        if (raw is < int.MinValue or > int.MaxValue || double.IsNaN(raw))
            throw new ArgumentOutOfRangeException(nameof(value), value, $"{value} does not fit in 4 bytes with {p} decimal place(s).");
        return WriteFloat(writer, (long)raw, p, scale, size);
    }

    // As JavaScript rounds, so that a fixed precision gives the same bytes as zwave-js.
    private static double RoundHalfUp(double value) => Math.Floor(value + 0.5);

    private static PayloadWriter WriteFloat(PayloadWriter writer, long raw, int p, byte scale, int? size)
    {
        var width = raw is >= sbyte.MinValue and <= sbyte.MaxValue ? 1 : raw is >= short.MinValue and <= short.MaxValue ? 2 : 4;
        if (size is { } wanted && wanted > width) width = wanted >= 4 ? 4 : 2;
        writer.Byte((byte)(((p & 0x07) << 5) | ((scale & 0x03) << 3) | width));
        return WriteSigned(writer, raw, width);
    }

    /// <summary>Writes a signed big-endian integer of 1, 2 or 4 bytes.</summary>
    public static PayloadWriter WriteSigned(this PayloadWriter writer, long value, int size) => size switch
    {
        1 => writer.Byte((byte)(sbyte)value),
        2 => writer.UInt16((ushort)(short)value),
        _ => writer.UInt32((uint)(int)value),
    };

    /// <summary>Reads a signed big-endian integer of 1, 2 or 4 bytes.</summary>
    public static int ReadSigned(ReadOnlySpan<byte> data, int size) => size switch
    {
        1 => (sbyte)data[0],
        2 => (short)((data[0] << 8) | data[1]),
        4 => (int)((uint)data[0] << 24 | (uint)data[1] << 16 | (uint)data[2] << 8 | data[3]),
        _ => throw new ArgumentOutOfRangeException(nameof(size)),
    };

    /// <summary>Reads an unsigned big-endian integer of 1 to 4 bytes.</summary>
    public static uint ReadUnsigned(ReadOnlySpan<byte> data, int size)
    {
        uint v = 0;
        for (var i = 0; i < size; i++) v = (v << 8) | data[i];
        return v;
    }

    /// <summary>A 0–99 level, or 0xFF ("on, last level") / 0xFE ("unknown") as reported by switches.</summary>
    public static object? ParseLevel(byte b) => b switch
    {
        <= 99 => (int)b,
        0xFF => 99,
        _ => null,
    };

    /// <summary>A binary report byte: 0x00 off, 0xFF on; anything else (0xFE unknown, invalid) is null.</summary>
    public static bool? ParseBinary(byte b) => b switch
    {
        0x00 => false,
        0xFF => true,
        _ => null,
    };
}
