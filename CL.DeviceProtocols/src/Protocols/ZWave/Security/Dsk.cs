using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>
/// The S2 device-specific key (DSK): the first 16 bytes of a node's public key, written as eight dash-separated groups
/// of five decimal digits (<c>12345-…</c>), each a big-endian 16-bit value. The first group is the PIN the user enters
/// during S2 Authenticated / Access Control inclusion (the node hides those two bytes in its Public Key Report).
/// </summary>
/// <remarks>Ported from zwave-js <c>core/src/dsk/index.ts</c>. PIN helpers added.</remarks>
public static class Dsk
{
    /// <summary>Length of a DSK in bytes.</summary>
    public const int Length = 16;

    /// <summary>Prefix of a QR code that carries only a DSK.</summary>
    public const string QrPrefix = "zws2dsk:";

    /// <summary>Formats 16 DSK bytes as <c>aaaaa-bbbbb-…-hhhhh</c>.</summary>
    /// <param name="dsk">The DSK. Throws <see cref="ArgumentException"/> unless it is 16 bytes.</param>
    public static string Format(ReadOnlySpan<byte> dsk)
    {
        if (dsk.Length != Length) throw new ArgumentException($"A DSK is {Length} bytes, got {dsk.Length}.", nameof(dsk));
        var sb = new StringBuilder(47);
        for (var i = 0; i < Length; i += 2)
        {
            if (i > 0) sb.Append('-');
            sb.Append(BinaryPrimitives.ReadUInt16BigEndian(dsk[i..]).ToString("D5", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>Whether <paramref name="dsk"/> is eight dash-separated groups of five digits, each at most 65535.</summary>
    public static bool IsValid([NotNullWhen(true)] string? dsk)
    {
        if (dsk is null || dsk.Length != 47) return false;
        for (var group = 0; group < 8; group++)
        {
            var start = group * 6;
            if (group > 0 && dsk[start - 1] != '-') return false;
            if (!TryParseGroup(dsk.AsSpan(start, 5), out _)) return false;
        }
        return true;
    }

    /// <summary>Parses a DSK string into its 16 bytes. Fails with <see cref="ZWaveErrors.DskInvalid"/>.</summary>
    /// <param name="dsk">The DSK, e.g. <c>51525-35455-41424-34445-31323-33435-21222-32425</c>.</param>
    public static Result<byte[]> Parse(string? dsk)
    {
        if (!IsValid(dsk))
            return Error.Validation(ZWaveErrors.DskInvalid, "The DSK must be in the form \"aaaaa-bbbbb-ccccc-ddddd-eeeee-fffff-11111-22222\".");
        var ret = new byte[Length];
        for (var group = 0; group < 8; group++)
        {
            TryParseGroup(dsk.AsSpan(group * 6, 5), out var value);
            BinaryPrimitives.WriteUInt16BigEndian(ret.AsSpan(group * 2), value);
        }
        return ret;
    }

    /// <summary>
    /// Extracts a DSK string from a scanned QR code that holds only a DSK (<c>zws2dsk:</c> prefix or none), for S2
    /// inclusion with the DSK filled in. Returns null when the string is not such a code.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>tryParseDSKFromQRCodeString</c>.</remarks>
    public static string? TryParseFromQrCodeString(string? qr)
    {
        if (qr is null) return null;
        qr = qr.Trim();
        if (qr.StartsWith(QrPrefix, StringComparison.Ordinal)) qr = qr[QrPrefix.Length..];
        return IsValid(qr) ? qr : null;
    }

    /// <summary>The PIN: the first two DSK bytes as a number (the first group of the DSK string).</summary>
    /// <param name="dsk">The DSK (at least 2 bytes; a full key works too).</param>
    public static ushort Pin(ReadOnlySpan<byte> dsk)
    {
        if (dsk.Length < 2) throw new ArgumentException("The DSK must hold at least the two PIN bytes.", nameof(dsk));
        return BinaryPrimitives.ReadUInt16BigEndian(dsk);
    }

    /// <summary>Formats a PIN as the five digits the user sees on the label.</summary>
    public static string FormatPin(ushort pin) => pin.ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>Parses the five-digit PIN a user entered. Fails with <see cref="ZWaveErrors.DskInvalid"/>.</summary>
    public static Result<ushort> ParsePin(string? pin)
    {
        var trimmed = pin?.Trim();
        if (trimmed is null || trimmed.Length != 5 || !TryParseGroup(trimmed.AsSpan(), out var value))
            return Error.Validation(ZWaveErrors.DskInvalid, "The PIN must be five digits between 00000 and 65535.");
        return value;
    }

    /// <summary>Writes the PIN into the first two bytes of a DSK or public key whose PIN bytes the node left out (zeroed).</summary>
    /// <param name="dskOrPublicKey">The DSK or public key to complete, changed in place.</param>
    /// <param name="pin">The PIN.</param>
    public static void ApplyPin(Span<byte> dskOrPublicKey, ushort pin)
    {
        if (dskOrPublicKey.Length < 2) throw new ArgumentException("The key must hold at least the two PIN bytes.", nameof(dskOrPublicKey));
        BinaryPrimitives.WriteUInt16BigEndian(dskOrPublicKey, pin);
    }

    /// <summary>
    /// The NWI home ID a SmartStart node uses while it asks for inclusion: DSK bytes 9–12, with bits 7 and 6 of the
    /// first byte set and bit 0 of the last byte cleared.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>nwiHomeIdFromDSK</c>.</remarks>
    public static byte[] NwiHomeId(ReadOnlySpan<byte> dsk)
    {
        if (dsk.Length < Length) throw new ArgumentException($"A DSK is {Length} bytes, got {dsk.Length}.", nameof(dsk));
        var ret = dsk.Slice(8, 4).ToArray();
        ret[0] |= 0b1100_0000;
        ret[3] &= 0b1111_1110;
        return ret;
    }

    /// <summary>
    /// The authentication home ID of a SmartStart node: DSK bytes 13–16, with bits 7 and 6 of the first byte cleared and
    /// bit 0 of the last byte set (zwave-js notes the specification has these the wrong way round).
    /// </summary>
    /// <remarks>Ported from zwave-js <c>authHomeIdFromDSK</c>.</remarks>
    public static byte[] AuthHomeId(ReadOnlySpan<byte> dsk)
    {
        if (dsk.Length < Length) throw new ArgumentException($"A DSK is {Length} bytes, got {dsk.Length}.", nameof(dsk));
        var ret = dsk.Slice(12, 4).ToArray();
        ret[0] &= 0b0011_1111;
        ret[3] |= 0b0000_0001;
        return ret;
    }

    private static bool TryParseGroup(ReadOnlySpan<char> digits, out ushort value)
    {
        value = 0;
        var n = 0;
        foreach (var c in digits)
        {
            if (c is < '0' or > '9') return false;
            n = n * 10 + (c - '0');
        }
        if (n > ushort.MaxValue) return false;
        value = (ushort)n;
        return true;
    }
}
