using CL.Domotics.Protocols.ZWave.Cc.Management;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>
/// A device that no class knows. It works as the Z-Wave specification says; its settings are the configuration parameters
/// that it told about itself, and its view is made from its values.
/// </summary>
public class GenericDevice : Device
{
    /// <summary>For <c>ZWaveDriverOptions.DefaultDevice</c>.</summary>
    public static DeviceDefinition CatalogEntry { get; } = new("Generic device", [], () => new GenericDevice());

    /// <inheritdoc/>
    public override DeviceInfo Info => new()
    {
        Name = $"Node {Node.Id}",
        Description = DeviceId.Of(Node) is { } id ? $"Unknown device {id}" : null,
    };
}
