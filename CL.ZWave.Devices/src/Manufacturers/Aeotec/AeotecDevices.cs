namespace CL.ZWave.Devices.Aeotec;

/// <summary>The devices of Aeotec.</summary>
public static class AeotecDevices
{
    /// <summary>All of them.</summary>
    public static IReadOnlyList<DeviceDefinition> All { get; } = [MultiSensor6.CatalogEntry];
}
