using System.Security.Cryptography;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>AES-128-CCM with the parameters of Security S2: 13-byte nonce, 8-byte authentication tag.</summary>
public static class S2Ccm
{
    /// <summary>Length of the S2 nonce (SPAN or MPAN).</summary>
    public const int NonceSize = 13;

    /// <summary>Length of the S2 authentication tag.</summary>
    public const int TagSize = 8;

    /// <summary>Whether the platform offers AES-CCM. S2 cannot work without it.</summary>
    public static bool IsSupported => AesCcm.IsSupported;

    /// <summary>Encrypts <paramref name="plaintext"/> and returns ciphertext followed by the 8-byte tag.</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> additionalData)
    {
        var ret = new byte[plaintext.Length + TagSize];
        using var ccm = new AesCcm(key);
        ccm.Encrypt(nonce, plaintext, ret.AsSpan(0, plaintext.Length), ret.AsSpan(plaintext.Length), additionalData);
        return ret;
    }

    /// <summary>
    /// Decrypts and authenticates. Returns false when the tag does not match (wrong key, wrong nonce or a changed
    /// frame); then <paramref name="plaintext"/> is null.
    /// </summary>
    public static bool TryDecrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag,
        ReadOnlySpan<byte> additionalData, out byte[]? plaintext)
    {
        var ret = new byte[ciphertext.Length];
        try
        {
            using var ccm = new AesCcm(key);
            ccm.Decrypt(nonce, ciphertext, tag, ret, additionalData);
            plaintext = ret;
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            plaintext = null;
            return false;
        }
    }
}
