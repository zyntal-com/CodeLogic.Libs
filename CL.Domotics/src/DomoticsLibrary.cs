using CL.Domotics.Guides;
using CL.Domotics.Home;
using CodeLogic.Core.Events;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.Domotics;

/// <summary>
/// <b>CL.Domotics</b>: one library for everything in a smart home. It has any number of networks, each with a protocol, and one way to work
/// with all their devices: <see cref="Devices"/>, <see cref="Find"/>, <see cref="RunAsync"/>, <see cref="Objects"/> and
/// <see cref="GuideRuns"/>. What happens is published on the event bus, with the same events for every protocol.
/// </summary>
public sealed partial class DomoticsLibrary : ILibrary, IAsyncDisposable
{
    private readonly Dictionary<string, Network> _networks = new(StringComparer.OrdinalIgnoreCase);
    private LibraryContext? _context;
    private DomoticsConfig? _config;

    /// <summary>Creates the library with every protocol it has.</summary>
    public DomoticsLibrary()
    {
        AddBuiltIn(Protocols);
        GuideRuns.Changed += (run, step) => _context?.Events.Publish(new GuideStepEvent(run, step));
        GuideRuns.Failed += (what, ex) => _context?.Logger.Error($"{Manifest.Name}: {what} failed", ex);
        Objects.Changed += () =>
        {
            foreach (var n in _networks.Values) n.ObjectsChanged();
            _context?.Events.Publish(new ObjectsChangedEvent());
        };
    }

    // In Protocols/BuiltIn.cs, the only place that knows them all.
    static partial void AddBuiltIn(List<IProtocol> protocols);

    /// <inheritdoc/>
    public LibraryManifest Manifest { get; } = new()
    {
        Id = "CL.Domotics",
        Name = "Domotics Library",
        Version = CL.Internal.InternalLibraryVersion.Current,
        Description = "One way to work with every device in the house: settings, functions, states and guided setup",
        Author = "Zyntal.com",
        Tags = ["domotics", "smart-home", "home-automation", "iot", "zwave"],
    };

    // ── Before the start ────────────────────────────────────────────────────

    /// <summary>The protocols. Another one can be added before the library is initialized.</summary>
    public List<IProtocol> Protocols { get; } = [];

    /// <summary>Your own device classes. They win over <see cref="Catalog"/>. Add them before the start.</summary>
    public List<DeviceEntry> OwnDevices { get; } = [];

    /// <summary>The device classes of a collection. The package CodeLogic.Domotics.Devices adds its own with <c>UseDevices()</c>.</summary>
    public List<DeviceEntry> Catalog { get; } = [];

    /// <summary>Looks for a newer version of a package with devices, when <see cref="DomoticsConfig.CheckForNewDevices"/> is on.</summary>
    public List<Func<CancellationToken, Task<Result<NewDevices?>>>> NewDevicesChecks { get; } = [];

    // ── The home ────────────────────────────────────────────────────────────

    /// <summary>The networks by name, in any case.</summary>
    public IReadOnlyDictionary<string, Network> Networks => _networks;

    /// <summary>The objects of the home: buildings, floors, rooms. One tree for the devices of all networks.</summary>
    public HomeObjects Objects { get; } = new();

    /// <summary>The guides that are running.</summary>
    public GuideRuns GuideRuns { get; } = new();

    /// <summary>A network by name, in any case.</summary>
    public Result<Network> Network(string name) => _networks.TryGetValue(name, out var n) ? n
        : Error.NotFound(DomoticsErrors.NetworkNotFound, $"There is no network \"{name}\", or it is not enabled.");

    /// <summary>Every device of every network, also those that no catalogue knows.</summary>
    public IReadOnlyList<Device> Devices => [.. _networks.Values.SelectMany(n => n.Devices)];

    /// <summary>A device by its name, the end of its path ("Kitchen/Lamp"), its key ("House/5"), or its address when only one network has it.</summary>
    public Result<Device> Find(string name) => Finder.Find(Devices, name);

