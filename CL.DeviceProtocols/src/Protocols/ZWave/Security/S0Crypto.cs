using System.Security.Cryptography;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>Security S0 primitives: key derivation, AES-OFB and the CBC-MAC.</summary>
/// <remarks>Ported from zwave-js core/src/crypto (computeMAC, encryptAES128OFB) and core/src/security/Manager.ts.</remarks>
public static class S0Crypto
{
    /// <summary>The authentication key: AES-ECB(network key, 16 × 0x55).</summary>
    public static byte[] DeriveAuthKey(ReadOnlySpan<byte> networkKey) => EncryptConstant(networkKey, 0x55);

    /// <summary>The encryption key: AES-ECB(network key, 16 × 0xAA).</summary>
    public static byte[] DeriveEncryptionKey(ReadOnlySpan<byte> networkKey) => EncryptConstant(networkKey, 0xAA);

    private static byte[] EncryptConstant(ReadOnlySpan<byte> key, byte fill)
    {
        Span<byte> block = stackalloc byte[16];
        block.Fill(fill);
        var output = new byte[16];
        AesBlock.Encrypt(key, block, output);
        return output;
    }

    /// <summary>AES-128-OFB; encryption and decryption are the same operation.</summary>
    public static byte[] Ofb(ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv, ReadOnlySpan<byte> input)
    {
        var output = new byte[input.Length];
        Span<byte> stream = stackalloc byte[16];
        iv[..16].CopyTo(stream);
        for (var offset = 0; offset < input.Length; offset += 16)
        {
            AesBlock.Encrypt(key, stream, stream);
            var n = Math.Min(16, input.Length - offset);
            for (var i = 0; i < n; i++) output[offset + i] = (byte)(input[offset + i] ^ stream[i]);
        }
        return output;
    }

    /// <summary>The S0 MAC: first 8 bytes of the last AES-CBC block over the zero-padded data.</summary>
    public static byte[] ComputeMac(ReadOnlySpan<byte> authData, ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv = default)
    {
        using var aes = Aes.Create();
        aes.Key = key.ToArray();
        var padded = new byte[(authData.Length + 15) / 16 * 16];
        authData.CopyTo(padded);
        Span<byte> zeroIv = stackalloc byte[16];
        var cipher = aes.EncryptCbc(padded, iv.IsEmpty ? zeroIv : iv, PaddingMode.None);
        return cipher.AsSpan(cipher.Length - 16, 8).ToArray();
    }
}
