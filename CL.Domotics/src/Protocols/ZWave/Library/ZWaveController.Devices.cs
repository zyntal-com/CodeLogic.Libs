using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Controller;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Home;
using CL.Domotics.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Library;

/// <summary>What <see cref="ZWaveController.RunForAllAsync"/> did with one device.</summary>
/// <param name="Device">The device.</param>
/// <param name="Result">The result.</param>
public sealed record DeviceRunResult(Device Device, Result<DeviceFunctionResult> Result);

/// <summary>A device that was added.</summary>
/// <param name="Device">The device, read and ready to use, unless <paramref name="IsReady"/> is false.</param>
/// <param name="Security">Its security class.</param>
/// <param name="LowSecurity">True when it should have been secured, but that failed: remove it and try again.</param>
/// <param name="IsReady">False when it was not read completely yet, e.g. because it went to sleep. It goes on by itself.</param>
public sealed record AddedDevice(Device Device, SecurityClass? Security, bool LowSecurity, bool IsReady);

/// <summary>Options for adding a device.</summary>
public sealed record AddDeviceOptions
{
    /// <summary>What to call it, or null.</summary>
    public string? Name { get; init; }

    /// <summary>The object of the home to put it in, e.g. a room, or null.</summary>
    public HomeObject? Object { get; init; }

    /// <summary>How long to wait for the button of the device, and how to secure it. Without callbacks those of the library are used.</summary>
    public InclusionOptions Inclusion { get; init; } = new() { Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>How long to wait until it was read.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromMinutes(2);
}

// What an application works with: devices with names in the objects of the home, their states and buttons, and adding and removing them.
public sealed partial class ZWaveController
{
    private const int MaxNameLength = 100;

    // For people, who may edit it.
    private static readonly JsonSerializerOptions NamesJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly SemaphoreSlim _namesLock = new(1, 1);
    private readonly ConcurrentDictionary<ushort, Dictionary<(string, byte), object?>> _states = new();
    private CancellationTokenSource? _adding;

    // ── Finding devices ─────────────────────────────────────────────────────

    /// <summary>
    /// Every device of the network, by number; those that no class knows as well. Empty while the controller is not connected.
    /// </summary>
    public IReadOnlyList<Device> GetDevices() => _driver is not { Identity: not null } d ? []
        : [.. d.Nodes.Values.Where(n => n.Id != d.Context.OwnNodeId).OrderBy(n => n.Id).Select(d.GetDevice).OfType<Device>()];

    /// <summary>
    /// A device by its name, in any case: "Lamp", or with the objects it is in when there are several: "Kitchen/Lamp". A number works too.
    /// </summary>
    /// <param name="name">The name, the end of its path, or the number.</param>
    public Result<Device> FindDevice(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var all = GetDevices();
        var found = all.Where(d => HomeObjects.EndsWith(d.Path, name)).ToList();
        if (found.Count > 1 && found.Where(d => Same(d.Path, name)).ToList() is [var exact]) return exact;
        if (found.Count == 0 && ushort.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) found = [.. all.Where(d => d.Id == id)];
        return found.Count switch
        {
            1 => found[0],
            0 => Error.NotFound(ZWaveErrors.DeviceNotFound, $"There is no device \"{name}\"."),
            _ => Error.Conflict(ZWaveErrors.DeviceNotFound, $"Several devices are called \"{name}\": {string.Join(", ", found.Select(d => $"{d.Path} ({d.Id})"))}."),
        };
    }

    /// <summary>The objects of the home: buildings, floors, rooms. With the library all controllers share them.</summary>
    public HomeObjects Objects { get; }

    /// <summary>The devices in an object of the home, and in everything that is in it: a floor has those of its rooms.</summary>
    /// <param name="item">The object, or null for devices that are in none.</param>
    /// <param name="direct">Whether only what is directly in it counts.</param>
    public IReadOnlyList<Device> GetDevicesIn(HomeObject? item, bool direct = false)
    {
        if (item is null) return [.. GetDevices().Where(d => d.Object is null)];
        var ids = direct ? [item.Id] : Objects.Within(item).Select(o => o.Id).ToHashSet();
        return [.. GetDevices().Where(d => d.Object is { } o && ids.Contains(o.Id))];
    }

