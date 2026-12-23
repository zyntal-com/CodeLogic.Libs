using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Driver;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Library;

// The devices as plain data, for applications: as a method, and as a file that is kept up to date.
public sealed partial class ZWaveController
{
    /// <summary>The name of the file with the devices, in <see cref="DataDirectory"/>.</summary>
    public const string DevicesFileName = "devices.json";

    private static readonly TimeSpan DevicesFileDelay = TimeSpan.FromMilliseconds(500);
    private readonly SemaphoreSlim _devicesFileLock = new(1, 1);
    private int _devicesFileVersion;

    /// <summary>
    /// Every device of the network in plain data: what it is, its settings, functions and views. Without live values, and without
    /// codes, tags or keys.
    /// </summary>
    public Result<DevicesDescription> DescribeDevices() => _driver is { Identity: not null } d ? Describe(d) : NotConnected();

    /// <summary>
    /// Writes <see cref="DescribeDevices"/> to <see cref="DevicesFileName"/> now. With
    /// <see cref="ZWaveControllerConfig.DevicesFile"/> that happens by itself: at every connect, and when a device is added, removed
    /// or interviewed.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting for another write.</param>
    /// <returns>The path of the file.</returns>
    public async Task<Result<string>> SaveDevicesFileAsync(CancellationToken cancellationToken = default)
    {
        await _devicesFileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var devices = DescribeDevices();
            if (devices.IsFailure) return devices.Error!;
            Directory.CreateDirectory(DataDirectory);
            var path = Path.Combine(DataDirectory, DevicesFileName);
            var temp = path + ".tmp";
            // Readers see the old file or the new one, never half of one.
            await File.WriteAllTextAsync(temp, devices.Value!.ToJson(), cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(ZWaveErrors.DevicesFileFailed, $"The file with the devices could not be written: {ex.Message}");
        }
        finally
        {
            _devicesFileLock.Release();
        }
    }

    private DevicesDescription Describe(ZWaveDriver driver)
    {
        var list = new List<DeviceDescription>();
        foreach (var node in driver.Nodes.Values.Where(n => n.Id != driver.Context.OwnNodeId).OrderBy(n => n.Id))
        {
            try
            {
                list.Add(driver.GetDevice(node) is Device device
                    ? DeviceDescription.Of(device)
                    : new DeviceDescription(node.Id, null, node.Device?.DisplayName ?? $"Node {node.Id}") { Ready = node.IsReady, Sleeps = node.IsSleeping });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A device class with a mistake must not hide the other devices.
                _log.Error($"Z-Wave {Name}: node {node.Id} could not be described", ex);
                list.Add(new DeviceDescription(node.Id, null, $"Node {node.Id}") { Ready = node.IsReady, Sleeps = node.IsSleeping });
            }
        }
        return new DevicesDescription(DateTimeOffset.UtcNow, Name, list) { Objects = [.. Objects] };
    }

    private async Task WriteDevicesFileAsync()
    {
        try
        {
            var saved = await SaveDevicesFileAsync().ConfigureAwait(false);
            if (saved.IsFailure && saved.Error!.Code != ZWaveErrors.NotConnected) _log.Warning($"Z-Wave {Name}: {saved.Error.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The file is an extra: the network must work without it.
            _log.Error($"Z-Wave {Name}: the file with the devices could not be made", ex);
        }
    }

    // Several nodes often change at once: waits a moment, and writes the file once.
    private void DevicesChanged()
    {
        if (!Config.DevicesFile) return;
        var version = Interlocked.Increment(ref _devicesFileVersion);
        _ = Task.Run(async () =>
        {
            await Task.Delay(DevicesFileDelay).ConfigureAwait(false);
            if (version == Volatile.Read(ref _devicesFileVersion)) await WriteDevicesFileAsync().ConfigureAwait(false);
        });
    }
}
