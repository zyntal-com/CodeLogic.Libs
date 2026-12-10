using CodeLogic.Core.Configuration;

namespace CL.Zwave.Library;

/// <summary>
/// Configuration of <c>CL.Zwave</c>, serialized to / from <c>config.zwave.json</c>. Network keys are not part of it:
/// they live in <c>keys.json</c> in the library's data directory (see <see cref="ZwaveKeyStore"/>).
/// </summary>
/// <example>
/// <code>
/// { "enabled": true, "port": "COM3" }
/// { "enabled": true, "tcpHost": "192.168.1.20", "tcpPort": 6638 }
/// </code>
/// </example>
[ConfigSection("zwave")]
public sealed class ZwaveConfig : ConfigModelBase
{
    /// <summary>Master switch.</summary>
    [ConfigField(Label = "Enabled", Description = "Turn the Z-Wave controller on or off.", Group = "General", Order = 0)]
    public bool Enabled { get; set; } = true;

    /// <summary>Serial port of the Z-Wave stick (COM3, /dev/ttyUSB0, /dev/serial/by-id/...). Empty when TCP is used.</summary>
    [ConfigField(Label = "Serial port", Description = "Serial port of the Z-Wave controller.", Group = "Connection", Order = 10)]
    public string Port { get; set; } = "";

    /// <summary>Host of a serial-over-TCP bridge (ser2net, ESPHome). Used when <see cref="Port"/> is empty.</summary>
    [ConfigField(Label = "TCP host", Description = "Host of a serial-over-TCP bridge, instead of a local port.", Group = "Connection", Order = 11)]
    public string TcpHost { get; set; } = "";

    /// <summary>Port of the serial-over-TCP bridge.</summary>
    [ConfigField(Label = "TCP port", Group = "Connection", Order = 12)]
    public int TcpPort { get; set; } = 6638;

    /// <summary>Interview nodes that are not ready yet when the library starts.</summary>
    [ConfigField(Label = "Interview on start", Description = "Interview new or unfinished nodes after start-up.", Group = "Behaviour", Order = 20)]
    public bool InterviewOnStart { get; set; } = true;

    /// <summary>Keep the interview results in the data directory so restarts do not re-interview the network.</summary>
    [ConfigField(Label = "Network cache", Description = "Store interview results between restarts.", Group = "Behaviour", Order = 21)]
    public bool UseCache { get; set; } = true;

    /// <summary>How long to wait for a node's report, in milliseconds (zwave-js <c>timeouts.report</c>).</summary>
    [ConfigField(Label = "Report timeout (ms)", Group = "Timeouts", Order = 30)]
    public int ReportTimeoutMs { get; set; } = 1000;

    /// <summary>Attempts when a node does not acknowledge (zwave-js <c>attempts.sendData</c>).</summary>
    [ConfigField(Label = "Send attempts", Group = "Timeouts", Order = 31)]
    public int SendAttempts { get; set; } = 3;

    /// <summary>Seconds between attempts to reach the controller when it is missing or was unplugged.</summary>
    [ConfigField(Label = "Reconnect interval (s)", Group = "Timeouts", Order = 32)]
    public int ReconnectSeconds { get; set; } = 10;

    /// <summary>Whether a serial port or a TCP host is set.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Port) || !string.IsNullOrWhiteSpace(TcpHost);

    /// <summary>Checks the settings.</summary>
    public override ConfigValidationResult Validate()
    {
        if (!Enabled) return ConfigValidationResult.Valid();
        List<ConfigFieldError> errors = [];
        // No port and no host is allowed: the library then stays idle until one is configured.
        if (string.IsNullOrWhiteSpace(Port) && !string.IsNullOrWhiteSpace(TcpHost) && TcpPort is < 1 or > 65535)
            errors.Add(new("tcpPort", "The TCP port must be between 1 and 65535."));
        if (ReportTimeoutMs is < 100 or > 60_000) errors.Add(new("reportTimeoutMs", "The report timeout must be between 100 and 60000 ms."));
        if (SendAttempts is < 1 or > 5) errors.Add(new("sendAttempts", "Send attempts must be between 1 and 5."));
        if (ReconnectSeconds is < 1 or > 3600) errors.Add(new("reconnectSeconds", "The reconnect interval must be between 1 and 3600 seconds."));
        return errors.Count == 0 ? ConfigValidationResult.Valid() : ConfigValidationResult.Invalid(errors);
    }
}
