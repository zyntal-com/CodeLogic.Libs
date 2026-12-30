using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave;

/// <summary>
/// Stable <see cref="Error.Code"/> values for every failure CL.DeviceProtocols reports.
/// Each code always comes with the same <see cref="Error"/> kind, listed on the constant.
/// </summary>
public static class ZWaveErrors
{
    /// <summary>A Serial API frame is shorter than its length byte says. Kind: <see cref="ValidationError"/>.</summary>
    public const string FrameTruncated = "deviceprotocols.zwave.frame_truncated";

    /// <summary>A Serial API frame does not start with SOF or has a wrong checksum. Kind: <see cref="ValidationError"/>.</summary>
    public const string FrameInvalid = "deviceprotocols.zwave.frame_invalid";

    /// <summary>A payload does not fit into one Serial API frame (at most 252 bytes). Kind: <see cref="ValidationError"/>.</summary>
    public const string PayloadTooLong = "deviceprotocols.zwave.payload_too_long";

    /// <summary>The controller did not ACK a frame after every retry. Kind: <see cref="TimeoutError"/>.</summary>
    public const string AckTimeout = "deviceprotocols.zwave.ack_timeout";

    /// <summary>The controller answered a frame with NAK after every retry. Kind: <see cref="UnavailableError"/>.</summary>
    public const string Nak = "deviceprotocols.zwave.nak";

    /// <summary>The controller answered a frame with CAN (collision) after every retry. Kind: <see cref="UnavailableError"/>.</summary>
    public const string Can = "deviceprotocols.zwave.can";

    /// <summary>The controller did not send the expected response in time. Kind: <see cref="TimeoutError"/>.</summary>
    public const string ResponseTimeout = "deviceprotocols.zwave.response_timeout";

    /// <summary>The controller did not send the expected callback in time. Kind: <see cref="TimeoutError"/>.</summary>
    public const string CallbackTimeout = "deviceprotocols.zwave.callback_timeout";

    /// <summary>An S2 frame could not be authenticated or decrypted. Kind: <see cref="ValidationError"/>.</summary>
    public const string DecryptFailed = "deviceprotocols.zwave.decrypt_failed";
    /// <summary>A node did not send a nonce.</summary>
    public const string NoNonce = "deviceprotocols.zwave.no_nonce";
    /// <summary>A supervised command failed on the node.</summary>
    public const string SupervisionFailed = "deviceprotocols.zwave.supervision_failed";
    /// <summary>The node does not support the supervised command.</summary>
    public const string SupervisionNoSupport = "deviceprotocols.zwave.supervision_no_support";

    /// <summary>An S2 frame repeats a sequence number already seen from that node. Kind: <see cref="ConflictError"/>.</summary>
    public const string DuplicateFrame = "deviceprotocols.zwave.duplicate_frame";

    /// <summary>A DSK or PIN string is not in the form <c>12345-12345-…</c> (8 groups of 5 digits, each at most 65535). Kind: <see cref="ValidationError"/>.</summary>
    public const string DskInvalid = "deviceprotocols.zwave.dsk_invalid";

    /// <summary>A string is not a valid Z-Wave S2/SmartStart QR code (format, checksum or required fields). Kind: <see cref="ValidationError"/>.</summary>
    public const string QrCodeInvalid = "deviceprotocols.zwave.qr_code_invalid";

    /// <summary>A node could not update its neighbor list. Kind: <see cref="ConflictError"/>.</summary>
    public const string NeighborUpdateFailed = "deviceprotocols.zwave.neighbor_update_failed";

    /// <summary>A route could not be assigned, deleted or set (the node did not acknowledge, or the controller refused). Kind: <see cref="ConflictError"/>.</summary>
    public const string RouteFailed = "deviceprotocols.zwave.route_failed";

    /// <summary>Rebuilding a node's routes failed. Kind: <see cref="ConflictError"/>.</summary>
    public const string RebuildRoutesFailed = "deviceprotocols.zwave.rebuild_routes_failed";

