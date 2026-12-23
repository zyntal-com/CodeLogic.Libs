using CL.Domotics.Protocols.ZWave.Library;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave;

/// <summary>Z-Wave: 500, 700 and 800 series sticks, with Security S2 and S0. A port of zwave-js.</summary>
public sealed partial class ZWaveSupport : IProtocol
{
    /// <inheritdoc/>
    public string Name => ProtocolNames.ZWave;

    /// <inheritdoc/>
    public string Label => "Z-Wave";

    /// <inheritdoc/>
    public IEnumerable<ConfigFieldError> Check(NetworkConfig config, string path)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.ZWave.Check($"{path}.zwave");
    }

    /// <inheritdoc/>
    public object? SectionOf(NetworkConfig config) => config?.ZWave;

    /// <inheritdoc/>
    public void Prepare(IReadOnlyList<NetworkConfig> networks, string dataDirectory, ILogger log) => EarlierData.TakeOver(networks, dataDirectory, log);

    /// <inheritdoc/>
    public Result<Network> Create(NetworkConfig config, NetworkSetup setup, string logsDirectory)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(setup);
        var keys = ZWaveKeyStore.LoadOrCreate(Path.Combine(setup.DataDirectory, ZWaveKeyStore.FileName));
        return keys.IsFailure ? keys.Error! : new ZWaveNetwork(config, setup, keys.Value!, logsDirectory);
    }
}
