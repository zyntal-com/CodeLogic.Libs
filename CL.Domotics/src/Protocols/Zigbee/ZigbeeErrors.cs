using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.Zigbee;

/// <summary>
/// The error codes of what only Zigbee has. Everything else has the codes of <see cref="DomoticsErrors"/>, the same for every protocol.
/// </summary>
public static class ZigbeeErrors
{
    /// <summary>A frame is too short, or has values that cannot be. Kind: <see cref="ValidationError"/>.</summary>
    public const string FrameInvalid = "domotics.zigbee.frame_invalid";

    /// <summary>The stick refused a command. Its status is in the message. Kind: <see cref="ConflictError"/>.</summary>
    public const string AdapterRefused = "domotics.zigbee.adapter_refused";

    /// <summary>The stick has a firmware that is too old or of another kind. Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareNotSupported = "domotics.zigbee.firmware_not_supported";

    /// <summary>The stick holds another network than the one that is known here. Nothing was changed. Kind: <see cref="ConflictError"/>.</summary>
    public const string OtherNetwork = "domotics.zigbee.other_network";

    /// <summary>The device answered with a status other than success. The status is in the message. Kind: <see cref="ConflictError"/>.</summary>
    public const string StatusNotOk = "domotics.zigbee.status_not_ok";

    /// <summary>An install code has a wrong length or check sum. Kind: <see cref="ValidationError"/>.</summary>
    public const string InstallCodeInvalid = "domotics.zigbee.install_code_invalid";
}
