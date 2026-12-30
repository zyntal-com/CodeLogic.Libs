namespace CL.DeviceProtocols.Catalog;

/// <summary>Every product of this library, by manufacturer and device, whatever protocol it speaks.</summary>
public static partial class Catalog
{
    private static readonly Lazy<IReadOnlyList<DeviceEntry>> Loaded = new(LoadAll);

    /// <summary>All of them. A plain list and no reflection, so that the library can be trimmed. It is made at the first use.</summary>
    public static IReadOnlyList<DeviceEntry> All => Loaded.Value;

    /// <summary>The products with these words in their name or ID, in any case and order: <c>Search("fibaro switch")</c>.</summary>
    /// <param name="text">The words.</param>
    /// <param name="protocol">Only those that speak this protocol (<see cref="ProtocolNames"/>), or null for all.</param>
    public static IReadOnlyList<DeviceEntry> Search(string text, string? protocol = null)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. All.Where(e => (protocol is null || e.Speaks(protocol))
            && words.All(w => e.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || e.Id.Contains(w, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>
    /// Makes every network use these devices. Call it before the start. Devices that you add to <see cref="DeviceProtocolsLibrary.OwnDevices"/>
    /// yourself win over them.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="devices">The devices, or null for all of them.</param>
    public static DeviceProtocolsLibrary UseCatalog(this DeviceProtocolsLibrary library, IEnumerable<DeviceEntry>? devices = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        library.Catalog.AddRange((devices ?? All).Except(library.Catalog));
        library.Sticks.AddRange(Sticks.All.Except(library.Sticks));
        foreach (var zigbee in library.Protocols.OfType<Protocols.Zigbee.ZigbeeSupport>()) zigbee.Manufacturers.AddRange(ZigbeeManufacturers.All.Except(zigbee.Manufacturers));
        Aeotec.AeotecFirmwareFormat.Register();
        if (!library.NewDevicesChecks.Contains(NewDevicesCheck.RunAsync)) library.NewDevicesChecks.Add(NewDevicesCheck.RunAsync);
        return library;
    }
}
