using System.Text.RegularExpressions;
using CodeLogic.Core.Configuration;

namespace CL.Domotics.Protocols.ZWave.Library;

/// <summary>
/// Configuration of <c>CL.Domotics</c>, serialized to / from <c>config.zwave.json</c>: one entry per Z-Wave controller
/// (stick or serial-over-TCP bridge). Network keys are not part of it: each controller keeps them in
/// <c>&lt;name&gt;/keys.json</c> in the library's data directory (see <see cref="ZWaveKeyStore"/>).
/// </summary>
/// <example>
/// <code>
/// {
///   "enabled": true,
///   "defaultController": "House",
///   "controllers": [
///     { "name": "House",  "port": "COM3" },
///     { "name": "Garage", "tcpHost": "192.168.1.20", "tcpPort": 6638 }
///   ]
/// }
/// </code>
/// </example>
[ConfigSection("zwave")]
public sealed partial class ZWaveConfig : ConfigModelBase
{
    /// <summary>Master switch for every controller.</summary>
    [ConfigField(Label = "Enabled", Description = "Turn all Z-Wave controllers on or off.", Group = "General", Order = 0)]
    public bool Enabled { get; set; } = true;

    /// <summary>The controller used when no name is given. Empty: the first enabled controller.</summary>
    [ConfigField(Label = "Default controller", Description = "Controller used when no name is given.", Group = "General", Order = 1)]
    public string DefaultController { get; set; } = "";

    /// <summary>
    /// Ask nuget.org at every start whether there is a newer version of the package with the devices, and tell it in the log and with
    /// <see cref="ZWaveNewDevicesEvent"/>. Nothing is downloaded or changed.
    /// </summary>
    [ConfigField(Label = "Check for new devices", Description = "Ask nuget.org at every start whether a newer version of the device package exists. It is only told, not installed.", Group = "General", Order = 2)]
    public bool CheckForNewDevices { get; set; }

    /// <summary>The controllers. Each is its own Z-Wave network with its own keys and cache.</summary>
    [ConfigField(Label = "Controllers", Group = "Controllers", Order = 10)]
    public List<ZWaveControllerConfig> Controllers { get; set; } = [new() { Name = "Default" }];

    /// <summary>Enabled controllers (none when the library is disabled).</summary>
    public IEnumerable<ZWaveControllerConfig> EnabledControllers => Enabled ? Controllers.Where(c => c is { Enabled: true }) : [];

