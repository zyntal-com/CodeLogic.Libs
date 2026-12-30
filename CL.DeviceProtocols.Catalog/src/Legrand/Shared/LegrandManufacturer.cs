using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;

namespace CL.DeviceProtocols.Catalog.Legrand;

/// <summary>What the devices of Legrand (Netatmo, BTicino) do in their own way.</summary>
/// <remarks>Ported from zigbee-herdsman-converters <c>index.ts</c>.</remarks>
public sealed class LegrandManufacturer : ZigbeeManufacturer
{
    private const ushort Code = 0x1021;

    /// <inheritdoc/>
    public override bool Includes(ZigbeeNode node) => node?.ManufacturerCode == Code;

    /// <inheritdoc/>
    /// <remarks>A device that joins asks everybody for how many seconds they have been on, and leaves when nobody has been switched on just now.</remarks>
    public override AttributeRecord? AnswerRead(ZigbeeNode node, ushort cluster, ushort id) => cluster == 0 && id == 0xF000 ? new(id, ZclType.UInt32, 23) : null;
}
