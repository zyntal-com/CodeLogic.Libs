using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

// What the nodes do, as devices: adding and removing them, their states and buttons.
public sealed partial class ZWaveNetwork
{
    private int _adding;

    /// <summary>The device of a node.</summary>
    /// <param name="nodeId">The node.</param>
    public Result<Device> GetDevice(ushort nodeId) => _driver is { } d ? d.GetDevice(nodeId) : NotConnected();

    // ── Adding and removing ─────────────────────────────────────────────────

    /// <inheritdoc/>
    protected override Task<Result<AddedDevice>> AddAsync(AddDeviceRequest request, CancellationToken cancellationToken) =>
        IncludeAsync(request, (d, o, ct) => d.IncludeNodeAsync(o, ct), cancellationToken);

    /// <inheritdoc/>
    protected override Task<Result<AddedDevice>> ReplaceAsync(Device old, AddDeviceRequest request, CancellationToken cancellationToken) => old.Link is not ZWaveLink link
        ? Task.FromResult<Result<AddedDevice>>(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, $"{old.Name} is not in this network."))
        : IncludeAsync(request, (d, o, ct) => d.ReplaceFailedNodeAsync(link.Node.Id, o, ct), cancellationToken);

    private async Task<Result<AddedDevice>> IncludeAsync(AddDeviceRequest request, Func<ZWaveDriver, InclusionOptions, CancellationToken, Task<Result<InclusionResult>>> include, CancellationToken cancellationToken)
    {
        if (_driver is not { Identity: not null } driver) return NotConnected();
        if (Interlocked.Exchange(ref _adding, 1) != 0) return Error.Conflict(DeviceProtocolsErrors.Busy, "A device is being added already.");
        // Listens before it starts: a device can be read before the inclusion returns.
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ushort? joined = null;
        List<ushort> early = [];
        void OnNodeReady(ZWaveNode n)
        {
            lock (early)
            {
                early.Add(n.Id);
                if (joined == n.Id) ready.TrySetResult();
            }
        }
        driver.NodeReady += OnNodeReady;
        try
        {
            request.Progress?.Invoke(AddDeviceStage.Waiting);
            var added = await include(driver, new InclusionOptions { Timeout = request.Timeout, Interview = true, UserCallbacks = CallbacksOf(request) }, cancellationToken).ConfigureAwait(false);
            if (added.IsFailure) return added.Error!;
            var node = added.Value!.Node;
            request.Progress?.Invoke(AddDeviceStage.Reading);
            lock (early)
            {
                joined = node.Id;
                if (early.Contains(node.Id)) ready.TrySetResult();
            }
            // The device is in the network now, so stopping does not undo anything: it only ends the waiting.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(request.ReadTimeout);
            try { await ready.Task.WaitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            return new AddedDevice(driver.GetDevice(node), SecurityOf(node), added.Value.LowSecurity, ready.Task.IsCompleted);
        }
        finally
        {
            driver.NodeReady -= OnNodeReady;
            Volatile.Write(ref _adding, 0);
        }
    }

    // The device gets every class it asks for. Without someone to ask for the code only those that need none.
    private static InclusionUserCallbacks CallbacksOf(AddDeviceRequest request) => new()
    {
        GrantSecurityClassesAsync = (asked, _) =>
        {
            request.Progress?.Invoke(AddDeviceStage.Joining);
            return Task.FromResult<InclusionGrant?>(request.AskCodeAsync is not null ? asked
                : asked with { SecurityClasses = [.. asked.SecurityClasses.Where(c => c is SecurityClass.S2Unauthenticated or SecurityClass.S0Legacy)] } is { SecurityClasses.Count: > 0 } open ? open : null);
        },
        ValidateDskAndEnterPinAsync = (dsk, ct) => request.AskCodeAsync is { } ask
            ? ask($"The first five digits of the code that ends with {dsk}. It is on the device, its box or in the manual.", ct) : Task.FromResult<string?>(null),
    };

    private static DeviceSecurity SecurityOf(ZWaveNode node) => node.HighestSecurityClass switch
    {
        SecurityClass.S2AccessControl or SecurityClass.S2Authenticated => DeviceSecurity.Authenticated,
        SecurityClass.S2Unauthenticated => DeviceSecurity.Encrypted,
        SecurityClass.S0Legacy => DeviceSecurity.Basic,
        _ => DeviceSecurity.None,
    };

    /// <inheritdoc/>
    public override async Task<Result<string?>> RemoveDeviceAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (_driver is not { Identity: not null } d) return NotConnected();
        var names = Devices.ToDictionary(x => x.Address, x => x.Name);
        var removed = await d.ExcludeNodeAsync(timeout, cancellationToken).ConfigureAwait(false);
        return removed.IsFailure ? removed.Error! : Result<string?>.Success(names.GetValueOrDefault(removed.Value.ToString(CultureInfo.InvariantCulture)));
    }

    /// <inheritdoc/>
    public override Task<Result> RemoveDeadDeviceAsync(Device device, CancellationToken cancellationToken = default) => _driver is not { Identity: not null } d
        ? Task.FromResult<Result>(NotConnected())
        : device?.Link is ZWaveLink link ? d.RemoveFailedNodeAsync(link.Node.Id, cancellationToken)
        : Task.FromResult<Result>(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network."));

    // ── What happens ────────────────────────────────────────────────────────

    private void WireDevices(ZWaveDriver driver)
    {
        driver.ValueChanged += e =>
        {
            // Settings and what a node supports are not states. During the interview values only become known.
            if (!e.Node.IsReady || e.Node.Id == driver.Context.OwnNodeId || e.Id.CommandClass is CommandClasses.Configuration or CommandClasses.Association or CommandClasses.MultiChannelAssociation
                or CommandClasses.AssociationGroupInformation or CommandClasses.UserCode or CommandClasses.UserCredential or CommandClasses.Version) return;
            OnValuesChanged(driver.GetLink(e.Node));
        };
        driver.ValueNotification += e =>
        {
            if (ButtonOf(e) is { } b) OnButton(driver.GetLink(e.Node), b.Number, b.Action, b.Presses);
        };
        driver.NodeNotification += e =>
        {
            // The keypad of a door lock works the lock; one without a lock leaves it to the application.
            if (e is not { Name: NodeNotifications.KeypadUsed, Command: Cc.Application.NotificationReport n } || !ZWaveCapabilities.IsKeypad(e.Node)) return;
            _ = ReadStatusAsync(driver, e.Node);
            OnButton(driver.GetLink(e.Node), n.NotificationEvent == ZWaveCapabilities.KeypadLock ? ZWaveCapabilities.AwayKey : ZWaveCapabilities.HomeKey, ButtonAction.Pressed, 1, CredentialSlots.UserIdOf(n.RawEventParameters));
        };
        driver.NodeReady += n =>
        {
            OnReady(driver.GetLink(n));
            if (Config.UseCache) _ = SaveCacheAsync();
        };
        driver.NodeStatusChanged += (n, s) =>
        {
            // Asleep and awake are normal; only whether it answers at all counts.
            if (s == NodeStatus.Dead) OnOnline(driver.GetLink(n), false);
            else if (_offline.TryRemove(n.Id, out _)) OnOnline(driver.GetLink(n), true);
            if (s == NodeStatus.Dead) _offline[n.Id] = 0;
        };
        driver.NodeAdded += r => OnAdded(driver.GetLink(r.Node));
        driver.NodeLeft += n => OnRemoved(driver.GetLink(n));
        driver.DeviceEvent += e => OnNotice(driver.GetLink(e.Node), e.Name, e.Data);
    }

    // The keypads that are asked now, and whether a key was used again since.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ushort, bool> _statusReads = new();

    // A key changes the status that a keypad keeps, but not every keypad tells the new one. It is awake now, so it is asked.
    private async Task ReadStatusAsync(ZWaveDriver driver, ZWaveNode node)
    {
        if (driver.GetLink(node).Capabilities.OfType<IStatus>().FirstOrDefault() is not { } status) return;
        // The answer that is on its way can be older than this key: whoever asks now asks once more.
        if (_statusReads.AddOrUpdate(node.Id, false, (_, _) => true)) return;
        try
        {
            while (true)
            {
                var r = await driver.PollValueAsync(node.Id, BinarySwitchCc.CurrentValue(status.Endpoint), driver.Stopping).ConfigureAwait(false);
                if (r.IsFailure) Log.Debug($"Z-Wave {Name}: the status of node {node.Id} was not read after a key was used: {r.Error!.Message}");
                if (_statusReads.TryRemove(new(node.Id, false))) return;
                _statusReads[node.Id] = false;
            }
        }
        catch (OperationCanceledException) { _statusReads.TryRemove(node.Id, out _); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _statusReads.TryRemove(node.Id, out _);
            Log.Error($"Z-Wave {Name}: reading the status of node {node.Id} failed", ex);
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<ushort, byte> _offline = new();

    private static (int Number, ButtonAction Action, int Presses)? ButtonOf(ValueNotificationEventArgs e) =>
        e.Id switch
        {
            { CommandClass: CommandClasses.CentralScene, Property: "scene", PropertyKey: { } key } when int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var scene) && e.Value is not null =>
                (CentralSceneKey)Convert.ToByte(e.Value, CultureInfo.InvariantCulture) switch
                {
                    CentralSceneKey.KeyReleased => (scene, ButtonAction.Released, 0),
                    CentralSceneKey.KeyHeldDown => (scene, ButtonAction.Held, 0),
                    CentralSceneKey.KeyPressed => (scene, ButtonAction.Pressed, 1),
                    var more => (scene, ButtonAction.Pressed, (int)more - 1),
                },
            { CommandClass: CommandClasses.SceneActivation, Property: "sceneId" } when e.Value is not null => (Convert.ToInt32(e.Value, CultureInfo.InvariantCulture), ButtonAction.Pressed, 1),
            { CommandClass: CommandClasses.Basic, Property: "event" } or { CommandClass: CommandClasses.MultilevelSwitch, Property: "event" } when e.Value is not null =>
                (Math.Max((int)e.Id.Endpoint, 1), Convert.ToInt32(e.Value, CultureInfo.InvariantCulture) > 0 ? ButtonAction.On : ButtonAction.Off, 0),
            _ => null,
        };

    /// <summary>
    /// Reads the settings of devices that got a class, or one with other settings, since they were read. A sleeping device is read at its
    /// next wake-up.
    /// </summary>
    private async Task ReadNewSettingsAsync(ZWaveDriver driver, CancellationToken ct)
    {
        await Task.WhenAll(driver.Nodes.Values.Where(n => n.IsReady && n.Id != driver.Context.OwnNodeId).Select(driver.GetLink).Where(l => l.HasUnreadSettings).ToList().Select(async l =>
        {
            Log.Info($"Z-Wave {Name}: reading the settings of node {l.Node.Id}, which is known as {l.Device.Info.FullName} now");
            await l.ReadSettingsAsync(MessagePriority.Poll, ct).ConfigureAwait(false); // commands of the application go first
            OnDevicesChanged();
            if (Config.UseCache) await SaveCacheAsync(ct).ConfigureAwait(false);
        })).ConfigureAwait(false);
    }
}
