using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nodes;

/// <summary>
/// Reads the values of a node that change over time (switch state, meters, sensors, thermostat state, locks, battery)
/// by running each command class's <c>RefreshValuesAsync</c>, as zwave-js <c>refreshValues</c> does. Used to bring the
/// values from the cache, or from before the stick was gone, back to what the node reports now.
/// </summary>
/// <remarks>
/// The reads go out at <see cref="MessagePriority.Poll"/>, behind everything else, so they never delay a command. Command
/// classes that hold settings or stored data (Configuration, associations, user codes) are left out: they are large
/// and do not change by themselves, and are read on request.
/// </remarks>
internal sealed class NodeRefresh(ZWaveDriver driver)
{
    // Settings, stored data and fixed identity: read on request or by the interview, never by the refresh.
    private static readonly HashSet<CommandClasses> NotRefreshed =
    [
        CommandClasses.Configuration, CommandClasses.Association, CommandClasses.MultiChannelAssociation,
        CommandClasses.AssociationGroupInformation, CommandClasses.UserCode, CommandClasses.UserCredential,
        CommandClasses.SceneControllerConfiguration,
        // Identity and protocol: fixed for the life of the device.
        CommandClasses.ZWavePlusInfo, CommandClasses.ManufacturerSpecific, CommandClasses.Version, CommandClasses.MultiChannel,
        CommandClasses.WakeUp, CommandClasses.Powerlevel, CommandClasses.FirmwareUpdateMetaData, CommandClasses.DeviceResetLocally,
    ];

    /// <summary>Refreshes every endpoint of a node; stops early when the node turns out to be dead.</summary>
    /// <param name="node">The node.</param>
    /// <param name="ct">Cancels the refresh.</param>
    /// <param name="only">Limits it to some command classes of some endpoints; null reads all.</param>
    public async Task<Result> RefreshAsync(ZWaveNode node, CancellationToken ct, Func<CommandClasses, byte, bool>? only = null)
    {
        Error? first = null;
        var endpoints = new List<byte> { 0 };
        endpoints.AddRange(node.EndpointIndexes);
        foreach (var endpoint in endpoints)
        {
            foreach (var cc in NodeInterview.Order(node, endpoint).Where(c => !NotRefreshed.Contains(c) && only?.Invoke(c, endpoint) != false))
            {
                if (ct.IsCancellationRequested) return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The refresh was cancelled.");
                var interviewer = node.DefinitionOf(cc)?.Interviewer;
                if (interviewer is null || driver.RunDeviceHook(node, d => d.Part.SkipInterview(cc, endpoint))) continue;
                var context = new NodeInterviewContext(driver, node, endpoint, cc, MessagePriority.Poll, ValueSource.Refresh);
                try
                {
                    var r = await interviewer.RefreshValuesAsync(context, ct).ConfigureAwait(false);
                    if (r.IsFailure)
                    {
                        driver.Logger.Debug($"Z-Wave: node {node.Id} endpoint {endpoint}: {cc} refresh failed: {r.Error!.Message}");
                        first ??= r.Error;
                        if (node.Status == NodeStatus.Dead) return first!;
                    }
                }
                catch (OperationCanceledException)
                {
                    return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The refresh was cancelled.");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    driver.Logger.Error($"Z-Wave: node {node.Id} endpoint {endpoint}: {cc} refresh threw", ex);
                    first ??= Error.Validation(DeviceProtocolsErrors.Invalid, ex.Message);
                }
            }
        }
        return first is null ? Result.Success() : first;
    }
}
