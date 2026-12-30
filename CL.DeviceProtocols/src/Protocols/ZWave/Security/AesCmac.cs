using System.Security.Cryptography;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>AES-128-CMAC (NIST SP 800-38B, RFC 4493), the MAC and key derivation function of Security S2.</summary>
/// <remarks>Ported from zwave-js <c>computeCMAC</c>.</remarks>
public static class AesCmac
{
    private const byte Rb = 0x87;

    /// <summary>Computes the 16-byte CMAC of <paramref name="message"/> under a 16-byte <paramref name="key"/>.</summary>
    public static byte[] Compute(ReadOnlySpan<byte> key, ReadOnlySpan<byte> message)
    {
        if (key.Length != 16) throw new ArgumentException("The key must be 16 bytes.", nameof(key));

        using var aes = Aes.Create();
        aes.SetKey(key);

        Span<byte> k1 = stackalloc byte[16];
        Span<byte> k2 = stackalloc byte[16];
        Span<byte> l = stackalloc byte[16];
        aes.EncryptEcb(new byte[16], l, PaddingMode.None);
        ShiftLeftXor(l, k1);
        ShiftLeftXor(k1, k2);

        var blocks = Math.Max(1, (message.Length + 15) / 16);
        var lastComplete = message.Length > 0 && message.Length % 16 == 0;

        Span<byte> x = stackalloc byte[16];
        Span<byte> last = stackalloc byte[16];
        for (var i = 0; i < blocks - 1; i++)
        {
            Xor(x, message.Slice(i * 16, 16));
            aes.EncryptEcb(x, x, PaddingMode.None);
        }

        var tail = message[((blocks - 1) * 16)..];
        tail.CopyTo(last);
        if (!lastComplete) last[tail.Length] = 0x80;
        Xor(last, lastComplete ? k1 : k2);
        Xor(x, last);
        var mac = new byte[16];
        aes.EncryptEcb(x, mac, PaddingMode.None);
        return mac;
    }

    // Subkey generation (SP 800-38B 6.1): shift left by one bit, XOR Rb into the last byte when the top bit was set.
    private static void ShiftLeftXor(ReadOnlySpan<byte> input, Span<byte> output)
    {
        for (var i = 0; i < 15; i++) output[i] = (byte)((input[i] << 1) | (input[i + 1] >> 7));
        output[15] = (byte)(input[15] << 1);
        if ((input[0] & 0x80) != 0) output[15] ^= Rb;
    }

    private static void Xor(Span<byte> target, ReadOnlySpan<byte> other)
    {
        for (var i = 0; i < target.Length; i++) target[i] ^= other[i];
    }
}
