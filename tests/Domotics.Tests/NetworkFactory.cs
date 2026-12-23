using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Library;
using CodeLogic.Core.Events;

namespace Domotics.Tests;

/// <summary>Z-Wave networks for tests, and shortcuts by node ID.</summary>
internal static class NetworkFactory
{
    /// <summary>A quiet network: nothing happens in the background.</summary>
    public static ZWaveNetwork Create(string root, string name = "House", IEventBus? events = null, IReadOnlyList<DeviceEntry>? catalog = null, Action<ZWaveOptions>? options = null,
        bool devicesFile = false, int reconnectSeconds = 10)
    {
        var config = new NetworkConfig { Name = name, Port = "mock", ReconnectSeconds = reconnectSeconds };
        (config.ZWave.InterviewOnStart, config.ZWave.HealthMinutes, config.ZWave.RefreshStaleValues, config.ZWave.AdvertiseNodeInformation) = (false, 0, false, false);
        options?.Invoke(config.ZWave);
        var objects = new CL.Domotics.Home.HomeObjects();
        objects.Load(Path.Combine(root, CL.Domotics.Home.HomeObjects.FileName));
        var setup = new NetworkSetup(name, root) { Events = events, Objects = objects, DevicesFile = devicesFile, Catalog = () => catalog ?? CL.Domotics.Devices.Catalog.All };
        return new ZWaveNetwork(config, setup, ZWaveKeyStore.LoadOrCreate(Path.Combine(root, ZWaveKeyStore.FileName)).ValueOrThrow());
    }

    public static ushort Id(this Device device) => Assert.IsType<ZWaveLink>(device.Link).Node.Id;
}
