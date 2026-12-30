namespace CL.DeviceProtocols;

public sealed partial class DeviceProtocolsLibrary
{
    // Every protocol of the library. Nothing else in the common part knows about them.
    static partial void AddBuiltIn(List<IProtocol> protocols) => protocols.AddRange([new Protocols.ZWave.ZWaveSupport(), new Protocols.Zigbee.ZigbeeSupport()]);
}