    /// <summary>
    /// What the devices of an object say together: how many are on, the average temperature, the power in all. Objects in it count too,
    /// except those with <see cref="HomeObject.InSummary"/> off.
    /// </summary>
    /// <param name="item">The object, or null for the whole home.</param>
    public IReadOnlyList<SummaryLine> GetSummary(HomeObject? item = null) => Summaries.Of(CountedIn(Objects, GetDevices(), item));

    // The object itself always counts: it was asked for.
    internal static IEnumerable<Device> CountedIn(HomeObjects objects, IReadOnlyList<Device> devices, HomeObject? item)
    {
        return devices.Where(d =>
        {
            for (var o = d.Object; ; o = objects.ParentOf(o))
            {
                if (o?.Id == item?.Id) return true;
                if (o is not { InSummary: true }) return false;
            }
        });
    }

    /// <summary>
    /// Everything in the network that can do something, with its device: <c>GetAll&lt;ISwitch&gt;()</c> has every switch and every outlet.
    /// </summary>
    /// <typeparam name="T">The contract, e.g. <see cref="ISwitch"/>.</typeparam>
    public IReadOnlyList<(Device Device, T Part)> GetAll<T>() where T : class, IDeviceCapability =>
        [.. GetDevices().SelectMany(d => d.All<T>().Select(p => (d, p)))];

    private static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    // ── Running functions ───────────────────────────────────────────────────

