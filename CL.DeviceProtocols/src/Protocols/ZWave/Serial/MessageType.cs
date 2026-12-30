namespace CL.DeviceProtocols.Protocols.ZWave.Serial;

/// <summary>The type byte of a Serial API data frame.</summary>
public enum MessageType : byte
{
    /// <summary>A request: a command from the host, or an unsolicited message or callback from the controller.</summary>
    Request = 0x00,

    /// <summary>The controller's immediate response to a host request.</summary>
    Response = 0x01,
}
