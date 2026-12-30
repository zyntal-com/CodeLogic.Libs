namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Security classes a node can be granted. Values follow zwave-js <c>SecurityClass</c>.</summary>
public enum SecurityClass : sbyte
{
    /// <summary>Temporary key during S2 bootstrapping.</summary>
    Temporary = -2,
    /// <summary>No security.</summary>
    None = -1,
    /// <summary>S2 Unauthenticated.</summary>
    S2Unauthenticated = 0,
    /// <summary>S2 Authenticated.</summary>
    S2Authenticated = 1,
    /// <summary>S2 Access Control.</summary>
    S2AccessControl = 2,
    /// <summary>S0 (legacy).</summary>
    S0Legacy = 7,
}

/// <summary>Helpers for <see cref="SecurityClass"/>.</summary>
public static class SecurityClasses
{
    /// <summary>The classes from highest to lowest, as zwave-js <c>securityClassOrder</c>.</summary>
    public static IReadOnlyList<SecurityClass> Order { get; } =
        [SecurityClass.S2AccessControl, SecurityClass.S2Authenticated, SecurityClass.S2Unauthenticated, SecurityClass.S0Legacy];

    /// <summary>Whether the class is one of the S2 classes.</summary>
    public static bool IsS2(this SecurityClass c) => c is SecurityClass.S2Unauthenticated or SecurityClass.S2Authenticated or SecurityClass.S2AccessControl;

    /// <summary>The bit of the class in a KEX granted-keys byte.</summary>
    public static byte KeyBit(this SecurityClass c) => c switch
    {
        SecurityClass.S2Unauthenticated => 0x01,
        SecurityClass.S2Authenticated => 0x02,
        SecurityClass.S2AccessControl => 0x04,
        SecurityClass.S0Legacy => 0x80,
        _ => 0,
    };

    /// <summary>Decodes a KEX keys byte.</summary>
    public static IReadOnlyList<SecurityClass> FromKeyBits(byte bits) =>
        [.. Order.Where(c => (bits & c.KeyBit()) != 0).Reverse()];

    /// <summary>Encodes classes as a KEX keys byte.</summary>
    public static byte ToKeyBits(IEnumerable<SecurityClass> classes) => (byte)classes.Aggregate(0, (a, c) => a | c.KeyBit());
}

/// <summary>Which encapsulations a received command came in, or an outgoing command should use.</summary>
[Flags]
public enum EncapsulationFlags : byte
{
    /// <summary>None.</summary>
    None = 0,
    /// <summary>Supervision.</summary>
    Supervision = 1,
    /// <summary>Security (S0 or S2).</summary>
    Security = 2,
    /// <summary>CRC-16.</summary>
    Crc16 = 4,
}
