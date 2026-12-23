namespace CL.Domotics.Devices;

/// <summary>Where the data of the classes comes from.</summary>
internal static class Sources
{
    private const string ZWaveJsVersion = "15.34.1";

    /// <summary>A file of the zwave-js device database.</summary>
    /// <param name="file">The file, e.g. <c>0x010f/fgs-223.json</c>.</param>
    public static DeviceSource ZWaveJs(string file) => new("zwave-js device database")
    {
        Version = ZWaveJsVersion, File = file, License = "MIT",
        Url = $"https://github.com/zwave-js/zwave-js/blob/v{ZWaveJsVersion}/packages/config/config/devices/{file}",
    };
}
