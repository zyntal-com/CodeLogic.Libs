namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>Keys derived from a permanent network key: the CCM key, the MPAN key and the nonce personalization string.</summary>
/// <param name="Pnk">The permanent network key.</param>
/// <param name="KeyCcm">AES-CCM key for frames.</param>
/// <param name="KeyMpan">Key that turns the multicast inner state into MPANs.</param>
/// <param name="PersonalizationString">32-byte personalization string for the SPAN CTR_DRBG.</param>
public sealed record S2NetworkKeys(byte[] Pnk, byte[] KeyCcm, byte[] KeyMpan, byte[] PersonalizationString);

/// <summary>Keys derived from the ECDH exchange during S2 bootstrapping, used until the network keys are granted.</summary>
/// <param name="KeyCcm">AES-CCM key for the temporary session.</param>
/// <param name="PersonalizationString">32-byte personalization string for the SPAN CTR_DRBG.</param>
public sealed record S2TempKeys(byte[] KeyCcm, byte[] PersonalizationString);

/// <summary>The CMAC-based key derivation of Security S2 (SDS13783).</summary>
/// <remarks>Ported from zwave-js <c>crypto/operations.ts</c>.</remarks>
public static class S2Kdf
{
    private static readonly byte[] ConstantPrk = Filled(16, 0x33);
    private static readonly byte[] ConstantTe = Filled(15, 0x88);
    private static readonly byte[] ConstantNk = Filled(15, 0x55);
    private static readonly byte[] ConstantNonce = Filled(16, 0x26);
    private static readonly byte[] ConstantEi = Filled(15, 0x88);

    /// <summary>Derives the CCM key, MPAN key and personalization string from a 16-byte permanent network key.</summary>
    public static S2NetworkKeys DeriveNetworkKeys(ReadOnlySpan<byte> pnk)
    {
        if (pnk.Length != 16) throw new ArgumentException("A network key must be 16 bytes.", nameof(pnk));
        var t1 = AesCmac.Compute(pnk, [.. ConstantNk, 0x01]);
        var t2 = AesCmac.Compute(pnk, [.. t1, .. ConstantNk, 0x02]);
        var t3 = AesCmac.Compute(pnk, [.. t2, .. ConstantNk, 0x03]);
        var t4 = AesCmac.Compute(pnk, [.. t3, .. ConstantNk, 0x04]);
        return new S2NetworkKeys(pnk.ToArray(), t1, t4, [.. t2, .. t3]);
    }

    /// <summary>The pseudo-random key of the bootstrapping session: CMAC(0x33…, shared secret | pubKeyA | pubKeyB).</summary>
    public static byte[] ComputePrk(ReadOnlySpan<byte> ecdhSharedSecret, ReadOnlySpan<byte> publicKeyA, ReadOnlySpan<byte> publicKeyB) =>
        AesCmac.Compute(ConstantPrk, [.. ecdhSharedSecret, .. publicKeyA, .. publicKeyB]);

    /// <summary>Derives the temporary CCM key and personalization string from the bootstrapping PRK.</summary>
    public static S2TempKeys DeriveTempKeys(ReadOnlySpan<byte> prk)
    {
        var t1 = AesCmac.Compute(prk, [.. ConstantTe, 0x01]);
        var t2 = AesCmac.Compute(prk, [.. t1, .. ConstantTe, 0x02]);
        var t3 = AesCmac.Compute(prk, [.. t2, .. ConstantTe, 0x03]);
        return new S2TempKeys(t1, [.. t2, .. t3]);
    }

    /// <summary>The nonce PRK: CMAC(0x26…, senderEI | receiverEI).</summary>
    public static byte[] ComputeNoncePrk(ReadOnlySpan<byte> senderEi, ReadOnlySpan<byte> receiverEi) =>
        AesCmac.Compute(ConstantNonce, [.. senderEi, .. receiverEi]);

    /// <summary>The 32-byte mixed entropy input that seeds a SPAN's CTR_DRBG.</summary>
    public static byte[] DeriveMei(ReadOnlySpan<byte> noncePrk)
    {
        var t1 = AesCmac.Compute(noncePrk, [.. ConstantEi, 0x00, .. ConstantEi, 0x01]);
        var t2 = AesCmac.Compute(noncePrk, [.. t1, .. ConstantEi, 0x02]);
        return [.. t1, .. t2];
    }

    private static byte[] Filled(int length, byte value)
    {
        var ret = new byte[length];
        Array.Fill(ret, value);
        return ret;
    }
}
