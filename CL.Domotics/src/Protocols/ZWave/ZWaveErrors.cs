using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave;

/// <summary>
/// Stable <see cref="Error.Code"/> values for every failure CL.Domotics reports.
/// Each code always comes with the same <see cref="Error"/> kind, listed on the constant.
/// </summary>
public static class ZWaveErrors
{
    /// <summary>A Serial API frame is shorter than its length byte says. Kind: <see cref="ValidationError"/>.</summary>
    public const string FrameTruncated = "zwave.frame_truncated";

    /// <summary>A Serial API frame does not start with SOF or has a wrong checksum. Kind: <see cref="ValidationError"/>.</summary>
    public const string FrameInvalid = "zwave.frame_invalid";

    /// <summary>A payload does not fit into one Serial API frame (at most 252 bytes). Kind: <see cref="ValidationError"/>.</summary>
    public const string PayloadTooLong = "zwave.payload_too_long";

    /// <summary>A response, callback or command payload is shorter or otherwise different than its format requires. Kind: <see cref="ValidationError"/>.</summary>
    public const string PayloadInvalid = "zwave.payload_invalid";

    /// <summary>The controller does not support the Serial API function. Kind: <see cref="ValidationError"/>.</summary>
    public const string NotSupported = "zwave.not_supported";

    /// <summary>The serial port is not open. Kind: <see cref="UnavailableError"/>.</summary>
    public const string NotConnected = "zwave.not_connected";

    /// <summary>The serial port could not be opened. Kind: <see cref="UnavailableError"/>.</summary>
    public const string OpenFailed = "zwave.open_failed";

    /// <summary>The controller did not ACK a frame after every retry. Kind: <see cref="TimeoutError"/>.</summary>
    public const string AckTimeout = "zwave.ack_timeout";

    /// <summary>The controller answered a frame with NAK after every retry. Kind: <see cref="UnavailableError"/>.</summary>
    public const string Nak = "zwave.nak";

    /// <summary>The controller answered a frame with CAN (collision) after every retry. Kind: <see cref="UnavailableError"/>.</summary>
    public const string Can = "zwave.can";

    /// <summary>The controller did not send the expected response in time. Kind: <see cref="TimeoutError"/>.</summary>
    public const string ResponseTimeout = "zwave.response_timeout";

    /// <summary>The controller did not send the expected callback in time. Kind: <see cref="TimeoutError"/>.</summary>
    public const string CallbackTimeout = "zwave.callback_timeout";

    /// <summary>The controller's response reported a failure. Kind: <see cref="ConflictError"/>.</summary>
    public const string ResponseFailed = "zwave.response_failed";

    /// <summary>The controller's callback reported a failure (for SendData: the node did not ACK). Kind: <see cref="UnavailableError"/>.</summary>
    public const string CallbackFailed = "zwave.callback_failed";

    /// <summary>The operation was cancelled. Kind: <see cref="UnavailableError"/>.</summary>
    public const string Cancelled = "zwave.cancelled";

    /// <summary>Security S2 is not set up for the node or security class (no keys, no SPAN). Kind: <see cref="UnavailableError"/>.</summary>
    public const string SecurityNotInitialized = "zwave.security_not_initialized";

    /// <summary>An S2 frame could not be authenticated or decrypted. Kind: <see cref="ValidationError"/>.</summary>
    public const string DecryptFailed = "zwave.decrypt_failed";
    /// <summary>A node did not answer in time.</summary>
    public const string NodeTimeout = "zwave.node_timeout";
    /// <summary>The network cache is missing parts, corrupt or from another network.</summary>
    public const string CacheInvalid = "zwave.cache_invalid";

    /// <summary>The code of a device failed.</summary>
    public const string DeviceFailed = "zwave.device_failed";

    /// <summary>There is no device with that name or number.</summary>
    public const string DeviceNotFound = "zwave.device_not_found";

    /// <summary>There is no object of the home with that name or number, or several.</summary>
    public const string ObjectNotFound = "zwave.object_not_found";

    /// <summary>An object of the home cannot be like that, or could not be saved.</summary>
    public const string ObjectInvalid = "zwave.object_invalid";

    /// <summary>The names of the devices could not be saved, or are not valid.</summary>
    public const string NamesInvalid = "zwave.names_invalid";

    /// <summary>The file with the devices could not be written.</summary>
    public const string DevicesFileFailed = "zwave.devices_file_failed";
    /// <summary>The key file cannot be read, written or has an invalid key.</summary>
    public const string KeysInvalid = "zwave.keys_invalid";
    /// <summary>A node did not send a nonce.</summary>
    public const string NoNonce = "zwave.no_nonce";
    /// <summary>A supervised command failed on the node.</summary>
    public const string SupervisionFailed = "zwave.supervision_failed";
    /// <summary>The node does not support the supervised command.</summary>
    public const string SupervisionNoSupport = "zwave.supervision_no_support";

    /// <summary>An S2 frame repeats a sequence number already seen from that node. Kind: <see cref="ConflictError"/>.</summary>
    public const string DuplicateFrame = "zwave.duplicate_frame";

    /// <summary>A DSK or PIN string is not in the form <c>12345-12345-…</c> (8 groups of 5 digits, each at most 65535). Kind: <see cref="ValidationError"/>.</summary>
    public const string DskInvalid = "zwave.dsk_invalid";

    /// <summary>A string is not a valid Z-Wave S2/SmartStart QR code (format, checksum or required fields). Kind: <see cref="ValidationError"/>.</summary>
    public const string QrCodeInvalid = "zwave.qr_code_invalid";

    /// <summary>Inclusion failed or timed out. Kind: <see cref="ConflictError"/> or <see cref="TimeoutError"/>.</summary>
    public const string InclusionFailed = "zwave.inclusion_failed";