    /// <summary>
    /// Runs a function of a device by name, e.g. for a button on a page or a spoken command. It does not wait for a device that
    /// sleeps (see <see cref="Device.RunAsync"/>).
    /// </summary>
    /// <param name="device">The name of the device, the end of its path or its number (see <see cref="FindDevice"/>).</param>
    /// <param name="function">The function, e.g. "turnOn".</param>
    /// <param name="arguments">Its arguments, or null.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<DeviceFunctionResult>> RunAsync(string device, string function, DeviceArguments? arguments = null, CancellationToken cancellationToken = default)
    {
        var found = FindDevice(device);
        return found.IsFailure ? found.Error! : await found.Value!.RunAsync(function, arguments, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a function on every device that has it, e.g. "turnOff" on a whole floor: <c>RunForAllAsync(controller.GetDevicesIn(floor),
    /// "turnOff")</c>. Every output of a device is meant. Devices without the function are left out, and nothing waits for sleeping ones.
    /// </summary>
    /// <param name="devices">The devices, or null for all.</param>
    /// <param name="function">The function.</param>
    /// <param name="arguments">Its arguments, or null.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>One result per device and output.</returns>
    public async Task<IReadOnlyList<DeviceRunResult>> RunForAllAsync(IEnumerable<Device>? devices, string function, DeviceArguments? arguments = null, CancellationToken cancellationToken = default) =>
        await Task.WhenAll((devices ?? GetDevices()).Where(d => d.IsOnline).SelectMany(d => CallsOf(d, function, arguments)).Select(async c =>
            new DeviceRunResult(c.Device, await c.Device.RunAsync(function, c.Arguments, cancellationToken: cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);

    // A device with several outputs is called once for each.
    private static IEnumerable<(Device Device, DeviceArguments? Arguments)> CallsOf(Device device, string function, DeviceArguments? arguments)
    {
        if (device.Functions.Find(function) is not { } f) yield break;
        var endpoints = f.Arguments.FirstOrDefault(a => a.Name == "endpoint")?.Options.Keys.ToList();
        if (endpoints is not { Count: > 1 } || arguments?.ContainsKey("endpoint") == true)
        {
            yield return (device, arguments);
            yield break;
        }
        foreach (var endpoint in endpoints)
        {
            var own = new DeviceArguments { ["endpoint"] = endpoint };
            foreach (var (k, v) in arguments ?? []) own[k] = v;
            yield return (device, own);
        }
    }

    // ── Names and places ────────────────────────────────────────────────────

    /// <summary>
    /// Gives a device a name. Names are kept in <c>names-&lt;home ID&gt;.json</c> in <see cref="DataDirectory"/>, and go when the device is
    /// removed.
    /// </summary>
    /// <param name="nodeId">The device.</param>
    /// <param name="name">Its name, or null for the one of the product.</param>
    /// <param name="cancellationToken">Cancels waiting for another change.</param>
    public Task<Result> RenameDeviceAsync(ushort nodeId, string? name, CancellationToken cancellationToken = default) =>
        ChangeNamesAsync(nodeId, node => node.CustomName = Clean(name), name, cancellationToken);

    /// <summary>Puts a device in an object of the home, e.g. a room.</summary>
    /// <param name="nodeId">The device.</param>
    /// <param name="item">The object, or null for none.</param>
    /// <param name="cancellationToken">Cancels waiting for another change.</param>
    public Task<Result> MoveDeviceAsync(ushort nodeId, HomeObject? item, CancellationToken cancellationToken = default) =>
        item is not null && Objects.Get(item.Id) is null
            ? Task.FromResult<Result>(Error.NotFound(ZWaveErrors.ObjectNotFound, $"There is no object {item.Id}."))
            : ChangeNamesAsync(nodeId, node => node.ObjectId = item?.Id, null, cancellationToken);

    /// <summary>Gives an endpoint of a device a name, e.g. an outlet of a power strip.</summary>
    /// <param name="nodeId">The device.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="name">Its name, or null for the one of the product.</param>
    /// <param name="cancellationToken">Cancels waiting for another change.</param>
    public Task<Result> RenameEndpointAsync(ushort nodeId, byte endpoint, string? name, CancellationToken cancellationToken = default) => ChangeNamesAsync(nodeId, node =>
    {
        var names = new Dictionary<byte, string>(node.EndpointNames);
        if (Clean(name) is { } n) names[endpoint] = n;
        else names.Remove(endpoint);
        node.EndpointNames = names;
    }, name, cancellationToken);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async Task<Result> ChangeNamesAsync(ushort nodeId, Action<ZWaveNode> change, string? name, CancellationToken ct)
    {
        if (name is not null && (name.Trim().Length > MaxNameLength || name.Contains('/') || name.Any(char.IsControl)))
            return Error.Validation(ZWaveErrors.NamesInvalid, $"A name can have up to {MaxNameLength} characters, on one line and without \"/\".");
        if (_driver is not { Identity: not null } driver) return NotConnected();
        var device = driver.GetDevice(nodeId);
        if (device.IsFailure || nodeId == driver.Context.OwnNodeId) return Error.NotFound(ZWaveErrors.DeviceNotFound, $"There is no device {nodeId}.");
        change(device.Value!.Node);
        var saved = await SaveNamesAsync(driver, ct).ConfigureAwait(false);
        DevicesChanged();
        _events?.Publish(new ZWaveDeviceRenamedEvent(device.Value));
        return saved;
    }

    private string NamesPath(ZWaveDriver d) => Path.Combine(DataDirectory, $"names-{d.Context.HomeId:x8}.json");

    private async Task<Result> SaveNamesAsync(ZWaveDriver driver, CancellationToken ct = default)
    {
        await _namesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var root = new JsonObject();
            foreach (var n in driver.Nodes.Values.OrderBy(n => n.Id))
            {
                var o = new JsonObject();
                if (n.CustomName is { } name) o["name"] = name;
                // After an objects file that was not valid nothing resolves: the numbers stay, for when the file is repaired.
                if ((Objects.Resolve(n.ObjectId)?.Id ?? (Objects.FileWasInvalid ? n.ObjectId : null)) is { } place) o["object"] = place;
                if (n.EndpointNames.Count > 0) o["endpoints"] = new JsonObject(n.EndpointNames.OrderBy(e => e.Key).Select(e => KeyValuePair.Create(e.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)e.Value)));
                if (o.Count > 0) root[n.Id.ToString(CultureInfo.InvariantCulture)] = o;
            }
            Directory.CreateDirectory(DataDirectory);
            var path = NamesPath(driver);
            await File.WriteAllTextAsync(path + ".tmp", root.ToJsonString(NamesJson), ct).ConfigureAwait(false);
            File.Move(path + ".tmp", path, overwrite: true);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(ZWaveErrors.NamesInvalid, $"The names could not be saved: {ex.Message}");
        }
        finally
        {
            _namesLock.Release();
        }
    }

    private void LoadNames(ZWaveDriver driver)
    {
        var path = NamesPath(driver);
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return;
            foreach (var (id, value) in root)
            {
                if (!ushort.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var nodeId) || !driver.Nodes.TryGetValue(nodeId, out var node) || value is not JsonObject o) continue;
                node.CustomName = Clean((string?)o["name"]);
                node.ObjectId = (int?)o["object"];
                if (o["endpoints"] is JsonObject endpoints)
                    node.EndpointNames = endpoints.Where(e => byte.TryParse(e.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _) && e.Value is not null)
                        .ToDictionary(e => byte.Parse(e.Key, CultureInfo.InvariantCulture), e => (string)e.Value!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            // Kept, so that the next change does not overwrite what may only have a comma too many.
            _log.Error($"Z-Wave {Name}: the names in {path} could not be read; the file is kept as {Path.GetFileName(path)}.bad", ex);
            try { File.Copy(path, path + ".bad", overwrite: true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { _log.Error($"Z-Wave {Name}: {copy.Message}", copy); }
        }
    }

    // ── Adding and removing devices ─────────────────────────────────────────

    /// <summary>
    /// Adds a device: waits for its button, secures it, reads it and gives it a name. <see cref="ZWaveAddDeviceEvent"/> tells how far it is.
    /// A PIN is asked for with <see cref="ZWaveLibrary.InclusionUserCallbacks"/>.
    /// </summary>
    /// <param name="options">Name, place and time, or null.</param>
    /// <param name="cancellationToken">Stops waiting for the button, like <see cref="CancelAddDevice"/>.</param>
    public Task<Result<AddedDevice>> AddDeviceAsync(AddDeviceOptions? options = null, CancellationToken cancellationToken = default) =>
        AddAsync(options ?? new AddDeviceOptions(), (d, o, ct) => d.IncludeNodeAsync(o, ct), cancellationToken);

    /// <summary>
    /// Puts a new device in the place of one that is broken: it gets the same number, name and place. The old one must not answer any more.
    /// </summary>
    /// <param name="nodeId">The broken device.</param>
    /// <param name="options">Name, place and time, or null to keep them.</param>
    /// <param name="cancellationToken">Stops waiting for the button.</param>
    public Task<Result<AddedDevice>> ReplaceDeviceAsync(ushort nodeId, AddDeviceOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new AddDeviceOptions();
        if (_driver?.Nodes.GetValueOrDefault(nodeId) is { } old) options = options with { Name = options.Name ?? old.CustomName, Object = options.Object ?? Objects.Resolve(old.ObjectId) };
        return AddAsync(options, (d, o, ct) => d.ReplaceFailedNodeAsync(nodeId, o, ct), cancellationToken);
    }

    /// <summary>Stops <see cref="AddDeviceAsync"/> while it waits for a device.</summary>
    public void CancelAddDevice()
    {
        try { Volatile.Read(ref _adding)?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task<Result<AddedDevice>> AddAsync(AddDeviceOptions options, Func<ZWaveDriver, InclusionOptions, CancellationToken, Task<Result<InclusionResult>>> include, CancellationToken cancellationToken)
    {
        if (_driver is not { Identity: not null } driver) return NotConnected();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (Interlocked.CompareExchange(ref _adding, stop, null) is not null) return Error.Conflict(ZWaveErrors.NetworkBusy, "A device is being added already.");
        try
        {
            // Listens before it starts: a device can be read before the inclusion returns.
            var ready = new ConcurrentDictionary<ushort, bool>();
            var signal = new SemaphoreSlim(0);
            void OnReady(ZWaveNode n) { ready[n.Id] = true; signal.Release(); }
            driver.NodeReady += OnReady;
            try
            {
                Tell(AddDeviceStage.Waiting, null, "Press the button on the device.");
                var added = await include(driver, options.Inclusion with { Interview = true }, stop.Token).ConfigureAwait(false);
                if (added.IsFailure)
                {
                    Tell(AddDeviceStage.Failed, null, added.Error!.Message);
                    return added.Error!;
                }
                var node = added.Value!.Node;
                Tell(AddDeviceStage.Reading, node.Id, "Found it. Reading what it can do.");
                var named = options.Name is null ? Result.Success() : await RenameDeviceAsync(node.Id, options.Name, CancellationToken.None).ConfigureAwait(false);
                var placed = options.Object is null ? Result.Success() : await MoveDeviceAsync(node.Id, options.Object, CancellationToken.None).ConfigureAwait(false);
                foreach (var r in new[] { named, placed }) if (r.IsFailure) _log.Warning($"Z-Wave {Name}: {r.Error!.Message}");
                // The device is in the network now, so stopping does not undo anything: it only ends the waiting.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                limit.CancelAfter(options.ReadTimeout);
                try { while (!ready.ContainsKey(node.Id)) await signal.WaitAsync(limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                var device = driver.GetDevice(node.Id);
                if (device.IsFailure) return device.Error!;
                var isReady = ready.ContainsKey(node.Id);
                Tell(isReady ? AddDeviceStage.Ready : AddDeviceStage.Reading, node.Id, isReady ? $"{device.Value!.Name} is ready." : $"{device.Value!.Name} was added, but not read completely yet. Wake it up to go on.");
                return new AddedDevice(device.Value, node.HighestSecurityClass, added.Value.LowSecurity, isReady);
            }
            finally
            {
                driver.NodeReady -= OnReady;
            }
        }
        finally
        {
            Interlocked.Exchange(ref _adding, null);
        }

        void Tell(AddDeviceStage stage, ushort? id, string message) => _events?.Publish(new ZWaveAddDeviceEvent(Name, stage, id, message));
    }

    /// <summary>Removes the device whose button is pressed.</summary>
    /// <param name="timeout">How long to wait, or null for a minute.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Its number; 0 for a device that was not in this network, which is ready to be added now.</returns>
    public Task<Result<ushort>> RemoveDeviceAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        _driver is { Identity: not null } d ? d.ExcludeNodeAsync(timeout, cancellationToken) : Task.FromResult<Result<ushort>>(NotConnected());

    /// <summary>Removes a device that does not answer any more, without its button. The controller refuses when it still answers.</summary>
    /// <param name="nodeId">The device.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<Result> RemoveDeadDeviceAsync(ushort nodeId, CancellationToken cancellationToken = default) =>
        _driver is { Identity: not null } d ? d.RemoveFailedNodeAsync(nodeId, cancellationToken) : Task.FromResult<Result>(NotConnected());

    // ── States and buttons ──────────────────────────────────────────────────

    /// <summary>Something about a device changed: the same as <see cref="ZWaveStateChangedEvent"/>, without an event bus.</summary>
    public event Action<ZWaveStateChangedEvent>? StateChanged;

    /// <summary>A button was used: the same as <see cref="ZWaveButtonEvent"/>, without an event bus.</summary>
    public event Action<ZWaveButtonEvent>? ButtonUsed;

    private void WireDevices(ZWaveDriver driver)
    {
        _states.Clear();
        driver.ValueChanged += e => Guard(() => OnValueChanged(driver, e));
        driver.ValueNotification += e => Guard(() => OnButton(driver, e));
        driver.NodeReady += n => Guard(() => Remember(driver, n));
        driver.NodeRemoved += id =>
        {
            _states.TryRemove(id, out _);
            _ = SaveNamesAsync(driver);
        };
        driver.QueuedFunctionFinished += (device, function, r) =>
            _events?.Publish(new ZWaveQueuedFunctionEvent(device, function, r.IsSuccess, r.IsSuccess ? r.Value!.Message : r.Error!.Message));
    }

    // One listener with a mistake must not keep it from the others.
    private void Tell<T>(Action<T>? listeners, T what)
    {
        foreach (var listener in listeners?.GetInvocationList() ?? []) Guard(() => ((Action<T>)listener)(what));
    }

    // Applications listen here; their mistakes, and those of device classes, must not stop the driver.
    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Error($"Z-Wave {Name}: telling what a device did failed", ex); }
    }

    private void Remember(ZWaveDriver driver, ZWaveNode node)
    {
        if (driver.GetDevice(node) is Device device) _states[node.Id] = device.States.ToDictionary(s => (s.Name, s.Endpoint), s => s.Value);
    }

    private void OnValueChanged(ZWaveDriver driver, ValueChangedEventArgs e)
    {
        // Settings and what a node supports are not states. During the interview values only become known.
        if (!e.Node.IsReady || e.Id.CommandClass is CommandClasses.Configuration or CommandClasses.Association or CommandClasses.MultiChannelAssociation
            or CommandClasses.AssociationGroupInformation or CommandClasses.UserCode or CommandClasses.UserCredential or CommandClasses.Version) return;
        if (driver.GetDevice(e.Node) is not Device device) return;
        List<(DeviceState State, object? Previous)> changes = [];
        var known = _states.GetOrAdd(e.Node.Id, _ => []);
        lock (known)
        {
            foreach (var s in device.States)
            {
                var key = (s.Name, s.Endpoint);
                var before = known.GetValueOrDefault(key);
                if (Equals(before, s.Value)) continue;
                known[key] = s.Value;
                changes.Add((s, before));
            }
        }
        foreach (var (state, previous) in changes)
        {
            var changed = new ZWaveStateChangedEvent(device, state, previous);
            Tell(StateChanged, changed);
            _events?.Publish(changed);
        }
    }

    private void OnButton(ZWaveDriver driver, ValueNotificationEventArgs e)
    {
        (int Number, ButtonAction Action, int Presses)? used = e.Id switch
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
        if (used is not { } u || driver.GetDevice(e.Node) is not Device device) return;
        var button = device.Info.Buttons.FirstOrDefault(b => b.Number == u.Number) ?? new DeviceButton(u.Number, $"Button {u.Number}");
        var pressed = new ZWaveButtonEvent(device, button, u.Action, u.Presses);
        Tell(ButtonUsed, pressed);
        _events?.Publish(pressed);
    }

    // ── Devices of a newer package ──────────────────────────────────────────

    /// <summary>
    /// Reads the settings of devices that got a class, or one with other settings, since they were read. A sleeping device is read at its
    /// next wake-up.
    /// </summary>
    private async Task ReadNewSettingsAsync(ZWaveDriver driver, CancellationToken ct)
    {
        await Task.WhenAll(driver.Nodes.Values.Where(n => n.IsReady && n.Id != driver.Context.OwnNodeId).Select(driver.GetDevice).OfType<Device>().Where(d => d.HasUnreadSettings).Select(async d =>
        {
            _log.Info($"Z-Wave {Name}: reading the settings of node {d.Id}, which is known as {d.Info.FullName} now");
            await d.ReadSettingsAsync(MessagePriority.Poll, ct).ConfigureAwait(false); // commands of the application go first
            DevicesChanged();
            if (Config.UseCache) await SaveCacheAsync(ct).ConfigureAwait(false);
        })).ConfigureAwait(false);
    }
}
