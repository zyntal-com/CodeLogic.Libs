namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>CRC-16-CCITT (polynomial 0x1021, start 0x1D0F) as used by the CRC-16 Encapsulation and Transport Service CCs.</summary>
public static class Crc16
{
    /// <summary>Computes the checksum, continuing from <paramref name="start"/>.</summary>
    public static ushort Compute(ReadOnlySpan<byte> data, ushort start = 0x1D0F)
    {
        var crc = start;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }
}
