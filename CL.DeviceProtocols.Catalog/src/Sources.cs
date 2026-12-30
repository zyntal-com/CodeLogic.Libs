namespace CL.DeviceProtocols.Catalog;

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

    private const string SmartThingsVersion = "4dedf80", DeconzVersion = "23fcd76", ZhaVersion = "2.5.1";

    /// <summary>A file of the drivers of SmartThings.</summary>
    /// <param name="file">The file in the repository.</param>
    public static DeviceSource SmartThings(string file) => new("SmartThings Edge Drivers")
    {
        Version = SmartThingsVersion, File = file, License = "Apache-2.0", Url = $"https://github.com/SmartThingsCommunity/SmartThingsEdgeDrivers/blob/{SmartThingsVersion}/{file}",
    };

    /// <summary>A file of deCONZ.</summary>
    /// <param name="file">The file in the repository.</param>
    public static DeviceSource Deconz(string file) => new("deCONZ REST plugin")
    {
        Version = DeconzVersion, File = file, License = "BSD-3-Clause", Url = $"https://github.com/dresden-elektronik/deconz-rest-plugin/blob/{DeconzVersion}/{file}",
    };

    /// <summary>A file of ZHA Device Handlers, the devices of Home Assistant.</summary>
    /// <param name="file">The file in the repository.</param>
    public static DeviceSource Zha(string file) => new("ZHA Device Handlers")
    {
        Version = ZhaVersion, File = file, License = "Apache-2.0", Url = $"https://github.com/zigpy/zha-device-handlers/blob/{ZhaVersion}/{file}",
    };
}
