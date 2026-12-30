using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Configuration;

namespace CL.DeviceProtocols.Protocols.Zigbee.Library;

/// <summary>Which language a stick speaks.</summary>
public enum ZigbeeStickKind
{
    /// <summary>It is found out.</summary>
    Automatic,
    /// <summary>Silicon Labs, with the firmware EmberZNet.</summary>
    Ember,
    /// <summary>Texas Instruments, with the firmware Z-Stack.</summary>
    ZStack,
}

/// <summary>What can be set for a Zigbee network, in the part <c>zigbee</c> of its configuration. The defaults are fine for most.</summary>
public sealed class ZigbeeOptions
{
    /// <summary>Which language the stick speaks.</summary>
    [ConfigField(Label = "Kind of stick", Description = "The maker of the chip in the stick. It is found out when this is automatic; to set it makes the start some seconds faster.", Group = "Stick", Order = 20)]
    public ZigbeeStickKind Stick { get; set; }

    /// <summary>The speed of the serial port, or 0 to find it out.</summary>
    [ConfigField(Label = "Baud rate", Description = "The speed of the serial port. 0 finds it out: 115200 for most, 460800 for some new ones.", Group = "Stick", Order = 21)]
    public int BaudRate { get; set; }

    /// <summary>Whether the stick uses RTS and CTS. Only matters when <see cref="BaudRate"/> is set.</summary>
    [ConfigField(Label = "Hardware flow control", Description = "Whether the stick uses RTS and CTS. Only matters when the baud rate is set.", Group = "Stick", Order = 22)]
    public bool HardwareFlowControl { get; set; }

    /// <summary>The channel, 11 to 26, or 0 for the one that the network has. Another one than now moves the whole network.</summary>
    [ConfigField(Label = "Channel", Description = "11 to 26, or 0 to leave it as it is. A change moves all devices; those that sleep follow within hours, and a few must be added again. 15, 20 and 25 are the farthest from Wi-Fi.", Group = "Radio", Order = 25)]
    public int Channel { get; set; }

    /// <summary>The strength of the radio in dBm, or 0 for that of the stick.</summary>
    [ConfigField(Label = "Transmit power (dBm)", Description = "The strength of the radio of the stick, -10 to 20. 0 leaves it as it is.", Group = "Radio", Order = 26)]
    public int TransmitPower { get; set; }

    /// <summary>Keep what is known about the devices between restarts.</summary>
    [ConfigField(Label = "Network cache", Description = "Store what was read from the devices between restarts.", Group = "Behaviour", Order = 30)]
    public bool UseCache { get; set; } = true;

    /// <summary>Ask the devices with a mains connection how they are after every connect.</summary>
    [ConfigField(Label = "Refresh on connect", Description = "Ask lamps, plugs and others that are always on how they are, after the start and after the stick was plugged in again.", Group = "Behaviour", Order = 31)]
    public bool RefreshOnConnect { get; set; } = true;

    /// <summary>Ask devices that were silent this many minutes whether they are there (0 turns that off).</summary>
    [ConfigField(Label = "Health check minutes", Description = "Ask a device that is always on whether it is there when nothing was heard from it for this long. 0 turns it off. One that sleeps counts as gone after 25 hours.", Group = "Behaviour", Order = 32)]
    public int HealthMinutes { get; set; } = 60;

    /// <summary>How long to wait for the answer of a device, in milliseconds.</summary>
    [ConfigField(Label = "Answer timeout (ms)", Group = "Timeouts", Order = 40)]
    public int ResponseTimeoutMs { get; set; } = 10_000;

    /// <summary>
    /// Whether the network that a stick brings along may be replaced by the one of this folder, or by a new one. Never stored: only a person can say it, each time.
    /// </summary>
    internal bool ReplaceNetwork { get; set; }

    internal IEnumerable<ConfigFieldError> Check(string path)
    {
        if (Channel is not 0 and (< ZigbeeIds.FirstChannel or > ZigbeeIds.LastChannel)) yield return new($"{path}.channel", "The channel must be between 11 and 26, or 0.");
        if (BaudRate is not 0 and (< 9600 or > 3_000_000)) yield return new($"{path}.baudRate", "The baud rate must be between 9600 and 3000000, or 0.");
        if (TransmitPower is < -10 or > 20) yield return new($"{path}.transmitPower", "The transmit power must be between -10 and 20 dBm.");
        if (HealthMinutes is < 0 or > 10_080) yield return new($"{path}.healthMinutes", "The health check must be between 0 and 10080 minutes.");
        if (ResponseTimeoutMs is < 1000 or > 60_000) yield return new($"{path}.responseTimeoutMs", "The answer timeout must be between 1000 and 60000 ms.");
    }
}
