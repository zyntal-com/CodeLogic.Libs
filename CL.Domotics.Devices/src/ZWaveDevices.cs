using CL.Domotics.Devices.Aeotec;
using CL.Domotics.Protocols.ZWave.Library;

namespace CL.Domotics.Devices;

/// <summary>The devices of this library, and how to use them.</summary>
public static partial class ZWaveDevices
{
    private static readonly Lazy<IReadOnlyList<DeviceDefinition>> Loaded = new(LoadAll);

    /// <summary>Every device. A plain list and no reflection, so that the library can be trimmed. It is made at the first use.</summary>
    public static IReadOnlyList<DeviceDefinition> All => Loaded.Value;

    /// <summary>
    /// Makes every controller use these devices. Call it before Start. Devices that you add to
    /// <see cref="ZWaveLibrary.Devices"/> yourself win over them.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="devices">The devices, or null for all of them.</param>
    public static ZWaveLibrary UseDevices(this ZWaveLibrary library, IEnumerable<DeviceDefinition>? devices = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        library.CatalogDevices.AddRange((devices ?? All).Except(library.CatalogDevices));
        AeotecFirmwareFormat.Register();
        if (!library.NewDevicesChecks.Contains(NewDevicesCheck.RunAsync)) library.NewDevicesChecks.Add(NewDevicesCheck.RunAsync);
        return library;
    }
}
