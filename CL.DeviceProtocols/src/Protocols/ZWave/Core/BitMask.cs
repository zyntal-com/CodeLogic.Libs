namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Z-Wave bitmasks: bit 0 of byte 0 stands for <c>startValue</c>, bit 1 for <c>startValue + 1</c>, and so on.</summary>
/// <remarks>Ported from zwave-js <c>parseBitMask</c> / <c>encodeBitMask</c> (<c>core/src/values/Primitive.ts</c>).</remarks>
public static class BitMask
{
    /// <summary>The values whose bits are set.</summary>
    public static List<int> Parse(ReadOnlySpan<byte> mask, int startValue = 1)
    {
        List<int> ret = [];
        for (var i = 0; i < mask.Length * 8; i++)
            if ((mask[i >> 3] & (1 << (i & 7))) != 0) ret.Add(startValue + i);
        return ret;
    }

    /// <summary>Encodes values into a mask big enough for <paramref name="maxValue"/>.</summary>
    public static byte[] Encode(IEnumerable<int> values, int maxValue, int startValue = 1)
    {
        var ret = new byte[(maxValue - startValue + 8) / 8];
        foreach (var v in values)
        {
            var bit = v - startValue;
            if (bit < 0 || bit > maxValue - startValue) continue;
            ret[bit >> 3] |= (byte)(1 << (bit & 7));
        }
        return ret;
    }
}
