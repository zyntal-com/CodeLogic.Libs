using CodeLogic.Core.Configuration;

namespace CL.DeviceProtocols;

public sealed partial class NetworkConfig
{
    /// <summary>Settings that only Zigbee has. Not needed for other protocols.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("zigbee")]
    [ConfigField(Label = "Zigbee", Group = "Zigbee", Order = 51)]
    public Protocols.Zigbee.Library.ZigbeeOptions Zigbee { get; set; } = new();
}
