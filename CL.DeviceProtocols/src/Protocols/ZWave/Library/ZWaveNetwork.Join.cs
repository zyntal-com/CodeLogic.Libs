using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

// Joining and leaving another network, and shutting the stick down.
public sealed partial class ZWaveNetwork
{
    /// <summary>
    /// The DSK of this controller, or null while it is not connected. The user of another controller enters it, or its first
    /// five digits, to include this one with S2 Authenticated or S2 Access Control.
    /// </summary>
    public string? Dsk => _driver?.LearnModeDsk;

    /// <summary>
    /// Lets another controller include this one in its network, as a secondary controller. Start the inclusion at the other
    /// controller too. The outcome is a <see cref="ZWaveNetworkJoinedEvent"/>; its keys are then stored in
    /// <c>keys-&lt;homeid&gt;.json</c>, next to <c>keys.json</c>, and the nodes are interviewed.
    /// See <see cref="ZWaveDriver.BeginJoiningNetworkAsync(JoinNetworkOptions, CancellationToken)"/>.
    /// </summary>
    /// <param name="options">Which security classes to ask for, and how to show the DSK; null asks for all.</param>
    /// <param name="cancellationToken">Cancels starting it. Use <see cref="StopJoiningNetworkAsync"/> afterwards.</param>
    /// <returns>Whether the controller is waiting to be included.</returns>
    public Task<Result> JoinNetworkAsync(JoinNetworkOptions? options = null, CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.BeginJoiningNetworkAsync(options ?? new JoinNetworkOptions(), cancellationToken) : Task.FromResult<Result>(NotConnected());

    /// <summary>Stops waiting to be included in another network.</summary>
    /// <param name="cancellationToken">Cancels the command.</param>
    public Task<Result> StopJoiningNetworkAsync(CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.StopJoiningNetworkAsync(cancellationToken) : Task.FromResult<Result>(NotConnected());

    /// <summary>
    /// Lets the controller of the network this one joined exclude it. Start the exclusion there too. The outcome is a
    /// <see cref="ZWaveNetworkLeftEvent"/>; the keys in <c>keys.json</c> are used again. The file with the keys of the joined network
    /// stays. See <see cref="ZWaveDriver.BeginLeavingNetworkAsync"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancels starting it. Use <see cref="StopLeavingNetworkAsync"/> afterwards.</param>
    /// <returns>Whether the controller is waiting to be excluded.</returns>
    public Task<Result> LeaveNetworkAsync(CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.BeginLeavingNetworkAsync(cancellationToken) : Task.FromResult<Result>(NotConnected());

    /// <summary>Stops waiting to be excluded.</summary>
    /// <param name="cancellationToken">Cancels the command.</param>
    public Task<Result> StopLeavingNetworkAsync(CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.StopLeavingNetworkAsync(cancellationToken) : Task.FromResult<Result>(NotConnected());

    /// <summary>
    /// Shuts the stick down so it can be unplugged safely (see <see cref="ZWaveDriver.ShutdownAsync"/>), then stops this controller
    /// as <see cref="StopAsync"/> does. Plug the stick in again before the next <see cref="StartAsync"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancels the command.</param>
    public async Task<Result> ShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is not { } d) return NotConnected();
        var r = await d.ShutdownAsync(cancellationToken).ConfigureAwait(false);
        if (r.IsSuccess) await StopAsync().ConfigureAwait(false);
        return r;
    }

    private string JoinedKeysPath(uint homeId) => Path.Combine(DataDirectory, ZWaveKeyStore.JoinedFileName(homeId));

    // The stick may be part of a network it joined earlier; that network has its own keys.
    private Result UseJoinedKeys(ZWaveDriver driver)
    {
        if (driver.Identity is not { } identity) return Result.Success();
        var joined = ZWaveKeyStore.LoadJoined(JoinedKeysPath(identity.HomeId));
        if (joined.IsFailure) return joined.Error!;
        if (joined.Value is { } keys) driver.UseNetworkKeys(keys.NetworkKeys, keys.LongRangeKeys);
        return Result.Success();
    }

    private void OnJoinNetworkFinished(ZWaveDriver driver, JoinNetworkResult result)
    {
        if (result is { Joined: true, HomeId: 0 })
        {
            Log.Error($"Z-Wave {Name}: joined a network, but its home ID could not be read; restart the controller and include it again");
        }
        else if (result.Joined)
        {
            var saved = ZWaveKeyStore.SaveJoined(JoinedKeysPath(result.HomeId), driver.NetworkKeys, driver.LongRangeNetworkKeys);
            if (saved.IsFailure) Log.Error($"Z-Wave {Name}: the keys of the joined network are lost at the next start: {saved.Error!.Message}");
            if (Config.UseCache) _ = SaveCacheAsync();
            if (Config.InterviewOnStart && _connection is { } connection)
            {
                var work = connection.Token;
                _ = Task.Run(() => InterviewAsync(driver, work), CancellationToken.None);
            }
        }
        Events?.Publish(new ZWaveNetworkJoinedEvent(Name, result));
    }
}
