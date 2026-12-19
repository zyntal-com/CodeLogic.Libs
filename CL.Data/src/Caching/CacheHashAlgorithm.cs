using System.Buffers.Binary;
using System.Security.Cryptography;
using CL.Common.Hashing;

namespace CL.Data.Caching;

/// <summary>Source of result-cache key bytes.</summary>
public enum CacheKeyStrategy
{
    /// <summary>Rendered SQL and bound parameter values.</summary>
    Command,
    /// <summary>Process-local plan identity and evaluated scalar arguments for eligible compiled queries.</summary>
    CompiledArguments
}

/// <summary>Final digest of the binary query-result cache key.</summary>
public enum CacheHashAlgorithm
{
    /// <summary>Portable 128-bit xxHash (default).</summary>
    XxHash128,
    /// <summary>64-bit XXH3 with encoded-key equality verification.</summary>
    XxHash3_64,
    /// <summary>Full 256-bit SHA digest.</summary>
    Sha256,
    /// <summary>Experimental default-seed MeowHash 0.5/calico for x64 AES-NI.</summary>
    MeowHash128
}

/// <summary>Cache digest availability on the running CPU.</summary>
public static class CacheHashAlgorithms
{
    /// <summary>Whether this process can execute the requested algorithm.</summary>
    public static bool IsSupported(CacheHashAlgorithm algorithm) => algorithm switch
    {
        CacheHashAlgorithm.XxHash128 or CacheHashAlgorithm.XxHash3_64 or CacheHashAlgorithm.Sha256 => true,
        CacheHashAlgorithm.MeowHash128 => MeowHash.IsSupported,
        _ => false
    };
}

internal readonly record struct ResultCacheKey(UInt128 Digest, UInt128 Upper = default,
    CacheHashAlgorithm Algorithm = default, ReadOnlyMemory<byte> Verification = default, CacheKeyStrategy Strategy = default)
{
    internal int VerificationLength => Verification.Length;
    public static implicit operator ResultCacheKey(UInt128 digest) => new(digest);
    public static implicit operator ResultCacheKey(int digest) => new((UInt128)digest);

    public bool Equals(ResultCacheKey other) => Digest == other.Digest && Upper == other.Upper &&
        Algorithm == other.Algorithm && Strategy == other.Strategy && Verification.Span.SequenceEqual(other.Verification.Span);

    public override int GetHashCode() => Digest.GetHashCode();

    // A seed of this process's own: the fast hashes are not collision resistant, and a key is built from values a
    // caller controls. Without knowing the seed nobody can craft two reads that share a digest. Keys never leave the
    // process (invalidation travels as tags), so every process may have its own.
    private static readonly long Seed = BinaryPrimitives.ReadInt64LittleEndian(RandomNumberGenerator.GetBytes(8));

    internal static ResultCacheKey Create(CacheHashAlgorithm algorithm, ReadOnlySpan<byte> bytes)
    {
        switch (algorithm)
        {
            case CacheHashAlgorithm.XxHash128:
                return new(FastHash.XxHash128(bytes, Seed));
            case CacheHashAlgorithm.XxHash3_64:
                return new(FastHash.XxHash3(bytes, Seed), Algorithm: algorithm, Verification: bytes.ToArray());
            case CacheHashAlgorithm.Sha256:
                Span<byte> digest = stackalloc byte[32];
                SHA256.HashData(bytes, digest);
                return new(BinaryPrimitives.ReadUInt128BigEndian(digest), BinaryPrimitives.ReadUInt128BigEndian(digest[16..]), algorithm);
            case CacheHashAlgorithm.MeowHash128 when MeowHash.IsSupported:
                return new(MeowHash.Hash(bytes), Algorithm: algorithm);
            default:
                throw new ArgumentOutOfRangeException(nameof(algorithm));
        }
    }
}
