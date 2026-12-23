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

    private const string ZigbeeHerdsmanVersion = "26.146.0";

    /// <summary>A file of zigbee-herdsman-converters, the devices of Zigbee2MQTT.</summary>
    /// <param name="file">The file, e.g. <c>ikea.ts</c>.</param>
    public static DeviceSource ZigbeeHerdsman(string file) => new("zigbee-herdsman-converters")
    {
        Version = ZigbeeHerdsmanVersion, File = file, License = "MIT",
        Url = $"https://github.com/Koenkk/zigbee-herdsman-converters/blob/v{ZigbeeHerdsmanVersion}/src/devices/{file}",
    };
}