    /// <summary>Exclusion failed or timed out. Kind: <see cref="ConflictError"/> or <see cref="TimeoutError"/>.</summary>
    public const string ExclusionFailed = "zwave.exclusion_failed";

    /// <summary>Another inclusion, exclusion or network operation is running. Kind: <see cref="ConflictError"/>.</summary>
    public const string NetworkBusy = "zwave.network_busy";

    /// <summary>The controller did not remove the failed node. Kind: <see cref="ConflictError"/>.</summary>
    public const string RemoveFailedNodeFailed = "zwave.remove_failed_node_failed";

    /// <summary>No controller with that name is configured and enabled. Kind: <see cref="NotFoundError"/>.</summary>
    public const string ControllerNotFound = "zwave.controller_not_found";

    /// <summary>An argument is not valid for the operation (the controller's own node ID, a Long Range node for routing). Kind: <see cref="ValidationError"/>.</summary>
    public const string ArgumentInvalid = "zwave.argument_invalid";

    /// <summary>A node could not update its neighbor list. Kind: <see cref="ConflictError"/>.</summary>
    public const string NeighborUpdateFailed = "zwave.neighbor_update_failed";

    /// <summary>A route could not be assigned, deleted or set (the node did not acknowledge, or the controller refused). Kind: <see cref="ConflictError"/>.</summary>
    public const string RouteFailed = "zwave.route_failed";

    /// <summary>Rebuilding a node's routes failed. Kind: <see cref="ConflictError"/>.</summary>
    public const string RebuildRoutesFailed = "zwave.rebuild_routes_failed";

    /// <summary>A controller did not take (or give up) the SUC/SIS role. Kind: <see cref="ConflictError"/>.</summary>
    public const string SetSucFailed = "zwave.set_suc_failed";

    /// <summary>The controller did not replace the failed node. Kind: <see cref="ConflictError"/> or <see cref="TimeoutError"/>.</summary>
    public const string ReplaceFailedNodeFailed = "zwave.replace_failed_node_failed";

    /// <summary>Joining another network (learn mode) is not permitted, failed or is not running. Kind: <see cref="ConflictError"/>.</summary>
    public const string JoinNetworkFailed = "zwave.join_network_failed";

    /// <summary>Leaving the network (learn mode) is not permitted, failed or is not running. Kind: <see cref="ConflictError"/>.</summary>
    public const string LeaveNetworkFailed = "zwave.leave_network_failed";

    /// <summary>A firmware file is not in a supported format or is damaged (also: encrypted formats, which are not supported). Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareFileInvalid = "zwave.firmware_file_invalid";

    /// <summary>A firmware update is already running for the node. Kind: <see cref="ConflictError"/>.</summary>
    public const string FirmwareUpdateBusy = "zwave.firmware_update_busy";

    /// <summary>The node refused to start the firmware update, or did not answer. Kind: <see cref="ConflictError"/> or <see cref="TimeoutError"/>.</summary>
    public const string FirmwareUpdateFailedToStart = "zwave.firmware_update_failed_to_start";

    /// <summary>The firmware (target) of the node is not upgradable. Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareNotUpgradable = "zwave.firmware_not_upgradable";

    /// <summary>The node has no such firmware target. Kind: <see cref="ValidationError"/>.</summary>
    public const string FirmwareTargetNotFound = "zwave.firmware_target_not_found";

    /// <summary>A firmware update could not be aborted (already transferred, or the node did not confirm). Kind: <see cref="ConflictError"/>.</summary>
    public const string FirmwareUpdateAbortFailed = "zwave.firmware_update_abort_failed";

    /// <summary>The controller reported that an NVM open, read, write or close failed. Kind: <see cref="ConflictError"/>.</summary>
    public const string NvmFailed = "zwave.nvm_failed";

    /// <summary>NVM data to restore does not match the controller's NVM size. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmSizeMismatch = "zwave.nvm_size_mismatch";

    /// <summary>NVM data is not a Z-Wave controller NVM, or is damaged. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmInvalid = "zwave.nvm_invalid";

    /// <summary>NVM data has a version that cannot be read or converted, or the NVM cannot hold the value. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmNotSupported = "zwave.nvm_not_supported";

    /// <summary>A file or value is not in the NVM. Kind: <see cref="NotFoundError"/>.</summary>
    public const string NvmObjectNotFound = "zwave.nvm_object_not_found";

    /// <summary>The NVM has no room for the files to write. Kind: <see cref="ConflictError"/>.</summary>
    public const string NvmNoSpace = "zwave.nvm_no_space";

    /// <summary>An NVM model or its JSON has values that cannot be written to an NVM. Kind: <see cref="ValidationError"/>.</summary>
    public const string NvmModelInvalid = "zwave.nvm_model_invalid";

    /// <summary>A controller firmware update (OTW) failed, e.g. the written image has an invalid CRC. Kind: <see cref="ConflictError"/>.</summary>
    public const string OtwFailed = "zwave.otw_failed";

    /// <summary>The controller did not come back after a soft reset. Kind: <see cref="UnavailableError"/>.</summary>
    public const string ControllerRestartFailed = "zwave.controller_restart_failed";

    /// <summary>The module does not talk Serial API now: it is in its bootloader, or runs an end device firmware. Kind: <see cref="ConflictError"/>.</summary>
    public const string WrongMode = "zwave.wrong_mode";

    /// <summary>The controller stays in its bootloader because it has no working firmware. Kind: <see cref="UnavailableError"/>.</summary>
    public const string StuckInBootloader = "zwave.stuck_in_bootloader";

    /// <summary>The controller did not show its bootloader menu. Kind: <see cref="TimeoutError"/>.</summary>
    public const string BootloaderTimeout = "zwave.bootloader_timeout";
}
