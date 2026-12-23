namespace CL.ZWave.Devices.Wintop;

/// <summary>The devices of Wintop.</summary>
public static class WintopDevices
{
    /// <summary>All of them.</summary>
    public static IReadOnlyList<DeviceDefinition> All { get; } = [MiniKeypadRfid.CatalogEntry];
}
