namespace CL.DeviceProtocols.Protocols.ZWave.Serial;

/// <summary>
/// Serial API function IDs (the fourth byte of a data frame). Values from zwave-js <c>FunctionType</c> and the
/// Z-Wave Host API specification; IDs without a known meaning are left out. Unknown IDs still parse: the enum is
/// only a name for the byte.
/// </summary>
public enum FunctionType : byte
{
    /// <summary>Node list and API capabilities of the controller.</summary>
    GetSerialApiInitData = 0x02,
    /// <summary>Set the controller's node information frame.</summary>
    SetApplicationNodeInformation = 0x03,
    /// <summary>A command class frame from another node.</summary>
    ApplicationCommand = 0x04,
    /// <summary>Controller role flags (primary, SUC, …).</summary>
    GetControllerCapabilities = 0x05,
    /// <summary>Set the controller's RX ACK and byte timeouts.</summary>
    SetSerialApiTimeouts = 0x06,
    /// <summary>Firmware version, manufacturer IDs and supported function IDs.</summary>
    GetSerialApiCapabilities = 0x07,
    /// <summary>Restart the Z-Wave chip.</summary>
    SoftReset = 0x08,
    /// <summary>Z-Wave protocol version (700 series and newer).</summary>
    GetProtocolVersion = 0x09,
    /// <summary>Sent by the controller after the Serial API (re)started.</summary>
    SerialApiStarted = 0x0A,
    /// <summary>Configure the Serial API (TX status report, power, LR, …).</summary>
    SerialApiSetup = 0x0B,
    /// <summary>Power the radio up or down.</summary>
    SetRFReceiveMode = 0x10,
    /// <summary>Send the controller's node information frame to a node.</summary>
    SendNodeInformation = 0x12,
    /// <summary>Send a command class frame to one node.</summary>
    SendData = 0x13,
    /// <summary>Send a command class frame to several nodes.</summary>
    SendDataMulticast = 0x14,
    /// <summary>Library version string and type.</summary>
    GetControllerVersion = 0x15,
    /// <summary>Abort the SendData in progress.</summary>
    SendDataAbort = 0x16,
    /// <summary>Random bytes from the chip.</summary>
    GetRandom = 0x1C,
    /// <summary>Home ID and the controller's own node ID.</summary>
    GetControllerId = 0x20,
    /// <summary>Leave the Serial API and enter the bootloader.</summary>
    EnterBootloader = 0x27,
    /// <summary>NVM read and write (700 series and newer).</summary>
    NvmOperations = 0x2E,
    /// <summary>Most recent background RSSI per channel.</summary>
    GetBackgroundRssi = 0x3B,
    /// <summary>NVM read and write with 32-bit addresses.</summary>
    ExtendedNvmOperations = 0x3D,
    /// <summary>Protocol information (listening, device class, …) of a node.</summary>
    GetNodeProtocolInfo = 0x41,
    /// <summary>Reset the controller to factory defaults. Destroys the network.</summary>
    HardReset = 0x42,
    /// <summary>Assign a return route from a node to another node.</summary>
    AssignReturnRoute = 0x46,
    /// <summary>Delete a node's return routes.</summary>
    DeleteReturnRoute = 0x47,
    /// <summary>Ask a node to rediscover its neighbors.</summary>
    RequestNodeNeighborUpdate = 0x48,
    /// <summary>Unsolicited updates: node information received, node added or removed, SmartStart requests.</summary>
    ApplicationUpdateRequest = 0x49,
    /// <summary>Start or stop inclusion.</summary>
    AddNodeToNetwork = 0x4A,
    /// <summary>Start or stop exclusion.</summary>
    RemoveNodeFromNetwork = 0x4B,
    /// <summary>Assign a priority return route from a node to another node.</summary>
    AssignPriorityReturnRoute = 0x4F,
    /// <summary>Enter or leave learn mode (join another network).</summary>
    SetLearnMode = 0x50,
    /// <summary>Assign a return route from a node to the SUC.</summary>
    AssignSucReturnRoute = 0x51,
    /// <summary>Make a controller the SUC/SIS.</summary>
    SetSucNodeId = 0x54,
    /// <summary>Delete a node's return routes to the SUC.</summary>
    DeleteSucReturnRoute = 0x55,
    /// <summary>Node ID of the SUC, or 0.</summary>
    GetSucNodeId = 0x56,
    /// <summary>Assign a priority return route from a node to the SUC.</summary>
    AssignPrioritySucReturnRoute = 0x58,
    /// <summary>Request the node information frame of a node.</summary>
    RequestNodeInfo = 0x60,
    /// <summary>Remove a node the controller considers failed.</summary>
    RemoveFailedNode = 0x61,
    /// <summary>Whether the controller considers a node failed.</summary>
    IsFailedNode = 0x62,
    /// <summary>Replace a failed node with a new one under the same node ID.</summary>
    ReplaceFailedNode = 0x63,
    /// <summary>The controller asks the host to S2-encrypt a protocol command.</summary>
    RequestProtocolCCEncryption = 0x68,
    /// <summary>Neighbor table of a node.</summary>
    GetRoutingInfo = 0x80,
    /// <summary>Get the route tried first for a node.</summary>
    GetPriorityRoute = 0x92,
    /// <summary>Set the route tried first for a node.</summary>
    SetPriorityRoute = 0x93,
    /// <summary>A command class frame from another node, received through the Bridge API.</summary>
    BridgeApplicationCommand = 0xA8,
    /// <summary>Send a command class frame through the Bridge API.</summary>
    SendDataBridge = 0xA9,
    /// <summary>Send to several nodes through the Bridge API.</summary>
    SendDataMulticastBridge = 0xAB,
    /// <summary>Z-Wave library type.</summary>
    GetLibrary = 0xBD,
    /// <summary>Send a NOP power frame to a node.</summary>
    SendTestFrame = 0xBE,
    /// <summary>Start the hardware watchdog (700 series and newer).</summary>
    StartWatchdog = 0xD2,
    /// <summary>Stop the hardware watchdog (700 series and newer).</summary>
    StopWatchdog = 0xD3,
    /// <summary>Prepare the chip for power removal.</summary>
    Shutdown = 0xD9,
    /// <summary>Node IDs above 255 (Long Range).</summary>
    GetLongRangeNodes = 0xDA,
    /// <summary>Current Long Range channel.</summary>
    GetLongRangeChannel = 0xDB,
    /// <summary>Set the Long Range channel.</summary>
    SetLongRangeChannel = 0xDC,
    /// <summary>Information about the external NVM (500 series).</summary>
    GetNvmId = 0x29,
    /// <summary>Read a buffer from the external NVM (500 series).</summary>
    ExtNvmReadLongBuffer = 0x2A,
    /// <summary>Write a buffer to the external NVM (500 series).</summary>
    ExtNvmWriteLongBuffer = 0x2B,
    /// <summary>Read a byte from the external NVM (500 series).</summary>
    ExtNvmReadLongByte = 0x2C,
    /// <summary>Write a byte to the external NVM (500 series; zwave-js calls it <c>ExtExtWriteLongByte</c>).</summary>
    ExtNvmWriteLongByte = 0x2D,
    /// <summary>Firmware update region of the NVM (500 series OTW update).</summary>
    FirmwareUpdateNvm = 0x78,
}
