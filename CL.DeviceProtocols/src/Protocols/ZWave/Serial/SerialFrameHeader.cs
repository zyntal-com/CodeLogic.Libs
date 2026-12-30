namespace CL.DeviceProtocols.Protocols.ZWave.Serial;

/// <summary>The first byte of every frame on the Z-Wave Serial API (INS12350).</summary>
public enum SerialFrameHeader : byte
{
    /// <summary>Start of a data frame.</summary>
    Sof = 0x01,

    /// <summary>The data frame was received and its checksum is correct.</summary>
    Ack = 0x06,

    /// <summary>The data frame was received with a wrong checksum.</summary>
    Nak = 0x15,

    /// <summary>The data frame was dropped because the receiver was itself sending (collision).</summary>
    Can = 0x18,
}
