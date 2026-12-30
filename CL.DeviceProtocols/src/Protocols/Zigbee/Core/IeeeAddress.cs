using System.Buffers.Binary;
using System.Globalization;

namespace CL.DeviceProtocols.Protocols.Zigbee.Core;

/// <summary>The address that a Zigbee chip was made with (EUI64). It stays the same, unlike the short one in the network.</summary>
/// <param name="Value">The number; its highest bytes are the maker.</param>
public readonly record struct IeeeAddress(ulong Value) : IComparable<IeeeAddress>
{
    /// <summary>Stands for "not known".</summary>
    public static IeeeAddress Unknown { get; } = new(ulong.MaxValue);

    /// <summary>Whether it is a real one.</summary>
    public bool IsKnown => Value is not (0 or ulong.MaxValue);

    /// <summary>From the eight bytes on the wire, lowest first.</summary>
    public static IeeeAddress FromWire(ReadOnlySpan<byte> bytes) => new(BinaryPrimitives.ReadUInt64LittleEndian(bytes));

    /// <summary>The eight bytes on the wire, lowest first.</summary>
    public byte[] ToWire()
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, Value);
        return bytes;
    }

    /// <summary>Reads "0x00124b0012345678", also without 0x, or with ':' or '-' between the bytes.</summary>
    public static bool TryParse(string? text, out IeeeAddress address)
    {
        var hex = (text ?? "").Trim().Replace(":", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        var ok = hex.Length == 16 & ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value);
        address = new IeeeAddress(ok ? value : 0);
        return ok;
    }

    /// <summary>Reads what <see cref="ToString"/> writes.</summary>
    /// <exception cref="FormatException">It is no address.</exception>
    public static IeeeAddress Parse(string text) => TryParse(text, out var a) ? a : throw new FormatException($"\"{text}\" is no IEEE address.");

    /// <inheritdoc/>
    public int CompareTo(IeeeAddress other) => Value.CompareTo(other.Value);

    /// <summary>"0x00124b0012345678".</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"0x{Value:x16}");
}
