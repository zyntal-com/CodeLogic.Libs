using CL.ZWave.Devices.Aeotec;
using CL.ZWave.Devices.Danfoss;
using CL.ZWave.Devices.Everspring;
using CL.ZWave.Devices.Telldus;
using CL.ZWave.Devices.Wintop;
using CL.ZWave.Library;

namespace CL.ZWave.Devices;

/// <summary>The devices of this library, and how to use them.</summary>
public static class ZWaveDevices
{
    /// <summary>Every device. An explicit list, so the library stays trimming- and AOT-friendly.</summary>
    public static IReadOnlyList<DeviceDefinition> All { get; } =
    [
        .. AeotecDevices.All,
        .. DanfossDevices.All,
        .. EverspringDevices.All,
        .. TelldusDevices.All,
        .. WintopDevices.All,
    ];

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
        return library;
    }
}