    /// <summary>The devices in an object of the home, and in everything that is in it: a floor has those of its rooms.</summary>
    /// <param name="item">The object, or null for devices that are in none.</param>
    /// <param name="direct">Whether only what is directly in it counts.</param>
    public IReadOnlyList<Device> DevicesIn(HomeObject? item, bool direct = false) => Finder.In(Devices, Objects, item, direct);

    /// <summary>What the devices of an object say together: how many are on, the average temperature, the power in all.</summary>
    /// <param name="item">The object, or null for the whole home.</param>
    public IReadOnlyList<SummaryLine> Summary(HomeObject? item = null) => Summaries.Of(Finder.Counted(Devices, Objects, item));

    /// <summary>Everything that can do something, with its device: <c>All&lt;ISwitch&gt;()</c> has every switch and every outlet.</summary>
    /// <typeparam name="T">The contract, e.g. <see cref="ISwitch"/>.</typeparam>
    public IReadOnlyList<(Device Device, T Part)> All<T>() where T : class, IDeviceCapability => [.. Devices.SelectMany(d => d.All<T>().Select(p => (d, p)))];

    /// <summary>Runs a function of a device by name, e.g. for a spoken command. It does not wait for a device that sleeps (see <see cref="Device.RunAsync"/>).</summary>
    /// <param name="device">The device (see <see cref="Find"/>).</param>
    /// <param name="function">The function, e.g. "turnOn".</param>
    /// <param name="arguments">Its arguments, or null.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<DeviceFunctionResult>> RunAsync(string device, string function, DeviceArguments? arguments = null, CancellationToken cancellationToken = default)
    {
        var found = Find(device);
        return found.IsFailure ? found.Error! : await found.Value!.RunAsync(function, arguments, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a function on every device that has it, and on every output of it. Nothing waits for sleeping devices.</summary>
    /// <param name="devices">The devices, or null for all.</param>
    /// <param name="function">The function, e.g. "turnOff".</param>
    /// <param name="arguments">Its arguments, or null.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<IReadOnlyList<DeviceRunResult>> RunForAllAsync(IEnumerable<Device>? devices, string function, DeviceArguments? arguments = null, CancellationToken cancellationToken = default) =>
        Finder.RunForAllAsync(devices ?? Devices, function, arguments, cancellationToken);

    // ── Lifecycle ───────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnConfigureAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        context.Configuration.Register<DomoticsConfig>("domotics");
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task OnInitializeAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        var config = _config = context.Configuration.Get<DomoticsConfig>();
        // The library can be started again: the networks of the last time go first.
        foreach (var old in _networks.Values) await old.DisposeAsync().ConfigureAwait(false);
        _networks.Clear();
        if (!config.Enabled)
        {
            context.Logger.Warning($"{Manifest.Name} is disabled in the configuration.");
            return;
        }
        var errors = config.Validate() is { IsValid: false } v ? v.Errors.ToList() : [];
        foreach (var (n, i) in config.Networks.Select((n, i) => (n, i)).Where(x => x.n is { Enabled: true }))
        {
            if (ProtocolOf(n) is { } p) errors.AddRange(p.Check(n, $"networks[{i}]").Select(e => $"{e.Path}: {e.Message}"));
            else errors.Add($"networks[{i}].protocol: '{n.Protocol}' is not known. It must be one of: {string.Join(", ", Protocols.Select(x => x.Name))}.");
        }
        if (errors.Count > 0) throw new InvalidOperationException($"The configuration of {Manifest.Name} is not valid: {string.Join("; ", errors)}");

        foreach (var p in Protocols) p.Prepare([.. config.EnabledNetworks.Where(n => ProtocolOf(n) == p)], context.DataDirectory, context.Logger);
        var objects = Objects.Load(Path.Combine(context.DataDirectory, HomeObjects.FileName));
        if (objects.IsFailure) context.Logger.Error($"{Manifest.Name}: {objects.Error!.Message}");

        foreach (var n in config.EnabledNetworks)
        {
            if (n.Connection is null)
            {
                context.Logger.Warning($"{Manifest.Name}: the network '{n.Name}' has no port or TCP host. It stays off until one is set.");
                continue;
            }
            var protocol = ProtocolOf(n)!;
            var made = protocol.Create(n, new NetworkSetup(n.Name, Path.Combine(context.DataDirectory, n.Name))
            {
                Log = context.Logger, Events = context.Events, Objects = Objects, GuideRuns = GuideRuns, DevicesFile = n.DevicesFile, Catalog = () => [.. OwnDevices, .. Catalog],
            }, context.LogsDirectory);
            if (made.IsFailure) throw new InvalidOperationException($"{Manifest.Name}: the network '{n.Name}': {made.Error!.Message}");
            _networks[n.Name] = made.Value!;
            context.Logger.Info($"{Manifest.Name}: the network '{n.Name}' ({protocol.Label}) on {n.Connection}");
        }
    }

    private IProtocol? ProtocolOf(NetworkConfig config) => Protocols.FirstOrDefault(p => p.Name.Equals(config.Protocol, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc/>
    public async Task OnStartAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        await Task.WhenAll(_networks.Values.Select(async n =>
        {
            var started = await n.StartAsync().ConfigureAwait(false);
            if (started.IsFailure) context.Logger.Warning($"{Manifest.Name}: the network '{n.Name}' is not there yet ({started.Error!.Message}). It is looked for in the background.");
        })).ConfigureAwait(false);
        context.Logger.Info($"{Manifest.Name} started with {_networks.Count} network(s)");
        if (_config is { Enabled: true, CheckForNewDevices: true }) _ = Task.Run(() => CheckForNewDevicesAsync(context), CancellationToken.None);
    }

    /// <inheritdoc/>
    public async Task OnStopAsync()
    {
        // A guide may still have to take something back, so the networks go last.
        await GuideRuns.StopAllAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await Task.WhenAll(_networks.Values.Select(n => n.StopAsync())).ConfigureAwait(false);
        _context?.Logger.Info($"{Manifest.Name} stopped");
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (var n in _networks.Values) await n.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Dispose() => CL.Internal.AsyncCleanup.Observe(DisposeAsync().AsTask(), _context?.Logger);

    /// <summary>The worst state of all networks, with what each one says.</summary>
    public Task<HealthStatus> HealthCheckAsync()
    {
        if (_config is not { Enabled: true }) return Task.FromResult(HealthStatus.Healthy($"{Manifest.Name} is disabled"));
        if (_networks.Count == 0) return Task.FromResult(HealthStatus.Degraded("No network has a port or a TCP host."));
        var all = _networks.Values.Select(n => n.Health()).ToList();
        var message = string.Join(" | ", all.Select(h => h.Message));
        return Task.FromResult(all.Any(h => h.Status == HealthStatusLevel.Unhealthy) ? HealthStatus.Unhealthy(message)
            : all.Any(h => h.Status == HealthStatusLevel.Degraded) ? HealthStatus.Degraded(message) : HealthStatus.Healthy(message));
    }

    // In the background: without internet everything else works the same.
    private async Task CheckForNewDevicesAsync(LibraryContext context)
    {
        foreach (var check in NewDevicesChecks.ToList())
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var r = await check(limit.Token).ConfigureAwait(false);
                if (r.IsFailure) context.Logger.Debug($"{Manifest.Name}: looking for new devices failed: {r.Error!.Message}");
                else if (r.Value is { } found)
                {
                    context.Logger.Info($"{Manifest.Name}: {found.Package} {found.Latest} is there (in use: {found.Current}); it may know more devices");
                    context.Events.Publish(new NewDevicesEvent(found));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { context.Logger.Debug($"{Manifest.Name}: looking for new devices failed: {ex.Message}"); }
        }
    }
}

/// <summary>A newer version of a package with devices.</summary>
/// <param name="Package">The package.</param>
/// <param name="Current">The version in use.</param>
/// <param name="Latest">The newest version.</param>
public sealed record NewDevices(string Package, string Current, string Latest);

/// <summary>There is a newer version of a package with devices.</summary>
/// <param name="Found">The package and its versions.</param>
public sealed record NewDevicesEvent(NewDevices Found) : IEvent;
