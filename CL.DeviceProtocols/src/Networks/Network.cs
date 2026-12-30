using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Home;
using CodeLogic.Core.Events;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.DeviceProtocols;

/// <summary>What every network is made with.</summary>
/// <param name="Name">Its name in the configuration.</param>
/// <param name="DataDirectory">Its own folder.</param>
public sealed record NetworkSetup(string Name, string DataDirectory)
{
    /// <summary>The log.</summary>
    public ILogger Log { get; init; } = NullLogger.Instance;

    /// <summary>The event bus, or null.</summary>
    public IEventBus? Events { get; init; }

    /// <summary>The objects of the home, the same for all networks.</summary>
    public HomeObjects Objects { get; init; } = new();

    /// <summary>The running guides, the same for all networks.</summary>
    public GuideRuns GuideRuns { get; init; } = new();

    /// <summary>Whether to keep <see cref="Network.DevicesFileName"/> up to date, for other applications.</summary>
    public bool DevicesFile { get; init; }

    /// <summary>The known products, for the ones that speak the protocol of the network. The first match counts.</summary>
    public Func<IReadOnlyList<DeviceEntry>> Catalog { get; init; } = () => [];
}

/// <summary>
/// A network of devices, e.g. a Z-Wave stick with everything that belongs to it. A protocol implements how to talk to the devices;
/// everything else is the same: names and places, finding devices, functions, states, buttons and guides.
/// </summary>
public abstract class Network : IAsyncDisposable
{
    private readonly NetworkSetup _setup;
    private readonly ObservableLogger _log;
    private readonly DeviceNamesFile _names;
    private readonly ConcurrentDictionary<string, Dictionary<(string, byte), object?>> _states = new();

    /// <summary>Creates the network. Nothing connects before <see cref="StartAsync"/>.</summary>
    protected Network(NetworkSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _setup = setup;
        _log = new ObservableLogger(setup.Log, setup.Name);
        _names = new DeviceNamesFile(setup.DataDirectory, _log);
        Guides = new NetworkGuides(this);
    }

    /// <summary>Its name in the configuration.</summary>
    public string Name => _setup.Name;

    /// <summary>What it speaks, one of <see cref="ProtocolNames"/>.</summary>
    public abstract string Protocol { get; }

    /// <summary>Whether it is connected and its devices are known.</summary>
    public abstract bool IsConnected { get; }

    /// <summary>What tells this network from another one on the same connection, e.g. the home ID; null while it is not known.</summary>
    protected abstract string? NetworkId { get; }

    /// <summary>The objects of the home.</summary>
    public HomeObjects Objects => _setup.Objects;

    /// <summary>The running guides.</summary>
    public GuideRuns GuideRuns => _setup.GuideRuns;

    /// <summary>What people are guided through: adding, replacing and removing a device.</summary>
    public NetworkGuides Guides { get; }

    /// <summary>What its controller is, or null while it is not connected.</summary>
    public virtual FoundController? Controller => null;

    /// <summary>Its own folder.</summary>
    protected string DataDirectory => _setup.DataDirectory;

    /// <summary>The known products.</summary>
    protected IReadOnlyList<DeviceEntry> Catalog => _setup.Catalog();

    /// <summary>The event bus, or null.</summary>
    protected IEventBus? Events => _setup.Events;

    /// <summary>The log.</summary>
    protected internal ILogger Log => _log;

    /// <summary>Every line that is logged, as it is written, for live views. While something listens, Debug lines are made too.</summary>
    public event Action<NetworkLogEntry>? LogWritten
    {
        add => _log.Written += value;
        remove => _log.Written -= value;
    }

    /// <summary>The devices as the protocol knows them, without the controller itself.</summary>
    protected abstract IEnumerable<DeviceLink> Links { get; }

    // ── What a protocol does ────────────────────────────────────────────────

    /// <summary>Connects, and goes on trying in the background when that does not work.</summary>
    public abstract Task<Result> StartAsync(CancellationToken cancellationToken = default);

    /// <summary>How it is.</summary>
    public abstract HealthStatus Health();

    /// <summary>Saves what has to be kept, and disconnects.</summary>
    public abstract Task StopAsync();

    /// <summary>Adds a device: waits for it, protects it, reads it, and gives it a name and a place.</summary>
    /// <param name="request">Name, place and times, or null.</param>
    /// <param name="cancellationToken">Stops waiting. A device that joined already stays.</param>
    public async Task<Result<AddedDevice>> AddDeviceAsync(AddDeviceRequest? request = null, CancellationToken cancellationToken = default)
    {
        request ??= new AddDeviceRequest();
        return await NamedAsync(await AddAsync(request, cancellationToken).ConfigureAwait(false), request).ConfigureAwait(false);
    }

