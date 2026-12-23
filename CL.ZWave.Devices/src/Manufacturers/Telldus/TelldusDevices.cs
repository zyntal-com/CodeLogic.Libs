namespace CL.ZWave.Devices.Telldus;

/// <summary>The devices of Telldus.</summary>
public static class TelldusDevices
{
    /// <summary>All of them.</summary>
    public static IReadOnlyList<DeviceDefinition> All { get; } = [TZWP102.CatalogEntry];
}
