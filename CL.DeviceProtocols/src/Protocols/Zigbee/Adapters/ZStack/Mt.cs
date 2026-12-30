namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

/// <summary>The numbers of the commands and events in use.</summary>
/// <remarks>From zigbee-herdsman <c>adapter/z-stack/znp/definition.ts</c>.</remarks>
internal static class Mt
{
    public const byte SysReset = 0x00, SysPing = 0x01, SysVersion = 0x02, SysGetAddress = 0x04, SysItemInit = 0x07, SysStackTune = 0x0F, SysItemDelete = 0x12, SysItemLength = 0x13,
        SysItemRead = 0x1C, SysItemWrite = 0x1D, SysNvCreate = 0x30, SysNvLength = 0x32, SysNvRead = 0x33, SysNvWrite = 0x34, SysResetIndication = 0x80;

    public const byte AfRegister = 0x00, AfDataRequest = 0x01, AfDataRequestExt = 0x02, AfDataRetrieve = 0x12, AfDataConfirm = 0x80, AfIncoming = 0x81, AfIncomingExt = 0x82;

    public const byte ZdoActiveEndpoints = 0x05, ZdoStartup = 0x40, ZdoRouteDiscovery = 0x45, ZdoFindGroup = 0x4A, ZdoAddGroup = 0x4B, ZdoNetworkInfo = 0x50, ZdoNetworkAddressAnswer = 0x80,
        ZdoIeeeAddressAnswer = 0x81, ZdoActiveEndpointsAnswer = 0x85, ZdoPermitJoinAnswer = 0xB6, ZdoStateChange = 0xC0, ZdoAnnounce = 0xC1, ZdoConcentrator = 0xC8, ZdoLeave = 0xC9, ZdoJoined = 0xCA;

    public const byte SapiRead = 0x04, SapiWrite = 0x05;

    public const byte UtilDeviceInfo = 0x00, UtilLight = 0x0A, UtilAssociationFind = 0x4A, UtilAssociationRemove = 0x63, UtilAssociationAdd = 0x64;

    public const byte CommissioningInstallCode = 0x04, CommissioningStart = 0x05, CommissioningChannel = 0x08;

    /// <summary>The state of a coordinator whose network runs.</summary>
    public const byte Coordinator = 9;

    /// <summary>How an address is given.</summary>
    public const byte ToGroup = 1, ToShort = 2, ToIeee = 3, ToBroadcast = 15;

    /// <summary>The most devices that a message passes.</summary>
    public const byte Radius = 30;
}