    /// <summary>Puts a new device in the place of one that is broken. It gets its name and place.</summary>
    /// <param name="old">The broken device. It must not answer any more.</param>
    /// <param name="request">Name, place and times, or null.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result<AddedDevice>> ReplaceDeviceAsync(Device old, AddDeviceRequest? request = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(old);
        request ??= new AddDeviceRequest();
        request = request with { Name = request.Name ?? old.Link.Names.Name, Object = request.Object ?? old.Object };
        return await NamedAsync(await ReplaceAsync(old, request, cancellationToken).ConfigureAwait(false), request).ConfigureAwait(false);
    }

    /// <summary>Removes the device that a person resets or whose button is pressed.</summary>
    /// <param name="timeout">How long to wait, or null for a minute.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Its name, or null for a device that was not in this network: that one is ready to be added now.</returns>
    public abstract Task<Result<string?>> RemoveDeviceAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>Removes a device that does not answer any more, without touching it.</summary>
    public abstract Task<Result> RemoveDeadDeviceAsync(Device device, CancellationToken cancellationToken = default);

    /// <summary>Adds a device; names and places are done afterwards.</summary>
    protected abstract Task<Result<AddedDevice>> AddAsync(AddDeviceRequest request, CancellationToken cancellationToken);

    /// <summary>Whether devices can be named in advance, by the code on them, and then join by themselves (Z-Wave SmartStart).</summary>
    public virtual bool CanExpectDevices => false;

    /// <summary>The devices that were named in advance.</summary>
    public virtual IReadOnlyList<ExpectedDevice> ExpectedDevices => [];

    /// <summary>Names a device in advance, by the code on it or its box; see <see cref="CanExpectDevices"/>.</summary>
    /// <param name="code">The text of its QR code, or the digits next to it.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public virtual Task<Result<ExpectedDevice>> ExpectDeviceAsync(string code, CancellationToken cancellationToken = default) =>
        Task.FromResult<Result<ExpectedDevice>>(Error.Validation(DeviceProtocolsErrors.NotSupported, "This network cannot expect devices."));

    /// <summary>Takes a device off the list of expected ones. One that joined already stays in the network.</summary>
    /// <param name="id">Its <see cref="ExpectedDevice.Id"/>.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public virtual Task<Result> ForgetExpectedDeviceAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.NotSupported, "This network cannot expect devices."));

    /// <summary>Replaces a device; names and places are done afterwards.</summary>
    protected abstract Task<Result<AddedDevice>> ReplaceAsync(Device old, AddDeviceRequest request, CancellationToken cancellationToken);

    private async Task<Result<AddedDevice>> NamedAsync(Result<AddedDevice> added, AddDeviceRequest request)
    {
        if (added.IsFailure || (request.Name is null && request.Object is null)) return added;
        // The device is there, so a wrong name does not undo it.
        var device = added.Value!.Device;
        foreach (var r in new[]
        {
            request.Name is null ? Result.Success() : await RenameAsync(device, request.Name, CancellationToken.None).ConfigureAwait(false),
            request.Object is null ? Result.Success() : await MoveAsync(device, request.Object, CancellationToken.None).ConfigureAwait(false),
        }) if (r.IsFailure) Log.Warning($"{Name}: {r.Error!.Message}");
        return added;
    }

    /// <inheritdoc/>
    public abstract ValueTask DisposeAsync();

    // ── Finding devices ─────────────────────────────────────────────────────

    /// <summary>Every device of the network; those that no catalogue knows as well. Empty while it is not connected.</summary>
    public IReadOnlyList<Device> Devices => IsConnected ? [.. Links.Select(l => l.Device)] : [];

    /// <summary>A device by its name, the end of its path ("Kitchen/Lamp") or its address, in any case.</summary>
    public Result<Device> Find(string name) => Finder.Find(Devices, name);

    /// <summary>The devices in an object of the home, and in everything that is in it: a floor has those of its rooms.</summary>
    /// <param name="item">The object, or null for devices that are in none.</param>
    /// <param name="direct">Whether only what is directly in it counts.</param>
    public IReadOnlyList<Device> DevicesIn(HomeObject? item, bool direct = false) => Finder.In(Devices, Objects, item, direct);

    /// <summary>What the devices of an object say together, e.g. how many are on. Objects in it count too, except those with <see cref="HomeObject.InSummary"/> off.</summary>
    /// <param name="item">The object, or null for the whole network.</param>
    public IReadOnlyList<SummaryLine> Summary(HomeObject? item = null) => Summaries.Of(Finder.Counted(Devices, Objects, item));

    /// <summary>Runs a function on every device that has it, and on every output of it. Nothing waits for sleeping devices.</summary>
    /// <param name="devices">The devices, or null for all.</param>
    /// <param name="function">The function, e.g. "turnOff".</param>
    /// <param name="arguments">Its arguments, or null.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<IReadOnlyList<DeviceRunResult>> RunForAllAsync(IEnumerable<Device>? devices, string function, DeviceArguments? arguments = null, CancellationToken cancellationToken = default) =>
        Finder.RunForAllAsync(devices ?? Devices, function, arguments, cancellationToken);

    // ── Names and places ────────────────────────────────────────────────────

    /// <summary>Gives a device a name, or null for the one of the product.</summary>
    public Task<Result> RenameAsync(Device device, string? name, CancellationToken cancellationToken = default) =>
        ChangeAsync(device, n => n with { Name = Clean(name) }, name, cancellationToken);

    /// <summary>Puts a device in an object of the home, or in none.</summary>
    public Task<Result> MoveAsync(Device device, HomeObject? item, CancellationToken cancellationToken = default) => item is not null && Objects.Get(item.Id) is null
        ? Task.FromResult<Result>(Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, $"There is no object {item.Id}."))
        : ChangeAsync(device, n => n with { ObjectId = item?.Id }, null, cancellationToken);

    /// <summary>Gives an endpoint of a device a name, or null for the one of the product.</summary>
    public Task<Result> RenameEndpointAsync(Device device, byte endpoint, string? name, CancellationToken cancellationToken = default) => ChangeAsync(device, n =>
    {
        var names = new Dictionary<byte, string>(n.Endpoints);
        if (Clean(name) is { } text) names[endpoint] = text;
        else names.Remove(endpoint);
        return n with { Endpoints = names };
    }, name, cancellationToken);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async Task<Result> ChangeAsync(Device device, Func<DeviceNames, DeviceNames> change, string? name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (name is not null && !HomeObjects.IsName(name.Trim())) return Error.Validation(DeviceProtocolsErrors.Invalid, $"A name can have up to {HomeObjects.MaxNameLength} characters, on one line and without \"/\".");
        if (NetworkId is not { } id || !IsConnected) return Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The network {Name} is not connected.");
        var saved = await _names.ChangeAsync(id, Links.ToList(), device.Link, change, Objects, ct).ConfigureAwait(false);
        if (saved.IsFailure) return saved;
        OnDevicesChanged();
        Events?.Publish(new DeviceRenamedEvent(device));
        return saved;
    }

    // ── How it is connected ─────────────────────────────────────────────────

    /// <summary>Whether it has a map: its devices pass on messages for each other.</summary>
    public virtual bool HasMap => false;

    /// <summary>How the devices are connected, as it is known now. Nothing is sent.</summary>
    public virtual Result<NetworkMap> GetMap() => NoMap();

    /// <summary>Reads again how the devices are connected.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public virtual Task<Result> RefreshMapAsync(CancellationToken cancellationToken = default) => Task.FromResult<Result>(NoMap());

    /// <summary>Sends a device a few messages, and tells how well they arrive. A device that sleeps must be awake.</summary>
    /// <param name="device">The device.</param>
    /// <param name="cancellationToken">Stops the test.</param>
    public virtual Task<Result<LinkTest>> TestLinkAsync(Device device, CancellationToken cancellationToken = default) => Task.FromResult<Result<LinkTest>>(NoMap());

    /// <summary>Lets devices find new ways to the controller. It can take minutes, and the network is slower meanwhile.</summary>
    /// <param name="devices">The devices, or null for all.</param>
    /// <param name="progress">Is told how far it is, or null.</param>
    /// <param name="cancellationToken">Stops it after the device it is working on.</param>
    public virtual Task<Result<RepairResult>> RepairAsync(IReadOnlyList<Device>? devices = null, IProgress<RepairProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<Result<RepairResult>>(NoMap());

    private Error NoMap() => Error.Validation(DeviceProtocolsErrors.NotSupported, $"The devices of the network {Name} do not pass on messages.");

    /// <summary>Asks a device for all of its values again. One that sleeps answers when it wakes up.</summary>
    /// <param name="device">The device.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public abstract Task<Result> RefreshDeviceAsync(Device device, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads devices from the beginning: which product each is, what it can do, and how it is set. It returns at once; <see cref="Device.Reading"/> and
    /// <see cref="DeviceReadingEvent"/> tell how far it is. Those that can be reached come one after the other. One that sleeps goes on as before until it
    /// wakes up, and is read then. Names and rooms stay.
    /// </summary>
    /// <param name="devices">The devices, or null for all. Those that are being read already just go on.</param>
    public virtual Result ReadDevices(IReadOnlyList<Device>? devices = null) => Error.Validation(DeviceProtocolsErrors.NotSupported, $"The network {Name} cannot read its devices again.");

    /// <summary>Reads one device from the beginning, like <see cref="ReadDevices"/>, and waits until that is done. One that sleeps must wake up for it.</summary>
    /// <param name="device">The device.</param>
    /// <param name="cancellationToken">Stops waiting; the device is read all the same.</param>
    /// <returns>The device as it is known now: it may be another object, of the class of its product.</returns>
    public async Task<Result<Device>> ReadDeviceAsync(Device device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        var address = device.Address;
        if (!device.Reading.IsRunning && ReadDevices([device]) is { IsFailure: true } refused) return refused.Error!;
        while (true)
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            if (Links.FirstOrDefault(l => l.Address == address)?.Device is not { } now) return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network any more.");
            if (now.Reading is { IsRunning: false } r) return r.State == ReadingState.Read ? now : Error.Unavailable(DeviceProtocolsErrors.Unreachable, r.Problem ?? $"{now.Name} could not be read.");
        }
    }

    // ── For protocols: what happened ────────────────────────────────────────

    /// <summary>The devices are known: reads their names. Call it before <see cref="IsConnected"/> becomes true.</summary>
    protected void LoadNames()
    {
        if (NetworkId is { } id) _names.Load(id, Links);
    }

    /// <summary>The network is connected.</summary>
    protected void OnConnected()
    {
        OnDevicesChanged();
        Events?.Publish(new NetworkConnectedEvent(this));
    }

    /// <summary>The network lost its connection.</summary>
    protected void OnLost(string reason) => Events?.Publish(new NetworkLostEvent(this, reason));

    /// <summary>A device joined.</summary>
    protected void OnAdded(DeviceLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        OnDevicesChanged();
        Events?.Publish(new DeviceAddedEvent(link.Device));
    }

    /// <summary>A device left. Its name goes with it.</summary>
    protected void OnRemoved(DeviceLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var name = link.Device.Name;
        _states.TryRemove(link.Address, out _);
        GuideRuns.For(link.Device.Key)?.Cancel();
        if (NetworkId is { } id) _ = _names.ChangeAsync(id, Links.Where(l => l.Address != link.Address).ToList(), null, n => n, Objects, CancellationToken.None);
        OnDevicesChanged();
        Events?.Publish(new DeviceRemovedEvent(this, link.Address, name));
    }

    /// <summary>A device was read completely.</summary>
    protected void OnReady(DeviceLink link) => Guard(link, () =>
    {
        _states[link.Address] = link.Device.States.ToDictionary(s => (s.Name, s.Endpoint), s => s.Value);
        OnDevicesChanged();
        Events?.Publish(new DeviceReadyEvent(link.Device));
    });

    /// <summary>Reading a device got further (<see cref="DeviceLink.Reading"/>).</summary>
    protected void OnReading(DeviceLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        Events?.Publish(new DeviceReadingEvent(link.Device, link.Reading));
    }

    /// <summary>A device answers again, or not any more.</summary>
    protected void OnOnline(DeviceLink link, bool isOnline) => Events?.Publish(new DeviceOnlineEvent(link.Device, isOnline));

    /// <summary>Something that a device reported or that was set is different now: finds out which of its states changed.</summary>
    protected void OnValuesChanged(DeviceLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (!link.IsReady) return; // until then values only become known
        Guard(link, () =>
        {
            List<StateChangedEvent> changes = [];
            var known = _states.GetOrAdd(link.Address, _ => []);
            lock (known)
            {
                foreach (var s in link.Device.States)
                {
                    var before = known.GetValueOrDefault((s.Name, s.Endpoint));
                    if (Equals(before, s.Value)) continue;
                    known[(s.Name, s.Endpoint)] = s.Value;
                    changes.Add(new StateChangedEvent(link.Device, s, before));
                }
            }
            foreach (var c in changes)
            {
                Guard(link, () => link.Device.Raise(c));
                Events?.Publish(c);
            }
        });
    }

    /// <summary>A button was used.</summary>
    /// <param name="link">The device.</param>
    /// <param name="number">The number of the button.</param>
    /// <param name="action">What was done with it.</param>
    /// <param name="presses">How often it was pressed in a row.</param>
    /// <param name="slot">The slot of the tag or code it was used with, or null.</param>
    protected void OnButton(DeviceLink link, int number, ButtonAction action, int presses, int? slot = null) => Guard(link, () =>
    {
        var device = link.Device;
        var button = device.Info.Buttons.FirstOrDefault(b => b.Number == number) ?? device.All<IButtons>().SelectMany(b => b.Buttons).FirstOrDefault(b => b.Number == number);
        var e = new ButtonEvent(device, button ?? new DeviceButton(number, $"Button {number}"), action, presses) { Slot = slot };
        Guard(link, () => device.Raise(e));
        Events?.Publish(e);
    });

    /// <summary>A device told something else.</summary>
    protected void OnNotice(DeviceLink link, string name, object? data) => Events?.Publish(new DeviceNoticeEvent(link.Device, name, data));

    // ── As JSON ─────────────────────────────────────────────────────────────

    /// <summary>The name of the file with the devices, in the folder of the network.</summary>
    public const string DevicesFileName = "devices.json";

    private readonly SemaphoreSlim _devicesFile = new(1, 1);
    private int _devicesVersion;

    /// <summary>Every device in plain data: what it is, its settings, functions and guides. Without live values, and without codes or keys.</summary>
    public JsonObject DescribeDevices() => new()
    {
        ["version"] = DeviceJson.Version, ["generated"] = GuideRuns.Time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture), ["network"] = Name, ["protocol"] = Protocol,
        ["objects"] = new JsonArray([.. Objects.Select(o => (JsonNode)new JsonObject { ["id"] = o.Id, ["name"] = o.Name, ["parent"] = o.ParentId, ["path"] = Objects.PathOf(o) })]),
        ["devices"] = new JsonArray([.. Devices.Select(d =>
        {
            // A device class with a mistake must not hide the others.
            try { return (JsonNode)DeviceJson.Describe(d); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Error($"{Name}/{d.Address}: the device could not be described", ex);
                return new JsonObject { ["address"] = d.Address, ["network"] = Name, ["name"] = d.Link.Names.Name ?? d.Address };
            }
        })]),
    };

    /// <summary>Writes <see cref="DescribeDevices"/> to <see cref="DevicesFileName"/>. With <see cref="NetworkConfig.DevicesFile"/> that happens by itself.</summary>
    /// <param name="cancellationToken">Cancels waiting for another write.</param>
    /// <returns>The path of the file.</returns>
    public async Task<Result<string>> SaveDevicesFileAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected) return Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The network {Name} is not connected.");
        try { await _devicesFile.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled."); }
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var path = Path.Combine(DataDirectory, DevicesFileName);
            // Readers see the old file or the new one, never half of one.
            await File.WriteAllTextAsync(path + ".tmp", DeviceJson.ToText(DescribeDevices()), CancellationToken.None).ConfigureAwait(false);
            File.Move(path + ".tmp", path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.NotSaved, $"The file with the devices could not be written: {ex.Message}");
        }
        finally
        {
            _devicesFile.Release();
        }
    }

    /// <summary>What the devices are, are called or can do is different now.</summary>
    protected void OnDevicesChanged()
    {
        if (!_setup.DevicesFile) return;
        // Several devices often change at once: waits a moment, and writes the file once.
        var version = Interlocked.Increment(ref _devicesVersion);
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            if (version != Volatile.Read(ref _devicesVersion)) return;
            // The file is an extra: the network must work without it.
            try
            {
                if (await SaveDevicesFileAsync().ConfigureAwait(false) is var saved && saved.IsFailure && saved.Error!.Code != DeviceProtocolsErrors.NotConnected) Log.Warning($"{Name}: {saved.Error.Message}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"{Name}: the file with the devices could not be made", ex); }
        });
    }

    internal void ObjectsChanged() => OnDevicesChanged();

    internal DeviceEntry? KnownProduct(string id) => Catalog.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && e.Speaks(Protocol));

    internal void FunctionFinished(Device device, string function, Result<DeviceFunctionResult> result) =>
        Events?.Publish(new FunctionFinishedEvent(device, function, result.IsSuccess, result.IsSuccess ? result.Value!.Message : result.Error!.Message));

    // Device classes and applications run in here; their mistakes must not stop the network.
    private void Guard(DeviceLink link, Action action)
    {
        ArgumentNullException.ThrowIfNull(link);
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"{Name}/{link.Address}: telling what the device did failed", ex); }
    }
}
