using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee;

/// <summary>
/// The error codes of what only Zigbee has. Everything else has the codes of <see cref="DeviceProtocolsErrors"/>, the same for every protocol.
/// </summary>
public static class ZigbeeErrors
{
    /// <summary>A frame is too short, or has values that cannot be. Kind: <see cref="ValidationError"/>.</summary>
    public const string FrameInvalid = "deviceprotocols.zigbee.frame_invalid";

    /// <summary>The stick refused a command. Its status is in the message. Kind: <see cref="ConflictError"/>.</summary>
    public const string AdapterRefused = "deviceprotocols.zigbee.adapter_refused";

    /// <summary>The stick has a firmware that is too old or of another kind. Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareNotSupported = "deviceprotocols.zigbee.firmware_not_supported";

    /// <summary>The stick holds another network than the one that is known here. Nothing was changed. Kind: <see cref="ConflictError"/>.</summary>
    public const string OtherNetwork = "deviceprotocols.zigbee.other_network";

    /// <summary>The device answered with a status other than success. The status is in the message. Kind: <see cref="ConflictError"/>.</summary>
    public const string StatusNotOk = "deviceprotocols.zigbee.status_not_ok";

    /// <summary>An install code has a wrong length or check sum. Kind: <see cref="ValidationError"/>.</summary>
    public const string InstallCodeInvalid = "deviceprotocols.zigbee.install_code_invalid";
}
