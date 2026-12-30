using System.Globalization;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

/// <summary>The commands and callbacks of EZSP that are used.</summary>
internal enum EzspId : ushort
{
    Version = 0x0000, AddEndpoint = 0x0002, GetExtendedValue = 0x0003, GetMfgToken = 0x000B, SetConcentrator = 0x0010, SetManufacturerCode = 0x0015, NetworkInit = 0x0017,
    NetworkState = 0x0018, StackStatus = 0x0019, FormNetwork = 0x001E, LeaveNetwork = 0x0020, PermitJoining = 0x0022, TrustCenterJoin = 0x0024, GetEui64 = 0x0026,
    GetNetworkParameters = 0x0028, SendUnicast = 0x0034, SendBroadcast = 0x0036, SendMulticast = 0x0038, MessageSent = 0x003F, IncomingMessage = 0x0045,
    GetConfiguration = 0x0052, SetConfiguration = 0x0053, SetPolicy = 0x0055, InvalidCommand = 0x0058, SetSourceRouteDiscoveryMode = 0x005A, SetMulticastTableEntry = 0x0064,
    SetInitialSecurityState = 0x0068, ClearTransientLinkKeys = 0x006B, EraseKeyTableEntry = 0x0076, IdConflict = 0x007C, IncomingRouteError = 0x0080, SetRadioPower = 0x0099,
    GetValue = 0x00AA, SetValue = 0x00AB, ClearKeyTable = 0x00B1, GreenPowerMessage = 0x00C5, ImportLinkKey = 0x010E, ExportLinkKeyByIndex = 0x010F, ImportTransientKey = 0x0111,
    ExportKey = 0x0114, GetNetworkKeyInfo = 0x0116,
}

/// <summary>Sizes and times of the stack.</summary>
internal enum EzspConfig : byte
{
    StackProfile = 0x0C, SecurityLevel = 0x0D, MaxHops = 0x10, MaxEndDeviceChildren = 0x11, IndirectTransmissionTimeout = 0x12, EndDevicePollTimeout = 0x13,
    TrustCenterAddressCacheSize = 0x19, KeyTableSize = 0x1E, SupportedNetworks = 0x2D, TransientKeyTimeout = 0x36,
}

/// <summary>Values of the stack.</summary>
internal enum EzspValue : byte
{
    StackTokenWriting = 0x07, ExtendedSecurityBitmask = 0x0A, VersionInfo = 0x11, CcaThreshold = 0x15, NwkFrameCounter = 0x23, TransientDeviceTimeout = 0x43,
}

/// <summary>What the stack decides by itself.</summary>
internal enum EzspPolicy : byte
{
    TrustCenter = 0x00, BindingModification = 0x01, MessageContentsInCallback = 0x04, TrustCenterKeyRequest = 0x05, AppKeyRequest = 0x06,
}

/// <summary>How a message goes out.</summary>
internal enum EmberOutgoing : byte { Direct = 0, Multicast = 3, Broadcast = 6 }

/// <summary>How a message came in.</summary>
internal enum EmberIncoming : byte { Unicast = 0, UnicastReply = 1, Multicast = 2, MulticastLoopback = 3, Broadcast = 4, BroadcastLoopback = 5 }

/// <summary>The status of the stack, as firmware since version 14 has it. Older ones are translated (<see cref="SlStatusExtensions.FromEmber"/>).</summary>
internal enum SlStatus : uint
{
    Ok = 0x0000, Fail = 0x0001, InvalidState = 0x0002, NotReady = 0x0003, Busy = 0x0004, NotSupported = 0x000F, NetworkUp = 0x0015, NetworkDown = 0x0016, NotJoined = 0x0017,
    AllocationFailed = 0x0019, NoMoreResource = 0x001A, Full = 0x001C, InvalidParameter = 0x0021, InvalidIndex = 0x0027, NotFound = 0x002D, MessageTooLong = 0x0038, MacTransmitQueueFull = 0x0053,
    PacketDropped = 0x0C01, DeliveryFailed = 0x0C02, MaxMessageLimitReached = 0x0C03, SourceRouteFailure = 0x0C13, ManyToOneRouteFailure = 0x0C14, SecurityStateNotSet = 0x0C0B,
    PanIdChanged = 0x0C16, ChannelChanged = 0x0C17, NetworkOpened = 0x0C18, NetworkClosed = 0x0C19, EzspError = 0x0C1E, NoApsAck = 0x0C20, SendFailure = 0x0C25, NoRoute = 0x0C26,
}

/// <summary>Texts and translations of <see cref="SlStatus"/>.</summary>
internal static class SlStatusExtensions
{
    // The status byte of firmware before version 14, as far as it is used.
    private static readonly Dictionary<byte, SlStatus> Ember = new()
    {
        [0x00] = SlStatus.Ok, [0x02] = SlStatus.InvalidParameter, [0x18] = SlStatus.AllocationFailed, [0x19] = SlStatus.PacketDropped, [0x66] = SlStatus.DeliveryFailed, [0x70] = SlStatus.InvalidState,
        [0x72] = SlStatus.MaxMessageLimitReached, [0x74] = SlStatus.MessageTooLong, [0x90] = SlStatus.NetworkUp, [0x91] = SlStatus.NetworkDown, [0x93] = SlStatus.NotJoined, [0x9A] = SlStatus.PanIdChanged,
        [0x9B] = SlStatus.ChannelChanged, [0x9C] = SlStatus.NetworkOpened, [0x9D] = SlStatus.NetworkClosed, [0xA1] = SlStatus.Busy, [0xA8] = SlStatus.SecurityStateNotSet, [0xA9] = SlStatus.SourceRouteFailure,
        [0xAA] = SlStatus.ManyToOneRouteFailure,
    };

    /// <summary>The status that a byte of older firmware stands for.</summary>
    public static SlStatus FromEmber(byte status) => Ember.GetValueOrDefault(status, (SlStatus)status);

    /// <summary>"Busy (0x0004)", or only the number.</summary>
    public static string Text(this SlStatus status) => Enum.GetName(status) is { } name ? string.Create(CultureInfo.InvariantCulture, $"{name} (0x{(uint)status:X4})") : string.Create(CultureInfo.InvariantCulture, $"0x{(uint)status:X4}");
}
