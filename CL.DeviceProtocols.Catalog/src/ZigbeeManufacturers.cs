using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;

namespace CL.DeviceProtocols.Catalog;

/// <summary>What manufacturers of Zigbee devices do in ways of their own. <see cref="Catalog.UseCatalog"/> makes the networks use them.</summary>
public static class ZigbeeManufacturers
{
    /// <summary>All of them.</summary>
    public static IReadOnlyList<ZigbeeManufacturer> All { get; } =
    [
        new Tuya.TuyaManufacturer(), new Xiaomi.XiaomiManufacturer(), new IKEA.IkeaManufacturer(), new Philips.HueManufacturer(), new Legrand.LegrandManufacturer(), new NeverFinished(),
    ];
}

/// <summary>Single products of several makers that do not answer to everything while they are read, mostly about their alarm sensor, and work all the same.</summary>
/// <remarks>Ported from zigbee-herdsman <c>controller/model/device.ts</c>, "interviewQuirks".</remarks>
internal sealed partial class NeverFinished : ZigbeeManufacturer
{
    public override bool Includes(ZigbeeNode node) => node.Product.Model is { } model && (Models().IsMatch(model) || model is "TERNCY-PP01" or "Smart Siren");

    public override ZigbeeProduct? Accept(ZigbeeNode node) => node.Product with
    {
        PowerSource = node.Product.PowerSource ?? 3, Manufacturer = node.Product.Manufacturer ?? node.Product.Model switch { "TERNCY-PP01" => "TERNCY", "Smart Siren" => "AduroSmart Eria", _ => null },
    };

    [GeneratedRegex("^3R.*?Z|^MULTI-MECI--EA01$|^MOT003$|^C-ZB-SEDC$|^C-ZB-SEMO$|^CS-T9C-A0-BG$|^SNZB-01$|^3011$|^ZHOT[12]01")] private static partial Regex Models();
}
