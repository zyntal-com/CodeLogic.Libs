using CL.DeviceProtocols;
using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace DeviceProtocols.Tests;

/// <summary>Base of the made-up devices in tests: manufacturer 0x1234.</summary>
internal class TestDevice : Device
{
    public TestDevice() { }
    public TestDevice(ZWavePart part) => Protocols = [part];

    public override DeviceInfo Info { get; } = new() { Id = "test/device", Vendor = new Vendor("Test"), Name = "Device" };
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [];

    public static Func<IReadOnlyList<DeviceEntry>> For(Func<Device> create, ushort manufacturer = 0x1234)
    {
        IReadOnlyList<DeviceEntry> all = [new DeviceEntry("test/device", "Test device", create, new ZWaveConnection([new(manufacturer)]))];
        return () => all;
    }

    /// <summary>A device that is only special in Z-Wave.</summary>
    public static Func<IReadOnlyList<DeviceEntry>> ForPart(Func<ZWavePart> create, ushort manufacturer = 0x1234) => For(() => new TestDevice(create()), manufacturer);
}

internal sealed class TestSettings : DeviceSettings
{
    public TestSettings(params DeviceSetting[] settings)
    {
        foreach (var s in settings) Add(s);
    }
}
