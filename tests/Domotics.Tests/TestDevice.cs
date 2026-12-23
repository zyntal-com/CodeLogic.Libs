using CL.Domotics.Protocols.ZWave.Devices;

namespace Domotics.Tests;

/// <summary>Base of the made-up devices in tests: manufacturer 0x1234.</summary>
internal class TestDevice : Device
{
    public override DeviceInfo Info { get; } = new() { Id = "test/device", Manufacturer = "Test", Name = "Device" };

    public static IReadOnlyList<DeviceDefinition> For(Func<DeviceHandler> create, ushort manufacturer = 0x1234) =>
        [new DeviceDefinition("Test device", [new DeviceMatch(manufacturer)], create)];
}

internal sealed class TestSettings : DeviceSettings
{
    public TestSettings(params DeviceSetting[] settings)
    {
        foreach (var s in settings) Add(s);
    }
}
