namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Transmit options of SendData.</summary>
/// <remarks>Ported from zwave-js <c>core/src/definitions/Transmission.ts</c>.</remarks>
[Flags]
public enum TransmitOptions : byte
{
    /// <summary>No options: no ACK requested.</summary>
    None = 0,
    /// <summary>Ask the destination to acknowledge.</summary>
    Ack = 0x01,
    /// <summary>Transmit at low power.</summary>
    LowPower = 0x02,
    /// <summary>Let the controller route when direct transmission fails.</summary>
    AutoRoute = 0x04,
    /// <summary>Do not route.</summary>
    NoRoute = 0x10,
    /// <summary>Allow explorer frames when routing fails.</summary>
    Explore = 0x20,
    /// <summary>ACK, AutoRoute and Explore: the usual default.</summary>
    Default = Ack | AutoRoute | Explore,
}

/// <summary>Result of a SendData transmission, from its callback.</summary>
public enum TransmitStatus : byte
{
    /// <summary>The destination acknowledged.</summary>
    Ok = 0x00,
    /// <summary>The destination did not acknowledge.</summary>
    NoAck = 0x01,
    /// <summary>The transmission failed, for example because the radio is jammed.</summary>
    Fail = 0x02,
    /// <summary>The network is busy.</summary>
    NotIdle = 0x03,
    /// <summary>No route to the destination.</summary>
    NoRoute = 0x04,
}

/// <summary>How the controller transmitted a frame (Silicon Labs interpretation).</summary>
public enum RoutingScheme : byte
{
    /// <summary>Idle.</summary>
    Idle,
    /// <summary>Direct.</summary>
    Direct,
    /// <summary>Priority route.</summary>
    Priority,
    /// <summary>Last working route.</summary>
    Lwr,
    /// <summary>Next to last working route.</summary>
    Nlwr,
    /// <summary>Auto route.</summary>
    Auto,
    /// <summary>Resort to direct.</summary>
    ResortDirect,
    /// <summary>Explorer frame.</summary>
    Explore,
}

/// <summary>Special RSSI values; anything below 125 is a measurement in dBm.</summary>
public enum RssiError : sbyte
{
    /// <summary>No signal detected.</summary>
    NoSignalDetected = 125,
    /// <summary>Receiver saturated.</summary>
    ReceiverSaturated = 126,
    /// <summary>Not available.</summary>
    NotAvailable = 127,
}
