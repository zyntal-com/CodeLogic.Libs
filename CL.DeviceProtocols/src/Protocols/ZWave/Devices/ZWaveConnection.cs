using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>Manufacturer, product type and product ID of a node (Manufacturer Specific CC).</summary>
/// <param name="ManufacturerId">Manufacturer ID.</param>
/// <param name="ProductType">Product type.</param>
/// <param name="ProductId">Product ID.</param>
public readonly record struct DeviceId(ushort ManufacturerId, ushort ProductType, ushort ProductId)
{
    /// <inheritdoc/>
    public override string ToString() => $"0x{ManufacturerId:X4}:0x{ProductType:X4}:0x{ProductId:X4}";

    /// <summary>The ID of an interviewed (or cached) node, or null when Manufacturer Specific was not read.</summary>
    public static DeviceId? Of(ZWaveNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        static ushort Number(object value) => Convert.ToUInt16(value, System.Globalization.CultureInfo.InvariantCulture);
        return node.GetValue(ManufacturerSpecificCc.ManufacturerId) is { } m && node.GetValue(ManufacturerSpecificCc.ProductType) is { } t && node.GetValue(ManufacturerSpecificCc.ProductId) is { } p
            ? new DeviceId(Number(m), Number(t), Number(p)) : null;
    }
}

/// <summary>The IDs of a product. A null product type or ID matches any.</summary>
/// <param name="ManufacturerId">Manufacturer ID.</param>
/// <param name="ProductType">Product type, or null for any.</param>
/// <param name="ProductId">Product ID, or null for any.</param>
public sealed record DeviceMatch(ushort ManufacturerId, ushort? ProductType = null, ushort? ProductId = null)
{
    /// <summary>Whether <paramref name="id"/> is one of these devices.</summary>
    public bool Matches(DeviceId id) =>
        id.ManufacturerId == ManufacturerId && (ProductType is null || ProductType == id.ProductType) && (ProductId is null || ProductId == id.ProductId);
}

/// <summary>How a product is recognised in a Z-Wave network: <c>new ZWaveConnection([new(0x0097, 0x6131, 0x4501)])</c>.</summary>
/// <param name="Products">Its IDs; often there is one for each region.</param>
public sealed record ZWaveConnection(IReadOnlyList<DeviceMatch> Products) : DeviceConnection(ProtocolNames.ZWave)
{
    /// <summary>The first firmware it is for, or null. Only for products where another firmware is another device.</summary>
    public Version? FirmwareMin { get; init; }

    /// <summary>The last firmware it is for, or null.</summary>
    public Version? FirmwareMax { get; init; }

    /// <summary>Whether it is for a firmware version. Without limits it is for all; with limits, an unknown version is not enough.</summary>
    public bool MatchesFirmware(Version? firmware) =>
        (FirmwareMin is not { } min || DeviceTraits.Compare(firmware, min.Major, min.Minor, Math.Max(min.Build, 0)) >= 0)
        && (FirmwareMax is not { } max || DeviceTraits.Compare(firmware, max.Major, max.Minor, Math.Max(max.Build, 0)) <= 0);

    /// <summary>Whether <paramref name="id"/> is one of its products.</summary>
    public bool Matches(DeviceId id) => Products.Any(p => p.Matches(id));
}
