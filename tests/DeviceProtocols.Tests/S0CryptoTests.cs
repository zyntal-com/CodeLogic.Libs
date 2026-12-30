using CL.DeviceProtocols.Protocols.ZWave.Security;

namespace DeviceProtocols.Tests;

/// <summary>S0 primitives against the zwave-js vectors (core/src/crypto/*.test.ts).</summary>
public class S0CryptoTests
{
    private static byte[] H(string hex) => Convert.FromHexString(hex);

    [Fact]
    public void Mac_matches_the_nist_cbc_vector()
    {
        var mac = S0Crypto.ComputeMac(H("6bc1bee22e409f96e93d7e117393172a"), H("2b7e151628aed2a6abf7158809cf4f3c"), H("000102030405060708090a0b0c0d0e0f"));
        Assert.Equal("7649ABAC8119B246", Convert.ToHexString(mac));
    }

    [Fact]
    public void Mac_matches_real_zwave_traffic()
    {
        var mac = S0Crypto.ComputeMac(H("ddd360c382a437514392826cbba0b3128114010cf3fb762d6e82126681c18597"), H("c5fe1ca17d36c992731a0c0c468c1ef9"));
        Assert.Equal("2BC20A8AA9BBB371", Convert.ToHexString(mac));
    }

    [Fact]
    public void Ofb_matches_the_nist_vectors()
    {
        var key = H("2b7e151628aed2a6abf7158809cf4f3c");
        var iv = H("000102030405060708090a0b0c0d0e0f");
        Assert.Equal("3B3FD92EB72DAD20333449F8E83CFB4A", Convert.ToHexString(S0Crypto.Ofb(key, iv, H("6bc1bee22e409f96e93d7e117393172a"))));
        Assert.Equal("3B3FD92EB72DAD20333449F8E83CFB4A7789508D16918F03F53C52DAC54ED8259740051E9C5FECF64344F7A82260EDCC304C6528F659C77866A510D9C1D6AE5E",
            Convert.ToHexString(S0Crypto.Ofb(key, iv, H("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710"))));
    }
}
