using CL.DeviceProtocols.Guides;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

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

    /// <summary>Makes a network. It does not connect yet.</summary>
    /// <param name="config">Its settings, checked.</param>
    /// <param name="setup">What every network is made with.</param>
    /// <param name="logsDirectory">Where log files of its own go.</param>
    Result<Network> Create(NetworkConfig config, NetworkSetup setup, string logsDirectory);

    /// <summary>The part of the settings that only this protocol has, or null. Its properties with a <see cref="ConfigFieldAttribute"/> are in <see cref="DeviceProtocolsLibrary.Options"/>.</summary>
    /// <param name="config">The settings of a network.</param>
    object? SectionOf(NetworkConfig config) => null;

    /// <summary>Whether it can ask a controller what it is (<see cref="ReadControllerAsync"/>), so that a guide can set it up.</summary>
    bool CanRead => false;

    /// <summary>Connects to a controller, asks what it is, and closes the connection again. Nothing may be changed.</summary>
    /// <param name="config">The port or host; it has no name yet.</param>
    /// <param name="catalog">The products, to find its name.</param>
    /// <param name="dataDirectory">The data directory of the library, to find what is known about its network from an earlier time.</param>
    /// <param name="cancellationToken">Stops asking.</param>
    Task<Result<FoundController>> ReadControllerAsync(NetworkConfig config, IReadOnlyList<DeviceEntry> catalog, string dataDirectory, CancellationToken cancellationToken) =>
        Task.FromResult<Result<FoundController>>(Error.Validation(DeviceProtocolsErrors.NotSupported, $"{Label} cannot look for a controller."));

    /// <summary>Asks what only this protocol needs before a network is made: keys, a region. What it writes goes into the folder of the network.</summary>
    /// <param name="guide">The guide that runs.</param>
    /// <param name="network">The network.</param>
    Task PrepareAsync(GuideContext guide, NewNetwork network) => Task.CompletedTask;
}
