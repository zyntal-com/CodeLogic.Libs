namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>
/// AES-128 CTR_DRBG without derivation function (NIST SP 800-90A, 10.2.1), the subset Security S2 uses: no
/// reseed counter, no additional input. It generates the singlecast nonces (SPAN) and the entropy inputs.
/// </summary>
/// <remarks>Ported from zwave-js <c>CtrDRBG</c>. Not thread-safe.</remarks>
public sealed class CtrDrbg
{
    /// <summary>Length of the entropy input and of the update data: key length + block length.</summary>
    public const int SeedLength = 32;

    private readonly byte[] _key = new byte[16];
    private readonly byte[] _v = new byte[16];

    /// <summary>Instantiates the generator from 32 bytes of entropy, XORed with an optional personalization string.</summary>
    public CtrDrbg(ReadOnlySpan<byte> entropy, ReadOnlySpan<byte> personalization = default)
    {
        if (entropy.Length != SeedLength) throw new ArgumentException($"The entropy must be {SeedLength} bytes.", nameof(entropy));
        if (personalization.Length > SeedLength) throw new ArgumentException("The personalization string is too long.", nameof(personalization));
        Span<byte> seed = stackalloc byte[SeedLength];
        entropy.CopyTo(seed);
        for (var i = 0; i < personalization.Length; i++) seed[i] ^= personalization[i];
        Update(seed);
    }

    /// <summary>Generates <paramref name="destination"/>.Length random bytes and updates the state.</summary>
    public void Generate(Span<byte> destination)
    {
        Span<byte> block = stackalloc byte[16];
        for (var offset = 0; offset < destination.Length; offset += 16)
        {
            AesBlock.Increment(_v);
            AesBlock.Encrypt(_key, _v, block);
            block[..Math.Min(16, destination.Length - offset)].CopyTo(destination[offset..]);
        }
        Update(default);
    }

    /// <summary>Generates <paramref name="length"/> random bytes.</summary>
    public byte[] Generate(int length)
    {
        var ret = new byte[length];
        Generate(ret);
        return ret;
    }

    /// <summary>Reseeds with 32 bytes of entropy. S2 never reseeds; the NIST test vectors do.</summary>
    internal void Reseed(ReadOnlySpan<byte> entropy)
    {
        if (entropy.Length != SeedLength) throw new ArgumentException($"The entropy must be {SeedLength} bytes.", nameof(entropy));
        Update(entropy);
    }

    private void Update(ReadOnlySpan<byte> providedData)
    {
        Span<byte> temp = stackalloc byte[SeedLength];
        for (var offset = 0; offset < SeedLength; offset += 16)
        {
            AesBlock.Increment(_v);
            AesBlock.Encrypt(_key, _v, temp.Slice(offset, 16));
        }
        if (!providedData.IsEmpty)
            for (var i = 0; i < SeedLength; i++) temp[i] ^= providedData[i];
        temp[..16].CopyTo(_key);
        temp[16..].CopyTo(_v);
    }
}
