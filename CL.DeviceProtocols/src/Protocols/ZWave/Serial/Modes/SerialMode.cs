namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>Which application on the Z-Wave module answers on the serial port.</summary>
/// <remarks>zwave-js <c>DriverMode</c> and <c>ZWaveSerialMode</c>.</remarks>
public enum SerialMode
{
    /// <summary>Not known: not connected, not detected yet, or nothing answers.</summary>
    Unknown,

    /// <summary>The normal controller firmware.</summary>
    SerialApi,

    /// <summary>The Gecko bootloader of 700/800-series modules: only a firmware can be uploaded.</summary>
    Bootloader,

    /// <summary>The command line of an end device firmware. The module is not a controller.</summary>
    Cli,
}

/// <summary>What to do with a controller that is in its bootloader when the driver starts.</summary>
/// <remarks>zwave-js driver option <c>bootloaderMode</c>.</remarks>
public enum BootloaderMode
{
    /// <summary>Try to run the application. If the controller stays in the bootloader, starting fails.</summary>
    Recover,

    /// <summary>
    /// Try to run the application. If the controller stays in the bootloader, the driver starts in bootloader mode, where
    /// a firmware can be uploaded and every other command fails.
    /// </summary>
    Allow,

    /// <summary>Stay in the bootloader, also after a firmware upload.</summary>
    Stay,
}