    /// <summary>A controller did not take (or give up) the SUC/SIS role. Kind: <see cref="ConflictError"/>.</summary>
    public const string SetSucFailed = "deviceprotocols.zwave.set_suc_failed";

    /// <summary>Joining another network (learn mode) is not permitted, failed or is not running. Kind: <see cref="ConflictError"/>.</summary>
    public const string JoinNetworkFailed = "deviceprotocols.zwave.join_network_failed";

    /// <summary>Leaving the network (learn mode) is not permitted, failed or is not running. Kind: <see cref="ConflictError"/>.</summary>
    public const string LeaveNetworkFailed = "deviceprotocols.zwave.leave_network_failed";

    /// <summary>A firmware file is not in a supported format or is damaged (also: encrypted formats, which are not supported). Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareFileInvalid = "deviceprotocols.zwave.firmware_file_invalid";

    /// <summary>The node refused to start the firmware update, or did not answer. Kind: <see cref="ConflictError"/> or <see cref="TimeoutError"/>.</summary>
    public const string FirmwareUpdateFailedToStart = "deviceprotocols.zwave.firmware_update_failed_to_start";

    /// <summary>The firmware (target) of the node is not upgradable. Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareNotUpgradable = "deviceprotocols.zwave.firmware_not_upgradable";

    /// <summary>The node has no such firmware target. Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareTargetNotFound = "deviceprotocols.zwave.firmware_target_not_found";

    /// <summary>A firmware update could not be aborted (already transferred, or the node did not confirm). Kind: <see cref="ConflictError"/>.</summary>
    public const string FirmwareUpdateAbortFailed = "deviceprotocols.zwave.firmware_update_abort_failed";

    /// <summary>The controller reported that an NVM open, read, write or close failed. Kind: <see cref="ConflictError"/>.</summary>
    public const string NvmFailed = "deviceprotocols.zwave.nvm_failed";

    /// <summary>NVM data to restore does not match the controller's NVM size. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmSizeMismatch = "deviceprotocols.zwave.nvm_size_mismatch";

    /// <summary>NVM data is not a Z-Wave controller NVM, or is damaged. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmInvalid = "deviceprotocols.zwave.nvm_invalid";

    /// <summary>NVM data has a version that cannot be read or converted, or the NVM cannot hold the value. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmNotSupported = "deviceprotocols.zwave.nvm_not_supported";

    /// <summary>A file or value is not in the NVM. Kind: <see cref="NotFoundError"/>.</summary>
    public const string NvmObjectNotFound = "deviceprotocols.zwave.nvm_object_not_found";

    /// <summary>The NVM has no room for the files to write. Kind: <see cref="ConflictError"/>.</summary>
    public const string NvmNoSpace = "deviceprotocols.zwave.nvm_no_space";

    /// <summary>An NVM model or its JSON has values that cannot be written to an NVM. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmModelInvalid = "deviceprotocols.zwave.nvm_model_invalid";

    /// <summary>A controller firmware update (OTW) failed, e.g. the written image has an invalid CRC. Kind: <see cref="ConflictError"/>.</summary>
    public const string OtwFailed = "deviceprotocols.zwave.otw_failed";

    /// <summary>The controller did not come back after a soft reset. Kind: <see cref="UnavailableError"/>.</summary>
    public const string ControllerRestartFailed = "deviceprotocols.zwave.controller_restart_failed";

    /// <summary>The module does not talk Serial API now: it is in its bootloader, or runs an end device firmware. Kind: <see cref="ConflictError"/>.</summary>
    public const string WrongMode = "deviceprotocols.zwave.wrong_mode";

    /// <summary>The controller stays in its bootloader because it has no working firmware. Kind: <see cref="UnavailableError"/>.</summary>
    public const string StuckInBootloader = "deviceprotocols.zwave.stuck_in_bootloader";

    /// <summary>The controller did not show its bootloader menu. Kind: <see cref="TimeoutError"/>.</summary>
    public const string BootloaderTimeout = "deviceprotocols.zwave.bootloader_timeout";
}
