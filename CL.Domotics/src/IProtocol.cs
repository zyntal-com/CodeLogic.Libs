using CodeLogic.Core.Configuration;

namespace CL.Domotics;

/// <summary>A protocol that the library can speak: it makes the networks that are configured for it.</summary>
public interface IProtocol
{
    /// <summary>Its name in the configuration, one of <see cref="ProtocolNames"/>.</summary>
    string Name { get; }

    /// <summary>Its name for people.</summary>
    string Label { get; }

    /// <summary>What is wrong with the settings of a network; empty when they are fine.</summary>
    /// <param name="config">The settings.</param>
    /// <param name="path">What the names of the fields start with.</param>
    IEnumerable<ConfigFieldError> Check(NetworkConfig config, string path);

    /// <summary>Called before the networks are made, e.g. to take over the data of an earlier program.</summary>
    /// <param name="networks">The networks of this protocol.</param>
    /// <param name="dataDirectory">The data directory of the library; each network has a folder in it.</param>
    /// <param name="log">The log.</param>
    void Prepare(IReadOnlyList<NetworkConfig> networks, string dataDirectory, CodeLogic.Core.Logging.ILogger log) { }

    /// <summary>Makes a network. It does not connect yet.</summary>
    /// <param name="config">Its settings, checked.</param>
    /// <param name="setup">What every network is made with.</param>
    /// <param name="logsDirectory">Where log files of its own go.</param>
    CodeLogic.Core.Results.Result<Network> Create(NetworkConfig config, NetworkSetup setup, string logsDirectory);
}
