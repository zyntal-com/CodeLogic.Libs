namespace CL.Domotics.Protocols.Zigbee.Zcl;

/// <summary>The types of values in the Zigbee Cluster Library, with the numbers that they have on the wire. Those from 1000 on are not types of it, but forms that single commands use.</summary>
/// <remarks>Ported from zigbee-herdsman <c>zspec/zcl/definition/enums.ts</c>.</remarks>
public enum ZclType : ushort
{
#pragma warning disable CS1591 // the names say it
    None = 0x00,
    Data8 = 0x08, Data16 = 0x09, Data24 = 0x0A, Data32 = 0x0B, Data40 = 0x0C, Data48 = 0x0D, Data56 = 0x0E, Data64 = 0x0F,
    Boolean = 0x10,
    Bitmap8 = 0x18, Bitmap16 = 0x19, Bitmap24 = 0x1A, Bitmap32 = 0x1B, Bitmap40 = 0x1C, Bitmap48 = 0x1D, Bitmap56 = 0x1E, Bitmap64 = 0x1F,
    UInt8 = 0x20, UInt16 = 0x21, UInt24 = 0x22, UInt32 = 0x23, UInt40 = 0x24, UInt48 = 0x25, UInt56 = 0x26, UInt64 = 0x27,
    Int8 = 0x28, Int16 = 0x29, Int24 = 0x2A, Int32 = 0x2B, Int40 = 0x2C, Int48 = 0x2D, Int56 = 0x2E, Int64 = 0x2F,
    Enum8 = 0x30, Enum16 = 0x31,
    Half = 0x38, Single = 0x39, Double = 0x3A,
    OctetString = 0x41, String = 0x42, LongOctetString = 0x43, LongString = 0x44,
    Array = 0x48, Struct = 0x4C, Set = 0x50, Bag = 0x51,
    TimeOfDay = 0xE0, Date = 0xE1, Utc = 0xE2,
    ClusterId = 0xE8, AttributeId = 0xE9, BacnetOid = 0xEA,
    IeeeAddress = 0xF0, SecurityKey = 0xF1,
    Unknown = 0xFF,

    UInt8List = 1001, UInt16List = 1002, UInt24List = 1003, UInt32List = 1004,
    ZoneInfoList = 1005, ExtensionFields = 1006, ThermostatTransitions = 1007, Rest = 1008, GreenPowerFrame = 1009, StructuredSelector = 1010,
    TuyaDatapoints = 1011, MiboxerZones = 1012, UInt24BigEndian = 1013, XiaomiStruct = 1014,
#pragma warning restore CS1591
}

/// <summary>What is known about the types.</summary>
public static class ZclTypes
{
    /// <summary>How many bytes a number of this type has, or 0 when it is no number.</summary>
    public static int SizeOf(ZclType type) => type switch
    {
        ZclType.Boolean or ZclType.Enum8 => 1,
        ZclType.Enum16 or ZclType.ClusterId or ZclType.AttributeId => 2,
        ZclType.Utc or ZclType.BacnetOid => 4,
        >= ZclType.Data8 and <= ZclType.Data64 => type - ZclType.Data8 + 1,
        >= ZclType.Bitmap8 and <= ZclType.Bitmap64 => type - ZclType.Bitmap8 + 1,
        >= ZclType.UInt8 and <= ZclType.UInt64 => type - ZclType.UInt8 + 1,
        >= ZclType.Int8 and <= ZclType.Int64 => type - ZclType.Int8 + 1,
        _ => 0,
    };

    /// <summary>Whether the numbers have a sign.</summary>
    public static bool IsSigned(ZclType type) => type is >= ZclType.Int8 and <= ZclType.Int64;

    /// <summary>Whether it is a floating point number.</summary>
    public static bool IsFloat(ZclType type) => type is ZclType.Half or ZclType.Single or ZclType.Double;

    /// <summary>Whether its values are amounts: only those can be reported when they changed by some step.</summary>
    public static bool IsAnalog(ZclType type) => type is (>= ZclType.UInt8 and <= ZclType.UInt56) or (>= ZclType.Int8 and <= ZclType.Int56) or ZclType.Half or ZclType.Single or ZclType.Double
        or ZclType.TimeOfDay or ZclType.Date or ZclType.Utc;

    /// <summary>The numbers that fit, without the one that means "no value"; null when it does not take whole numbers of up to four bytes.</summary>
    public static (long Min, long Max)? RangeOf(ZclType type) => SizeOf(type) is not (>= 1 and <= 4 and var size) ? null
        : type == ZclType.Boolean ? (0, 1)
        : IsSigned(type) ? (-(1L << 8 * size - 1) + 1, (1L << 8 * size - 1) - 1)
        : (0, (1L << 8 * size) - 1);
}
