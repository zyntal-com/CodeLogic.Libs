using System.Security.Cryptography;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>Single-block AES-128 encryption (ECB, no padding), the building block of CMAC, CTR_DRBG and MPAN.</summary>
internal static class AesBlock
{
    public const int Size = 16;

    /// <summary>Encrypts one 16-byte block with a 16-byte key.</summary>
    public static void Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> block, Span<byte> destination)
    {
        using var aes = Aes.Create();
        aes.SetKey(key);
        aes.EncryptEcb(block, destination, PaddingMode.None);
    }

    /// <summary>Increments a big-endian counter in place, wrapping at the top.</summary>
    public static void Increment(Span<byte> counter)
    {
        for (var i = counter.Length - 1; i >= 0; i--)
            if (++counter[i] != 0) break;
    }
}
