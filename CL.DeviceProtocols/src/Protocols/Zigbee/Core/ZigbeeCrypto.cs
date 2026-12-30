using System.Security.Cryptography;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Core;

/// <summary>Check sums, and the hash that turns an install code into a key.</summary>
/// <remarks>Ported from zigbee-herdsman <c>zspec/utils.ts</c> and <c>controller/helpers/installCodes.ts</c>.</remarks>
public static class ZigbeeCrypto
{
    /// <summary>The key that every device of the Home Automation profile knows: "ZigBeeAlliance09".</summary>
    public static ReadOnlySpan<byte> WellKnownLinkKey => "ZigBeeAlliance09"u8;

    // With the check sum: 18 is the usual one.
    private static readonly int[] InstallCodeSizes = [18, 8, 10, 14];

    /// <summary>CRC-16/X-25, at the end of install codes.</summary>
    public static ushort Crc16X25(ReadOnlySpan<byte> data) => (ushort)~Reflected(data, 0xFFFF);

    /// <summary>CRC-16/CCITT-FALSE, in the frames of Silicon Labs sticks.</summary>
    public static ushort Crc16CcittFalse(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++) crc = (ushort)((crc & 0x8000) != 0 ? crc << 1 ^ 0x1021 : crc << 1);
        }
        return crc;
    }

    private static ushort Reflected(ReadOnlySpan<byte> data, ushort start)
    {
        var crc = start;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (ushort)((crc & 1) != 0 ? crc >> 1 ^ 0x8408 : crc >> 1);
        }
        return crc;
    }

    /// <summary>The hash AES-128-MMO (Matyas-Meyer-Oseas).</summary>
    public static byte[] AesMmo(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 0x2000) throw new ArgumentException("Only short data can be hashed.", nameof(data)); // the length has 16 bits
        // Filled up with a one bit, zeros, and the length in bits.
        var padded = new byte[(data.Length + 3 + 15) / 16 * 16];
        data.CopyTo(padded);
        padded[data.Length] = 0x80;
        padded[^2] = (byte)(data.Length * 8 >> 8);
        padded[^1] = (byte)(data.Length * 8);
        var hash = new byte[16];
        using var aes = Aes.Create();
        for (var at = 0; at < padded.Length; at += 16)
        {
            var block = padded.AsSpan(at, 16);
            aes.SetKey(hash);
            aes.EncryptEcb(block, hash, PaddingMode.None);
            for (var i = 0; i < 16; i++) hash[i] ^= block[i];
        }
        return hash;
    }

    /// <summary>The key of an install code: it is checked, and hashed.</summary>
    /// <param name="text">The code as it is printed: hexadecimal digits, with its check sum. Spaces and dashes do not matter.</param>
    public static Result<byte[]> InstallCodeKey(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var hex = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or ':')));
        if (hex.Length % 2 != 0 || !hex.All(char.IsAsciiHexDigit)) return Wrong("An install code has only the digits 0 to 9 and A to F.");
        var code = Convert.FromHexString(hex);
        if (!InstallCodeSizes.Contains(code.Length)) return Wrong($"An install code has 36 digits (some old ones 16, 20 or 28), this one has {hex.Length}.");
        var crc = Crc16X25(code.AsSpan(..^2));
        if (code[^2] != (byte)crc || code[^1] != (byte)(crc >> 8)) return Wrong("The install code has a typing error: its check sum is wrong.");
        return AesMmo(code);

        static Error Wrong(string why) => Error.Validation(ZigbeeErrors.InstallCodeInvalid, why);
    }
}
