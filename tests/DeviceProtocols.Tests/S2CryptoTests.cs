using CL.DeviceProtocols.Protocols.ZWave.Security;

namespace DeviceProtocols.Tests;

public class S2CryptoTests
{
    private static byte[] H(string hex) => Convert.FromHexString(hex);

    // NIST SP 800-38B examples (also used by zwave-js operations.test.ts).
    [Theory]
    [InlineData("", "BB1D6929E95937287FA37D129B756746")]
    [InlineData("6BC1BEE22E409F96E93D7E117393172A", "070A16B46B4D4144F79BDD9DD04A287C")]
    [InlineData("6BC1BEE22E409F96E93D7E117393172AAE2D8A57", "7D85449EA6EA19C823A7BF78837DFADE")]
    [InlineData("6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E5130C81C46A35CE411E5FBC1191A0A52EFF69F2445DF4F9B17AD2B417BE66C3710", "51F0BEBF7E3B9D92FC49741779363CFE")]
    public void Cmac_matches_NIST_examples(string message, string expected) =>
        Assert.Equal(H(expected), AesCmac.Compute(H("2B7E151628AED2A6ABF7158809CF4F3C"), H(message)));

    public static IEnumerable<object[]> DrbgVectors()
    {
        // NIST CAVP "AES-128 no df" vectors, the subset zwave-js tests with.
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "ctr_drbg.nist.txt")).Replace("\r", "");
        var section = text.IndexOf("[AES-128 no df]", StringComparison.Ordinal);
        foreach (var block in text[section..].Split("\n\n"))
        {
            if (!block.StartsWith("COUNT = ", StringComparison.Ordinal)) continue;
            var fields = block.Split('\n').Skip(1).Select(l => l.Split(" = ")).Where(p => p.Length == 2)
                .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1].Trim());
            yield return [fields["EntropyInput"], fields["EntropyInputReseed"], fields["ReturnedBits"]];
            if (block.StartsWith("COUNT = 14", StringComparison.Ordinal)) yield break;
        }
    }

    [Theory]
    [MemberData(nameof(DrbgVectors))]
    public void CtrDrbg_matches_NIST_vectors(string entropy, string reseed, string expected)
    {
        var drbg = new CtrDrbg(H(entropy));
        drbg.Reseed(H(reseed));
        var length = expected.Length / 2;
        drbg.Generate(length);
        Assert.Equal(H(expected), drbg.Generate(length));
    }

    [Fact]
    public void X25519_matches_RFC7748()
    {
        Assert.Equal(H("c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552"),
            X25519.ScalarMult(H("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4"),
                H("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c")));

        var alice = H("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        var bob = H("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
        var alicePub = X25519.PublicKeyFromPrivate(alice);
        var bobPub = X25519.PublicKeyFromPrivate(bob);
        Assert.Equal(H("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a"), alicePub);
        Assert.Equal(H("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f"), bobPub);
        var shared = H("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742");
        Assert.Equal(shared, X25519.SharedSecret(alice, bobPub));
        Assert.Equal(shared, X25519.SharedSecret(bob, alicePub));
    }

    [Fact]
    public void X25519_random_key_pairs_agree()
    {
        var (a, aPub) = X25519.GenerateKeyPair();
        var (b, bPub) = X25519.GenerateKeyPair();
        Assert.Equal(X25519.SharedSecret(a, bPub), X25519.SharedSecret(b, aPub));
    }

    // Cross-check vectors from Vectors/gen-s2-vectors.mjs.
    [Fact]
    public void Network_keys_match_reference()
    {
        var keys = S2Kdf.DeriveNetworkKeys(H("0102030405060708090a0b0c0d0e0f10"));
        Assert.Equal(H("ece479ca82cc867c1db471e86eab2248"), keys.KeyCcm);
        Assert.Equal(H("c2509e96b44a80405f3e7628a45eb362"), keys.KeyMpan);
        Assert.Equal(H("8b042ec063812f3753f418c494697eec013d6caa637014ce95f0e786e894dd64"), keys.PersonalizationString);
    }

    [Fact]
    public void Temp_keys_match_reference()
    {
        var prk = S2Kdf.ComputePrk(H("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742"),
            H("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a"),
            H("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f"));
        Assert.Equal(H("c7219805a4bd07bbe45915e8530c5975"), prk);
        var temp = S2Kdf.DeriveTempKeys(prk);
        Assert.Equal(H("7dd067ed9c4fa4e9db2ef5bb0ad9a7b2"), temp.KeyCcm);
        Assert.Equal(H("d62e2993be086f2ad3aba4d45cef3418533fe70df5139984871b5cc2d6d2c6df"), temp.PersonalizationString);
    }

    [Fact]
    public void Span_nonces_match_reference()
    {
        var noncePrk = S2Kdf.ComputeNoncePrk(H("000102030405060708090a0b0c0d0e0f"), H("f0e0d0c0b0a090807060504030201000"));
        Assert.Equal(H("894379429464cb4637eca812d3bfef9e"), noncePrk);
        var mei = S2Kdf.DeriveMei(noncePrk);
        Assert.Equal(H("080db39a47314645a5e7dda64f95843e3bdea3d19eb5a3097e7078dc94b8c696"), mei);
        var keys = S2Kdf.DeriveNetworkKeys(H("0102030405060708090a0b0c0d0e0f10"));
        var drbg = new CtrDrbg(mei, keys.PersonalizationString);
        Assert.Equal(H("c7dee69e336c191f16db584b7a"), drbg.Generate(16)[..13]);
        Assert.Equal(H("ec96c482696de03bc07a0754b6"), drbg.Generate(16)[..13]);
    }

    [Fact]
    public void Ccm_matches_reference_and_rejects_tampering()
    {
        var key = H("ece479ca82cc867c1db471e86eab2248");
        var nonce = H("00112233445566778899aabbcc");
        var aad = H("0102c0ffee00000a");
        var sealedFrame = S2Ccm.Encrypt(key, nonce, H("200100"), aad);
        Assert.Equal(H("12e80ac5e52244ba26ae5e"), sealedFrame);

        Assert.True(S2Ccm.TryDecrypt(key, nonce, sealedFrame.AsSpan(0, 3), sealedFrame.AsSpan(3), aad, out var plain));
        Assert.Equal(H("200100"), plain);
        sealedFrame[0] ^= 1;
        Assert.False(S2Ccm.TryDecrypt(key, nonce, sealedFrame.AsSpan(0, 3), sealedFrame.AsSpan(3), aad, out plain));
        Assert.Null(plain);
    }
}
