using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>What a device must say about itself to be a product. What is null does not matter.</summary>
/// <param name="Model">The name of the model, or null for any.</param>
/// <param name="Manufacturer">The name of the manufacturer. Some makers give all of their devices the same few models, and only this tells them apart.</param>
public sealed record ZigbeeMatch(string? Model, string? Manufacturer = null)
{
    /// <summary>The number of the manufacturer.</summary>
    public ushort? ManufacturerCode { get; init; }

    /// <summary>What it is in the network.</summary>
    public NodeKind? Kind { get; init; }

    /// <summary>What it runs on, as it says it.</summary>
    public byte? PowerSource { get; init; }

    /// <summary>The version of its application.</summary>
    public byte? ApplicationVersion { get; init; }

    /// <summary>The version of its Zigbee stack.</summary>
    public byte? StackVersion { get; init; }

    /// <summary>The version of its hardware.</summary>
    public byte? HardwareVersion { get; init; }

    /// <summary>The version of the cluster library.</summary>
    public byte? ZclVersion { get; init; }

    /// <summary>When it was made, as it says it.</summary>
    public string? DateCode { get; init; }

    /// <summary>Its firmware, as it says it.</summary>
    public string? SoftwareBuild { get; init; }

    /// <summary>The first digits of its address, e.g. <c>0x00158d</c>.</summary>
    public string? AddressStart { get; init; }

    /// <summary>All of its endpoints, no more and no less.</summary>
    public IReadOnlyList<ZigbeeEndpointMatch>? Endpoints { get; init; }

    /// <summary>Of several that match, the highest one counts.</summary>
    public int Priority { get; init; }

    /// <summary>Whether only the name of the model is asked for. Such a match counts only when no other does, and capitals do not matter.</summary>
    public bool IsModelOnly { get; init; }

    /// <summary>A product that is known by the name of its model alone.</summary>
    public static ZigbeeMatch Named(string model) => new(model) { IsModelOnly = true };

    /// <summary>Products that are known by the names of their models alone.</summary>
    public static IEnumerable<ZigbeeMatch> AnyOf(params IEnumerable<string> models) => models.Select(Named);

    /// <summary>A product with one model and several names of manufacturers.</summary>
    /// <param name="model">The name of the model.</param>
    /// <param name="manufacturers">The names of the manufacturers.</param>
    public static IEnumerable<ZigbeeMatch> Of(string model, params IEnumerable<string> manufacturers) => manufacturers.Select(m => new ZigbeeMatch(model, m));

    /// <summary>Whether a device is this one.</summary>
    public bool Matches(ZigbeeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var p = node.Product;
        if (IsModelOnly) return p.Model is { } m && string.Equals(Model, m, StringComparison.OrdinalIgnoreCase);
        return (Model is null || Model == p.Model) && (Manufacturer is null || Manufacturer == p.Manufacturer) && (ManufacturerCode is null || ManufacturerCode == node.ManufacturerCode)
            && (Kind is null || Kind == node.Kind) && (PowerSource is null || PowerSource == p.PowerSource) && (ApplicationVersion is null || ApplicationVersion == p.ApplicationVersion)
            && (StackVersion is null || StackVersion == p.StackVersion) && (HardwareVersion is null || HardwareVersion == p.HardwareVersion) && (ZclVersion is null || ZclVersion == p.ZclVersion)
            && (DateCode is null || DateCode == p.DateCode) && (SoftwareBuild is null || SoftwareBuild == p.SoftwareBuild)
            && (AddressStart is null || node.Address.ToString().StartsWith(AddressStart, StringComparison.OrdinalIgnoreCase))
            && (Endpoints is null || (Endpoints.Count == node.Endpoints.Count && Endpoints.All(e => node.Endpoint(e.Id) is { } own && e.Matches(own))));
    }
}

/// <summary>What an endpoint must be, in a <see cref="ZigbeeMatch"/>.</summary>
/// <param name="Id">Its number.</param>
public sealed record ZigbeeEndpointMatch(byte Id)
{
    /// <summary>Its profile, or null for any.</summary>
    public ushort? ProfileId { get; init; }

    /// <summary>What kind of device it is, or null for any.</summary>
    public ushort? DeviceId { get; init; }

    /// <summary>All clusters that it has, in any order, or null.</summary>
    public IReadOnlyList<ushort>? Inputs { get; init; }

    /// <summary>All clusters that it uses, in any order, or null.</summary>
    public IReadOnlyList<ushort>? Outputs { get; init; }

    internal bool Matches(ZigbeeEndpoint e) => (ProfileId is null || ProfileId == e.ProfileId) && (DeviceId is null || DeviceId == e.DeviceId) && Same(Inputs, e.Inputs) && Same(Outputs, e.Outputs);

    private static bool Same(IReadOnlyList<ushort>? wanted, IReadOnlyList<ushort> has) => wanted is null || (wanted.Count == has.Count && wanted.All(has.Contains));
}

/// <summary>How a product is recognised in a Zigbee network: <c>new ZigbeeConnection([ZigbeeMatch.Named("LWA001")])</c>.</summary>
/// <param name="Products">What it can say about itself; one of them is enough.</param>
public sealed record ZigbeeConnection(IReadOnlyList<ZigbeeMatch> Products) : DeviceConnection(ProtocolNames.Zigbee);

/// <summary>Finds the products of devices, fast enough for a catalogue with thousands of them.</summary>
/// <param name="catalog">The products. The first match counts.</param>
/// <remarks>Ported from zigbee-herdsman-converters <c>findDefinition</c> in <c>index.ts</c>.</remarks>
internal sealed class ZigbeeProducts(IReadOnlyList<DeviceEntry> catalog)
{
    private readonly Dictionary<string, List<(DeviceEntry Entry, ZigbeeMatch Match)>> _byModel = Index(catalog);

    private static Dictionary<string, List<(DeviceEntry, ZigbeeMatch)>> Index(IReadOnlyList<DeviceEntry> catalog)
    {
        Dictionary<string, List<(DeviceEntry, ZigbeeMatch)>> all = new(StringComparer.OrdinalIgnoreCase);
        foreach (var e in catalog)
            foreach (var m in e.Connections.OfType<ZigbeeConnection>().SelectMany(c => c.Products))
            {
                if (!all.TryGetValue(m.Model ?? "", out var list)) all[m.Model ?? ""] = list = [];
                list.Add((e, m));
            }
        return all;
    }

    /// <summary>The product of a device, or null when nobody knows it.</summary>
    public DeviceEntry? Find(ZigbeeNode node)
    {
        // Those without a model are for devices that do not tell one, or that are known by something else.
        var candidates = (node.Product.Model is { Length: > 0 } model ? _byModel.GetValueOrDefault(model) ?? [] : []).Concat(_byModel.GetValueOrDefault("") ?? []).Where(c => c.Match.Matches(node)).ToList();
        var exact = candidates.Where(c => !c.Match.IsModelOnly).ToList();
        return (exact.Count > 0 ? exact.MaxBy(c => c.Match.Priority) : candidates.FirstOrDefault()).Entry;
    }
}
