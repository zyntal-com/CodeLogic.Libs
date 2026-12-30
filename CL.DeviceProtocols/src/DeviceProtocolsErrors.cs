namespace CL.DeviceProtocols;

/// <summary>
/// The error codes of the library, the same for every protocol. What went wrong in detail, e.g. on the radio, is in
/// <c>Error.Details</c> and <c>Error.InnerError</c>. Codes for what only one protocol has are in a class of their own in it.
/// </summary>
public static partial class DeviceProtocolsErrors
{
    /// <summary>An argument, a setting or an answer has a wrong value. Kind: Validation.</summary>
    public const string Invalid = "deviceprotocols.invalid";
    /// <summary>The device, the controller or the protocol cannot do this. Kind: Validation.</summary>
    public const string NotSupported = "deviceprotocols.not_supported";
    /// <summary>The network is not connected. Kind: Unavailable.</summary>
    public const string NotConnected = "deviceprotocols.not_connected";
    /// <summary>The connection to the controller could not be opened. Kind: Unavailable.</summary>
    public const string OpenFailed = "deviceprotocols.open_failed";
    /// <summary>No answer in time. Kind: Timeout.</summary>
    public const string Timeout = "deviceprotocols.timeout";
    /// <summary>The device could not be reached. Kind: Unavailable.</summary>
    public const string Unreachable = "deviceprotocols.unreachable";
    /// <summary>The device or the controller refused, or could not do it. Kind: Conflict.</summary>
    public const string Refused = "deviceprotocols.refused";
    /// <summary>The call was stopped before it was done. Kind: Unavailable.</summary>
    public const string Cancelled = "deviceprotocols.cancelled";
    /// <summary>Something else that excludes this is running, e.g. another device is being added. Kind: Conflict.</summary>
    public const string Busy = "deviceprotocols.busy";
    /// <summary>Code of a device class failed. Kind: Internal.</summary>
    public const string DeviceFailed = "deviceprotocols.device_failed";
    /// <summary>The key to talk to the device securely is missing. Kind: Unavailable.</summary>
    public const string KeyMissing = "deviceprotocols.key_missing";

    /// <summary>There is no such network. Kind: NotFound.</summary>
    public const string NetworkNotFound = "deviceprotocols.network_not_found";
    /// <summary>There is no such device. Kind: NotFound.</summary>
    public const string DeviceNotFound = "deviceprotocols.device_not_found";
    /// <summary>The device has no such function. Kind: NotFound.</summary>
    public const string FunctionNotFound = "deviceprotocols.function_not_found";
    /// <summary>There is no such guide. Kind: NotFound.</summary>
    public const string GuideNotFound = "deviceprotocols.guide_not_found";
    /// <summary>There is no such object of the home. Kind: NotFound.</summary>
    public const string ObjectNotFound = "deviceprotocols.object_not_found";
    /// <summary>Several things have this name. Kind: Conflict.</summary>
    public const string Ambiguous = "deviceprotocols.ambiguous";
    /// <summary>The name is taken in this place. Kind: Conflict.</summary>
    public const string NameTaken = "deviceprotocols.name_taken";

    /// <summary>A file could not be written. Kind: Unavailable.</summary>
    public const string NotSaved = "deviceprotocols.not_saved";
    /// <summary>A file is damaged, or has values that are not valid. Kind: Validation.</summary>
    public const string FileInvalid = "deviceprotocols.file_invalid";

    /// <summary>A device could not be added. Kind: Conflict.</summary>
    public const string AddFailed = "deviceprotocols.add_failed";
    /// <summary>A device could not be removed. Kind: Conflict.</summary>
    public const string RemoveFailed = "deviceprotocols.remove_failed";

    /// <summary>The step of the guide is over, e.g. because someone else answered first. Kind: Conflict.</summary>
    public const string StepOver = "deviceprotocols.step_over";
}
