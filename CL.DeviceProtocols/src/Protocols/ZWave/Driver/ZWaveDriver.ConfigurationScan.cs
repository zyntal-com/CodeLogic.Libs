using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>How far a parameter scan is.</summary>
/// <param name="Parameter">The parameter that is asked for.</param>
/// <param name="LastParameter">The last one that will be asked for.</param>
/// <param name="Found">Parameters found so far.</param>
public sealed record ConfigurationScanProgress(int Parameter, int LastParameter, int Found);

public sealed partial class ZWaveDriver
{
    /// <summary>
    /// Finds the configuration parameters of an old device by asking for each number (zwave-js
    /// <c>scanParametersLegacy</c>). Configuration version 1 and 2 cannot list their parameters; from version 3 the
    /// interview does that. Found parameters are stored as values that can be set.
    /// </summary>
    /// <remarks>
    /// A parameter that does not exist costs a report timeout, so a full scan takes several minutes. Only values are read;
    /// what they mean is in the manual. Parameters above 255 cannot be found this way. A battery device is kept awake; it
    /// has to be woken up first or the scan waits for its next wake-up.
    /// </remarks>
    /// <param name="nodeId">The node.</param>
    /// <param name="first">The first parameter to try.</param>
    /// <param name="last">The last parameter to try.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="progress">Told about every parameter.</param>
    /// <param name="cancellationToken">Stops the scan. What was found stays stored.</param>
    /// <returns>The parameters found with the size of their value in bytes.</returns>
    public async Task<Result<IReadOnlyDictionary<int, int>>> ScanConfigurationParametersAsync(ushort nodeId, int first = 1, int last = 255, byte endpoint = 0,
        IProgress<ConfigurationScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (first is < 1 or > 255 || last < first || last > 255)
            return Error.Validation(DeviceProtocolsErrors.Invalid, "Parameters 1 to 255 can be scanned.");
        if (!_nodes.TryGetValue(nodeId, out var node)) return Error.NotFound(DeviceProtocolsErrors.Invalid, $"Node {nodeId} is not in the network.");
        if (!node.Supports(CommandClasses.Configuration, endpoint))
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"Node {nodeId} has no configuration parameters.");
        if (node.GetVersion(CommandClasses.Configuration, endpoint) >= 3)
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"Node {nodeId} lists its parameters itself; interview it instead.");

        var found = new Dictionary<int, int>();
        var keepAwake = node.KeepAwake;
        node.KeepAwake = true;
        try
        {
            for (var parameter = first; parameter <= last; parameter++)
            {
                progress?.Report(new ConfigurationScanProgress(parameter, last, found.Count));
                // Asked for a parameter it does not have, a node should answer with its first one. That is only used for the
                // first question: later, a late answer would be taken for the wrong parameter.
                var get = new ConfigurationGet(parameter, allowUnexpectedResponse: parameter == first && first == 1) { NodeId = nodeId, EndpointIndex = endpoint };
                var r = await GetAsync(get, new SendCommandOptions { Priority = MessagePriority.NodeQuery }, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The scan was cancelled.");
                if (r.IsFailure)
                {
                    // No answer or a refusal: there is no such parameter. Anything else means that the node cannot be reached.
                    if (r.Error!.Code is DeviceProtocolsErrors.Timeout or DeviceProtocolsErrors.NotSupported) continue;
                    return r.Error;
                }
                var report = r.Value!;
                if (report.Parameter > last) break;
                found[report.Parameter] = report.ValueSize;
                if (report.Parameter > parameter) parameter = report.Parameter;
            }
        }
        finally
        {
            node.KeepAwake = keepAwake;
            if (!keepAwake) ReleaseKeepAwake(node);
        }
        _log.Info($"Z-Wave: node {nodeId} has {found.Count} configuration parameter(s) between {first} and {last}");
        return found;
    }
}
