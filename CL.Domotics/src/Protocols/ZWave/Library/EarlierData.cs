using CL.Domotics.Home;
using CodeLogic.Core.Logging;

namespace CL.Domotics.Protocols.ZWave.Library;

/// <summary>
/// Takes over the network keys, the cache, the names and the objects of the home from the library CL.ZWave, which this one replaces. Without its keys, devices
/// that were added securely would have to be added again. Everything is copied, and only where nothing is yet: the originals stay as they are.
/// </summary>
internal static class EarlierData
{
    /// <summary>Copies the folder of each network that has the name of a controller there.</summary>
    /// <param name="networks">The networks.</param>
    /// <param name="dataDirectory">The data directory of this library: .../Libraries/CL.Domotics/data.</param>
    /// <param name="log">The log.</param>
    public static void TakeOver(IReadOnlyList<NetworkConfig> networks, string dataDirectory, ILogger log)
    {
        try
        {
            var data = new DirectoryInfo(Path.GetFullPath(dataDirectory));
            if (data.Parent?.Parent is not { } libraries) return;
            var earlier = Path.Combine(libraries.FullName, "CL.ZWave", data.Name);
            if (!Directory.Exists(earlier)) return;
            var controllers = Directory.GetDirectories(earlier).Where(d => File.Exists(Path.Combine(d, ZWaveKeyStore.FileName))).Select(d => Path.GetFileName(d)!).ToList();
            var taken = false;
            foreach (var n in networks)
            {
                var folder = Path.Combine(data.FullName, n.Name);
                if (File.Exists(Path.Combine(folder, ZWaveKeyStore.FileName))) continue; // it has keys of its own
                if (controllers.Find(c => c.Equals(n.Name, StringComparison.OrdinalIgnoreCase)) is not { } from)
                {
                    if (controllers.Count > 0)
                        log.Warning($"Z-Wave {n.Name}: gets new network keys. There are keys of CL.ZWave for {string.Join(", ", controllers)}: to use them, stop, delete the folder {folder}, and give the network that name");
                    continue;
                }
                Directory.CreateDirectory(folder);
                foreach (var file in Directory.GetFiles(Path.Combine(earlier, from), "*.json").Where(f => Path.GetFileName(f) != Network.DevicesFileName))
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: false);
                log.Info($"Z-Wave {n.Name}: the keys, the cache and the names of CL.ZWave were copied");
                taken = true;
            }
            var objects = Path.Combine(earlier, HomeObjects.FileName);
            if (taken && File.Exists(objects) && !File.Exists(Path.Combine(data.FullName, HomeObjects.FileName))) File.Copy(objects, Path.Combine(data.FullName, HomeObjects.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("Z-Wave: the data of CL.ZWave could not be copied", ex);
            throw new InvalidOperationException($"The network keys of CL.ZWave could not be copied: {ex.Message}. Nothing was started, so that no new keys are made.", ex);
        }
    }
}
