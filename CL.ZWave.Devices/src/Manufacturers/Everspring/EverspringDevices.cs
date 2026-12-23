namespace CL.ZWave.Devices.Everspring;

/// <summary>The devices of Everspring.</summary>
public static class EverspringDevices
{
    /// <summary>All of them.</summary>
    public static IReadOnlyList<DeviceDefinition> All { get; } = [AC301.CatalogEntry, AN179.CatalogEntry];
}