    /// <summary>Checks the settings.</summary>
    public override ConfigValidationResult Validate()
    {
        if (!Enabled) return ConfigValidationResult.Valid();
        List<ConfigFieldError> errors = [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Controllers.Count; i++)
        {
            var c = Controllers[i];
            var path = $"controllers[{i}]";
            if (c is null)
            {
                errors.Add(new(path, "Controller settings are missing."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(c.Name) || !NamePattern().IsMatch(c.Name))
                errors.Add(new($"{path}.name", "The name must be 1-40 letters, digits, '-' or '_' (it is also a folder name)."));
            else if (!names.Add(c.Name))
                errors.Add(new($"{path}.name", $"The name '{c.Name}' is used twice."));
            if (!c.Enabled) continue;
            errors.AddRange(c.Validate(path));
            if (c.Endpoint is { } ep && !endpoints.Add(ep))
                errors.Add(new(path, $"Two controllers use {ep}."));
        }
        if (!string.IsNullOrWhiteSpace(DefaultController) && !names.Contains(DefaultController))
            errors.Add(new("defaultController", $"Default controller '{DefaultController}' is not configured."));
        return errors.Count == 0 ? ConfigValidationResult.Valid() : ConfigValidationResult.Invalid(errors);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex NamePattern();
}

/// <summary>One Z-Wave controller: a USB stick on a serial port, or a serial-over-TCP bridge.</summary>
public sealed class ZWaveControllerConfig
{
    /// <summary>Name used in code, events and logs, and as the folder for its keys and cache.</summary>
    [ConfigField(Label = "Name", Description = "Name of the controller (letters, digits, '-' and '_').", Order = 0)]
    public string Name { get; set; } = "";

    /// <summary>Whether this controller is used.</summary>
    [ConfigField(Label = "Enabled", Order = 1)]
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

    /// <summary>Interview nodes that are not ready yet when the controller starts.</summary>
    [ConfigField(Label = "Interview on start", Description = "Interview new or unfinished nodes after start-up.", Group = "Behaviour", Order = 20)]
    public bool InterviewOnStart { get; set; } = true;

    /// <summary>Interview every node again after each start, not only new or unfinished ones.</summary>
    [ConfigField(Label = "Re-interview on start", Description = "Interview every node from scratch after start-up, so supported CCs, versions and capabilities are read again. Slow, and sleeping nodes wait for their wake-up. Replaces the refresh after connect.", Group = "Behaviour", Order = 23)]
    public bool ReinterviewOnStart { get; set; }

    /// <summary>Leave battery devices out of the interview and re-interview at start-up.</summary>
    [ConfigField(Label = "Skip battery devices on start", Description = "The start-up interview and re-interview leave out battery devices that sleep, so nothing waits for them to wake up. Interview them later by hand.", Group = "Behaviour", Order = 24)]
    public bool SkipSleepingOnStart { get; set; }

    /// <summary>Ping nodes that were silent this many minutes (0 turns health checks off).</summary>
    [ConfigField(Label = "Health check minutes", Description = "Ping a node that can be reached when nothing was heard from it for this long, so a dead node is noticed. 0 turns it off. Dead nodes are pinged again with back-off.", Group = "Behaviour", Order = 27)]
    public int HealthMinutes { get; set; } = 60;

    /// <summary>Read battery (after 7 days), meter, sensor and notification values (after 6 hours) that were not reported for that long.</summary>
    [ConfigField(Label = "Refresh stale values", Description = "Read battery, meter, sensor and notification values again when a node has not reported them for days or hours. Battery devices are read when they wake up.", Group = "Behaviour", Order = 28)]
    public bool RefreshStaleValues { get; set; } = true;

    /// <summary>Tell the controller at every connect which node information to show to other nodes.</summary>
    [ConfigField(Label = "Advertise node information", Description = "Set the controller's node information (what other nodes see) at every connect. The stick uses it after its next restart.", Group = "Behaviour", Order = 29)]
    public bool AdvertiseNodeInformation { get; set; } = true;

    /// <summary>Read values at the intervals devices ask for (<c>DeviceHandler.Polls</c>), for devices that do not report them.</summary>
    [ConfigField(Label = "Polling", Description = "Read the values that devices ask to poll at their interval. Values that were updated within the interval are skipped, and battery devices are never polled.", Group = "Behaviour", Order = 25)]
    public bool Polling { get; set; }

    /// <summary>The most values read per minute by polling.</summary>
    [ConfigField(Label = "Polls per minute", Description = "The most values polling reads per minute, to protect the radio.", Group = "Behaviour", Order = 26)]
    public int PollsPerMinute { get; set; } = 6;

    /// <summary>Add the stored status and code of the user to notification events that name one, e.g. an unlock at the keypad.</summary>
    [ConfigField(Label = "User codes in notifications", Description = "Notification events that name a user (e.g. an unlock at the keypad) also carry the user's status and code. Codes are secrets: leave this off unless an application needs them.", Group = "Behaviour", Order = 34)]
    public bool LookupUserIdInNotificationEvents { get; set; }

    /// <summary>Read the values of the nodes again after every connect, so cached or stale values are confirmed.</summary>
    [ConfigField(Label = "Refresh on connect", Description = "Read the changing values of every node after start-up and after the stick was reconnected. Sleeping nodes are read when they wake up.", Group = "Behaviour", Order = 22)]
    public bool RefreshOnConnect { get; set; } = true;

    /// <summary>Keep the interview results in the data directory so restarts do not re-interview the network.</summary>
    [ConfigField(Label = "Network cache", Description = "Store interview results between restarts.", Group = "Behaviour", Order = 21)]
    public bool UseCache { get; set; } = true;

    /// <summary>
    /// Write what every device is, its settings, functions and views to <c>devices.json</c> in the controller's data directory, for
    /// applications that read JSON. Without live values, and without codes, tags or keys.
    /// </summary>
    [ConfigField(Label = "Devices file", Description = "Write devices.json with what every device is, its settings, functions and views, for other applications. It is written at every connect and when a device changes. It holds no live values and no codes.", Group = "Behaviour", Order = 36)]
    public bool DevicesFile { get; set; }

    /// <summary>How long to wait for a node's report, in milliseconds (zwave-js <c>timeouts.report</c>).</summary>
    [ConfigField(Label = "Report timeout (ms)", Group = "Timeouts", Order = 30)]
    public int ReportTimeoutMs { get; set; } = 1000;

    /// <summary>Attempts when a node does not acknowledge (zwave-js <c>attempts.sendData</c>).</summary>
    [ConfigField(Label = "Send attempts", Group = "Timeouts", Order = 31)]
    public int SendAttempts { get; set; } = 3;

    /// <summary>Seconds between attempts to reach the controller when it is missing or was unplugged.</summary>
    [ConfigField(Label = "Reconnect interval (s)", Group = "Timeouts", Order = 32)]
    public int ReconnectSeconds { get; set; } = 10;

    /// <summary>
    /// What to do with a 700/800-series stick that is in its bootloader: <c>recover</c> starts its firmware and fails when
    /// that is not possible, <c>allow</c> then connects in bootloader mode so a firmware can be flashed
    /// (<see cref="ZWaveController.UpdateControllerFirmwareAsync(string, byte[], IProgress{CL.Domotics.Protocols.ZWave.Driver.ControllerFirmwareUpdateProgress}?, CancellationToken)"/>),
    /// <c>stay</c> never leaves the bootloader on its own (zwave-js <c>bootloaderMode</c>).
    /// </summary>
    [ConfigField(Label = "Bootloader mode", Description = "When the stick is in its bootloader: 'recover' starts its firmware, 'allow' does the same but also connects when there is no working firmware so one can be flashed, 'stay' stays in the bootloader.", Group = "Behaviour", Order = 35)]
    public Serial.Modes.BootloaderMode BootloaderMode { get; set; } = Serial.Modes.BootloaderMode.Recover;

    /// <summary>
    /// Write every serial frame and node command, decoded, to <c>zwave-serial-&lt;name&gt;.log</c> in the library's
    /// logs folder (10 MB per file, 5 rolled files). For diagnosing devices; the log holds user codes and tags in
    /// clear text.
    /// </summary>
    [ConfigField(Label = "Serial log file", Group = "Diagnostics", Order = 40)]
    public bool SerialLog { get; set; }

    /// <summary>Whether a serial port or a TCP host is set.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Port) || !string.IsNullOrWhiteSpace(TcpHost);

    /// <summary>The port or <c>tcp://host:port</c>, or null when not configured.</summary>
    public string? Endpoint => !string.IsNullOrWhiteSpace(Port) ? Port.Trim()
        : !string.IsNullOrWhiteSpace(TcpHost) ? $"tcp://{TcpHost.Trim()}:{TcpPort}" : null;

    /// <summary>Checks the settings of this controller; field paths start with <paramref name="path"/>.</summary>
    public IEnumerable<ConfigFieldError> Validate(string path)
    {
        // No port and no host is allowed: the controller then stays idle until one is configured.
        if (string.IsNullOrWhiteSpace(Port) && !string.IsNullOrWhiteSpace(TcpHost) && TcpPort is < 1 or > 65535)
            yield return new($"{path}.tcpPort", "The TCP port must be between 1 and 65535.");
        if (ReportTimeoutMs is < 100 or > 60_000) yield return new($"{path}.reportTimeoutMs", "The report timeout must be between 100 and 60000 ms.");
        if (SendAttempts is < 1 or > 5) yield return new($"{path}.sendAttempts", "Send attempts must be between 1 and 5.");
        if (ReconnectSeconds is < 1 or > 3600) yield return new($"{path}.reconnectSeconds", "The reconnect interval must be between 1 and 3600 seconds.");
    }
}
