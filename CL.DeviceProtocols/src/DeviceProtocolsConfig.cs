using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CodeLogic.Core.Configuration;

namespace CL.DeviceProtocols;

/// <summary>
/// The configuration, in <c>config.deviceprotocols.json</c>: one entry for each network. Keys are not part of it: each network keeps them in its
/// own folder in the data directory.
/// </summary>
/// <example>
/// <code>
/// {
///   "enabled": true,
///   "networks": [
///     { "name": "House",  "protocol": "zwave", "port": "COM3" },
///     { "name": "Garage", "protocol": "zigbee", "tcpHost": "192.168.1.20", "tcpPort": 6638 }
///   ]
/// }
/// </code>
/// </example>
[ConfigSection("deviceprotocols")]
public sealed partial class DeviceProtocolsConfig : ConfigModelBase
{
    /// <summary>Master switch for all networks.</summary>
    [ConfigField(Label = "Enabled", Description = "Turn all networks on or off.", Group = "General", Order = 0)]
    public bool Enabled { get; set; } = true;

    /// <summary>Ask nuget.org at every start whether there is a newer version of the package with the devices, and tell it. Nothing is downloaded or changed.</summary>
    [ConfigField(Label = "Check for new devices", Description = "Ask nuget.org at every start whether a newer version of the device package exists. It is only told, not installed.", Group = "General", Order = 1)]
    public bool CheckForNewDevices { get; set; }

    /// <summary>The networks.</summary>
    [ConfigField(Label = "Networks", Group = "Networks", Order = 10)]
    public List<NetworkConfig> Networks { get; set; } = [new() { Name = "Home" }];

    /// <summary>The networks that are used; none when the library is disabled.</summary>
    [JsonIgnore]
    public IEnumerable<NetworkConfig> EnabledNetworks => Enabled ? Networks.Where(n => n is { Enabled: true }) : [];

    /// <summary>Checks the settings that all protocols have. The library checks the others.</summary>
    public override ConfigValidationResult Validate()
    {
        if (!Enabled) return ConfigValidationResult.Valid();
        List<ConfigFieldError> errors = [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var connections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Networks.Count; i++)
        {
            var path = $"networks[{i}]";
            if (Networks[i] is not { } n)
            {
                errors.Add(new(path, "The settings of the network are missing."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(n.Name) || !NamePattern().IsMatch(n.Name)) errors.Add(new($"{path}.name", "The name must be 1-40 letters, digits, '-' or '_' (it is also a folder name)."));
            else if (!names.Add(n.Name)) errors.Add(new($"{path}.name", $"The name '{n.Name}' is used twice."));
            if (!n.Enabled) continue;
            // No port and no host is allowed: the network then stays off until one is set.
            if (string.IsNullOrWhiteSpace(n.Port) && !string.IsNullOrWhiteSpace(n.TcpHost) && n.TcpPort is < 1 or > 65535) errors.Add(new($"{path}.tcpPort", "The TCP port must be between 1 and 65535."));
            if (n.ReconnectSeconds is < 1 or > 3600) errors.Add(new($"{path}.reconnectSeconds", "The reconnect interval must be between 1 and 3600 seconds."));
            if (n.Connection is { } c && !connections.Add(c)) errors.Add(new(path, $"Two networks use {c}."));
        }
        return errors.Count == 0 ? ConfigValidationResult.Valid() : ConfigValidationResult.Invalid(errors);
    }

    internal static bool IsName(string name) => NamePattern().IsMatch(name);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex NamePattern();
}

/// <summary>One network: a stick on a serial port or a bridge in the local network, and the protocol it speaks.</summary>
/// <remarks>Settings that only one protocol has are in a part of their own, which its folder adds.</remarks>
public sealed partial class NetworkConfig
{
    /// <summary>Its name in code, events and logs, and of its folder.</summary>
    [ConfigField(Label = "Name", Description = "Name of the network (letters, digits, '-' and '_').", Order = 0)]
    public string Name { get; set; } = "";

    /// <summary>What it speaks, one of <see cref="ProtocolNames"/>.</summary>
    [ConfigField(Label = "Protocol", Description = "What the network speaks: zwave or zigbee.", Order = 1)]
    public string Protocol { get; set; } = ProtocolNames.ZWave;

    /// <summary>Whether it is used.</summary>
    [ConfigField(Label = "Enabled", Order = 2)]
    public bool Enabled { get; set; } = true;

    /// <summary>Serial port of the stick (COM3, /dev/ttyUSB0, /dev/serial/by-id/...). Empty when TCP is used.</summary>
    [ConfigField(Label = "Serial port", Description = "Serial port of the stick.", Group = "Connection", Order = 10)]
    public string Port { get; set; } = "";

    /// <summary>Host of a serial-over-TCP bridge (ser2net, ESPHome). Used when <see cref="Port"/> is empty.</summary>
    [ConfigField(Label = "TCP host", Description = "Host of a serial-over-TCP bridge, instead of a local port.", Group = "Connection", Order = 11)]
    public string TcpHost { get; set; } = "";

    /// <summary>Port of the serial-over-TCP bridge.</summary>
    [ConfigField(Label = "TCP port", Group = "Connection", Order = 12)]
    public int TcpPort { get; set; } = 6638;

    /// <summary>Seconds between attempts to connect when the stick is missing or was unplugged.</summary>
    [ConfigField(Label = "Reconnect interval (s)", Group = "Connection", Order = 13)]
    public int ReconnectSeconds { get; set; } = 10;

    /// <summary>
    /// Keep <c>devices.json</c> up to date in the folder of the network: what every device is, its settings, functions and guides, for applications
    /// that read JSON. Without live values, and without codes, tags or keys.
    /// </summary>
    [ConfigField(Label = "Devices file", Description = "Write devices.json with what every device is, its settings, functions and guides, for other applications. It holds no live values and no codes.", Group = "General", Order = 20)]
    public bool DevicesFile { get; set; }

    /// <summary>The port or <c>tcp://host:port</c>, or null when neither is set.</summary>
    [JsonIgnore]
    public string? Connection => !string.IsNullOrWhiteSpace(Port) ? Port.Trim()
        : !string.IsNullOrWhiteSpace(TcpHost) ? $"tcp://{TcpHost.Trim()}:{TcpPort}" : null;
}
