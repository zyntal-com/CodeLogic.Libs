using System.Security.Cryptography;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>
/// X25519 Diffie-Hellman (RFC 7748) for the S2 key exchange. Own implementation so it works the same on every
/// platform; .NET's ECDiffieHellman does not offer Curve25519 everywhere.
/// </summary>
/// <remarks>
/// Field arithmetic follows TweetNaCl (public domain): 16 limbs of 16 bits in <see cref="long"/>s, a fixed
/// Montgomery ladder of 255 steps and constant-time conditional swaps, so the timing does not depend on the key.
/// </remarks>
public static class X25519
{
    /// <summary>Length of private keys, public keys and shared secrets.</summary>
    public const int KeySize = 32;

    private static readonly byte[] BasePoint = [9, .. new byte[31]];
    private static readonly long[] A24 = [0xDB41, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>Creates a random private key and its public key.</summary>
    public static (byte[] PrivateKey, byte[] PublicKey) GenerateKeyPair()
    {
        var priv = RandomNumberGenerator.GetBytes(KeySize);
        return (priv, PublicKeyFromPrivate(priv));
    }

    /// <summary>The public key of a 32-byte private key.</summary>
    public static byte[] PublicKeyFromPrivate(ReadOnlySpan<byte> privateKey) => ScalarMult(privateKey, BasePoint);

    /// <summary>
    /// The shared secret of our private key and the peer's public key. Throws <see cref="ArgumentException"/> for a public key
    /// that gives an all-zero secret, which anyone could predict.
    /// </summary>
    public static byte[] SharedSecret(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> peerPublicKey)
    {
        var secret = ScalarMult(privateKey, peerPublicKey);
        return secret.AsSpan().ContainsAnyExcept((byte)0) ? secret : throw new ArgumentException("The public key is not valid.", nameof(peerPublicKey));
    }

    /// <summary>The X25519 function: scalar (clamped) times the u-coordinate <paramref name="point"/>.</summary>
    public static byte[] ScalarMult(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> point)
    {
        if (scalar.Length != KeySize) throw new ArgumentException("The scalar must be 32 bytes.", nameof(scalar));
        if (point.Length != KeySize) throw new ArgumentException("The point must be 32 bytes.", nameof(point));

        Span<byte> z = stackalloc byte[32];
        scalar.CopyTo(z);
        z[31] = (byte)((z[31] & 127) | 64);
        z[0] &= 248;

        var x = new long[16];
        Unpack(x, point);
        var a = new long[16];
        var b = (long[])x.Clone();
        var c = new long[16];
        var d = new long[16];
        var e = new long[16];
        var f = new long[16];
        var t = new long[31];
        a[0] = d[0] = 1;

        for (var i = 254; i >= 0; i--)
        {
            long r = (z[i >> 3] >> (i & 7)) & 1;
            Swap(a, b, r);
            Swap(c, d, r);
            Add(e, a, c);
            Sub(a, a, c);
            Add(c, b, d);
            Sub(b, b, d);
            Mul(d, e, e, t);
            Mul(f, a, a, t);
            Mul(a, c, a, t);
            Mul(c, b, e, t);
            Add(e, a, c);
            Sub(a, a, c);
            Mul(b, a, a, t);
            Sub(c, d, f);
            Mul(a, c, A24, t);
            Add(a, a, d);
            Mul(c, c, a, t);
            Mul(a, d, f, t);
            Mul(d, b, x, t);
            Mul(b, e, e, t);
            Swap(a, b, r);
            Swap(c, d, r);
        }

        Invert(c, c, t);
        Mul(a, a, c, t);
        var ret = new byte[32];
        Pack(ret, a);
        CryptographicOperations.ZeroMemory(z);
        return ret;
    }

    private static void Carry(long[] o)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] += 1L << 16;
            var c = o[i] >> 16;
            if (i < 15) o[i + 1] += c - 1;
            else o[0] += 38 * (c - 1);
            o[i] -= c << 16;
        }
    }

    private static void Swap(long[] p, long[] q, long bit)
    {
        var mask = ~(bit - 1);
        for (var i = 0; i < 16; i++)
        {
            var t = mask & (p[i] ^ q[i]);
            p[i] ^= t;
            q[i] ^= t;
        }
    }

    private static void Pack(Span<byte> o, long[] n)
    {
        var m = new long[16];
        var t = (long[])n.Clone();
        Carry(t);
        Carry(t);
        Carry(t);
        for (var j = 0; j < 2; j++)
        {
            m[0] = t[0] - 0xFFED;
            for (var i = 1; i < 15; i++)
            {
                m[i] = t[i] - 0xFFFF - ((m[i - 1] >> 16) & 1);
                m[i - 1] &= 0xFFFF;
            }
            m[15] = t[15] - 0x7FFF - ((m[14] >> 16) & 1);
            var b = (m[15] >> 16) & 1;
            m[14] &= 0xFFFF;
            Swap(t, m, 1 - b);
        }
        for (var i = 0; i < 16; i++)
        {
            o[2 * i] = (byte)(t[i] & 0xFF);
            o[2 * i + 1] = (byte)(t[i] >> 8);
        }
    }

    private static void Unpack(long[] o, ReadOnlySpan<byte> n)
    {
        for (var i = 0; i < 16; i++) o[i] = n[2 * i] + ((long)n[2 * i + 1] << 8);
        o[15] &= 0x7FFF;
    }

    private static void Add(long[] o, long[] a, long[] b)
    {
        for (var i = 0; i < 16; i++) o[i] = a[i] + b[i];
    }

    private static void Sub(long[] o, long[] a, long[] b)
    {
        for (var i = 0; i < 16; i++) o[i] = a[i] - b[i];
    }

    // t is scratch space of 31 limbs; o may alias a or b.
    private static void Mul(long[] o, long[] a, long[] b, long[] t)
    {
        Array.Clear(t);
        for (var i = 0; i < 16; i++)
            for (var j = 0; j < 16; j++)
                t[i + j] += a[i] * b[j];
        for (var i = 0; i < 15; i++) t[i] += 38 * t[i + 16];
        Array.Copy(t, o, 16);
        Carry(o);
        Carry(o);
    }

    // o = i^(p-2) by square-and-multiply over the fixed exponent 2^255 - 21.
    private static void Invert(long[] o, long[] input, long[] t)
    {
        var c = (long[])input.Clone();
        for (var a = 253; a >= 0; a--)
        {
            Mul(c, c, c, t);
            if (a != 2 && a != 4) Mul(c, c, input, t);
        }
        Array.Copy(c, o, 16);
    }
}
