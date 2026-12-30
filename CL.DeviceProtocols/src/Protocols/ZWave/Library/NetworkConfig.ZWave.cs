using CodeLogic.Core.Configuration;

namespace CL.DeviceProtocols;

public sealed partial class NetworkConfig
{
    /// <summary>Settings that only Z-Wave has. Not needed for other protocols.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("zwave")]
    [ConfigField(Label = "Z-Wave", Group = "Z-Wave", Order = 50)]
    public Protocols.ZWave.Library.ZWaveOptions ZWave { get; set; } = new();
}
