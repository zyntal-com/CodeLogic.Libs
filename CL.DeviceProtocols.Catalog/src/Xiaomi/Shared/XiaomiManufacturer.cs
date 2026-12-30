using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;

namespace CL.DeviceProtocols.Catalog.Xiaomi;

/// <summary>What the devices of Lumi do in their own way. They are sold as Xiaomi, Mijia and Aqara.</summary>
/// <remarks>Ported from zigbee-herdsman-converters <c>lib/lumi.ts</c> and zigbee-herdsman <c>controller</c>.</remarks>
public sealed class XiaomiManufacturer : ZigbeeManufacturer
{
    /// <summary>The number of Lumi.</summary>
    public const ushort Code = 0x115F;

    /// <summary>Its own cluster.</summary>
    public const ushort Cluster = 0xFCC0;

    /// <summary>Where the numbered values are stored that it puts into one attribute: number 1 is the attribute 0xE001 of <see cref="Cluster"/>.</summary>
    public const ushort Numbers = 0xE000;

    /// <inheritdoc/>
    public override bool Includes(ZigbeeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ManufacturerCode == Code || node.Product.Manufacturer is "LUMI" or "Aqara" || node.Product.Model?.StartsWith("lumi.", StringComparison.Ordinal) == true || IsAddress(node.Address);
    }

    // The first three bytes of its addresses. The first one belongs to the maker of the chip, and others have it too: for them nothing here fits, and nothing happens.
    private static bool IsAddress(IeeeAddress a) => a.Value >> 40 is 0x00158D or 0x54EF44 or 0x04CF8C;

    /// <inheritdoc/>
    /// <remarks>Newer ones leave again when the coordinator is not from Lumi, too.</remarks>
    public override ushort? CoordinatorCodeFor(IeeeAddress device) => device.Value >> 40 is 0x54EF44 or 0x04CF8C ? Code : null;

    /// <inheritdoc/>
    /// <remarks>They tell their name while they join, and answer to nothing else.</remarks>
    public override ZigbeeProduct? Accept(ZigbeeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Product.Model?.StartsWith("lumi.", StringComparison.Ordinal) == true ? node.Product with { Manufacturer = node.Product.Manufacturer ?? "LUMI", PowerSource = node.Product.PowerSource ?? 3 } : null;
    }

    /// <inheritdoc/>
    /// <remarks>Some of its routers pass on messages of sensors with their own address, and with that of the sensor in the place of the group.</remarks>
    public override ushort? SenderOf(ZigbeeNode node, ApsMessage message)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(message);
        return node is { Kind: NodeKind.Router, Product.Manufacturer: "LUMI" } && message.GroupId is not (null or 0) ? message.GroupId : null;
    }

    /// <inheritdoc/>
    /// <remarks>The attribute 0xFF01 of the cluster Basic says that it is a text, and is a list of numbered values.</remarks>
    public override bool ReadAttribute(ushort cluster, ushort id, ZclType type, ZigbeeReader reader, out object? value)
    {
        ArgumentNullException.ThrowIfNull(reader);
        value = null;
        if (cluster != 0 || id != 0xFF01 || type != ZclType.String) return false;
        var length = reader.ReadByte();
        value = reader.ReadBytes(length == 0xFF ? 0 : Math.Min(length, reader.Remaining));
        return true;
    }

    /// <inheritdoc/>
    public override IEnumerable<(ValueKey Key, object? Value)> Unpack(byte endpoint, ushort cluster, AttributeRecord attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        return (cluster, attribute.Id, attribute.Value) is (0x0000, 0xFF01, byte[]) or (Cluster, 0x00F7, byte[]) ? Read((byte[])attribute.Value!).Select(v => (new ValueKey(endpoint, Cluster, (ushort)(Numbers + v.Number)), v.Value)) : [];
    }

    private static List<(byte Number, object? Value)> Read(byte[] bytes)
    {
        var reader = new ZigbeeReader(bytes);
        List<(byte, object?)> all = [];
        try
        {
            while (reader.Remaining > 2)
            {
                var number = reader.ReadByte();
                all.Add((number, ZclCodec.Read(reader, (ZclType)reader.ReadByte(), keepInvalid: true)));
            }
        }
        catch (ZigbeeFormatException) { } // cut off at the end
        return all;
    }
}
