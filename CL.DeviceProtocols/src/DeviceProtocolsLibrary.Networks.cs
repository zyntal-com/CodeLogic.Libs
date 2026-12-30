using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

// Networks that come and go while the library runs.
public sealed partial class DeviceProtocolsLibrary
{
    private readonly SemaphoreSlim _changing = new(1, 1);

    /// <summary>The guides of the home, e.g. to add a controller. Those of networks and devices are theirs.</summary>
    public HomeGuides Guides => field ??= new HomeGuides(this);

    /// <summary>
    /// The sticks that are recognised by their USB IDs. The package CodeLogic.DeviceProtocols.Catalog adds its own with <c>UseCatalog()</c>. The
    /// first one that fits counts.
    /// </summary>
    public List<StickEntry> Sticks { get; } = [];

    /// <summary>Lists the serial ports; another list in tests.</summary>
    public Func<IReadOnlyList<SerialPortInfo>> Ports { get; set; } = SerialPorts.List;

    /// <summary>The ports that no network uses, those with a known stick first. Nothing is opened or sent.</summary>
    public IReadOnlyList<FreePort> FindPorts()
    {
        var used = (_config?.Networks ?? []).Where(n => n is { Enabled: true } && !string.IsNullOrWhiteSpace(n.Port)).Select(n => n.Port.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Ports().Where(p => !used.Contains(p.Port) && !used.Contains(p.Device)).Select(p => new FreePort(p, Sticks.FirstOrDefault(s => s.Matches(p)))).OrderBy(p => p.Stick is null)];
    }

    /// <summary>Asks a controller what it is, and closes the connection again. Nothing is changed. A port that a network uses cannot be asked.</summary>
    /// <param name="protocol">In which protocol.</param>
    /// <param name="config">Its port or host.</param>
    /// <param name="cancellationToken">Stops asking.</param>
    public async Task<Result<FoundController>> ReadControllerAsync(IProtocol protocol, NetworkConfig config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        ArgumentNullException.ThrowIfNull(config);
        if (_context is not { } context) return NotStarted();
        if (config.Connection is null) return Error.Validation(DeviceProtocolsErrors.Invalid, "A port or a host is needed.");
        return await protocol.ReadControllerAsync(config, [.. OwnDevices, .. Catalog], context.DataDirectory, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds a network while the library runs: it is connected, and saved in the configuration. When its controller does not answer, nothing is added.
    /// </summary>
    /// <param name="config">Its settings.</param>
    /// <param name="cancellationToken">Stops waiting for the controller.</param>
    public async Task<Result<Network>> AddNetworkAsync(NetworkConfig config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        await _changing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_context is not { } context || _config is not { } now) return NotStarted();
            if (!now.Enabled) return Error.Conflict(DeviceProtocolsErrors.Refused, $"{Manifest.Name} is disabled in the configuration.");
            if (config.Connection is null) return Error.Validation(DeviceProtocolsErrors.Invalid, "A port or a host is needed.");
            // The default configuration has an entry without a port, only as an example.
            var next = With(now, [.. now.Networks.Where(n => n is not null && (n.Connection is not null || !(n.Name == "Home" || n.Name.Equals(config.Name, StringComparison.OrdinalIgnoreCase)))), config]);
            if (next.Validate() is { IsValid: false } v) return Error.Validation(DeviceProtocolsErrors.Invalid, string.Join(" ", v.FieldErrors.Select(e => e.Message)));
            if (ProtocolOf(config) is not { } protocol) return Error.Validation(DeviceProtocolsErrors.Invalid, $"The protocol '{config.Protocol}' is not known.");
            if (protocol.Check(config, "network").ToList() is { Count: > 0 } wrong) return Error.Validation(DeviceProtocolsErrors.Invalid, string.Join(" ", wrong.Select(e => e.Message)));

            var made = Make(protocol, config, context);
            if (made.IsFailure) return made.Error!;
            var network = made.Value!;
            // It is there before it connects, so that whoever hears of it finds it.
            _networks = new(_networks, StringComparer.OrdinalIgnoreCase) { [network.Name] = network };
            var problem = await StartAndSaveAsync().ConfigureAwait(false);
            if (problem is null) return network;
            _networks = new(_networks.Where(n => n.Value != network), StringComparer.OrdinalIgnoreCase);
            await network.DisposeAsync().ConfigureAwait(false);
            context.Events.Publish(new NetworkRemovedEvent(network.Name));
            return problem;

            async Task<Error?> StartAndSaveAsync()
            {
                context.Events.Publish(new NetworkAddedEvent(network));
                try
                {
                    var started = await network.StartAsync(cancellationToken).ConfigureAwait(false);
                    if (started.IsFailure) return started.Error;
                    return await SaveAsync(context, next).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
            }
        }
        finally { _changing.Release(); }
    }

    /// <summary>Stops a network and takes it out of the configuration. Its folder with keys and names stays, so it can be added again.</summary>
    /// <param name="name">The network, in any case.</param>
    public async Task<Result> RemoveNetworkAsync(string name)
    {
        await _changing.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_context is not { } context || _config is not { } now) return NotStarted();
            var found = Network(name);
            if (found.IsFailure) return found.Error!;
            var network = found.Value!;
            if (await SaveAsync(context, With(now, [.. now.Networks.Where(n => n?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) != true)])).ConfigureAwait(false) is { } problem) return problem;
            _networks = new(_networks.Where(n => n.Value != network), StringComparer.OrdinalIgnoreCase);
            await network.DisposeAsync().ConfigureAwait(false);
            context.Events.Publish(new NetworkRemovedEvent(network.Name));
            return Result.Success();
        }
        finally { _changing.Release(); }
    }

    /// <summary>The port or host of a network, e.g. "COM3", or null.</summary>
    /// <param name="network">The network, in any case.</param>
    public string? ConnectionOf(string network) => ConfigOf(network)?.Connection;

    internal bool HasNetwork(string name) => _config?.Networks.Any(n => n is not null && n.Connection is not null && n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == true;

    internal string FolderOf(string name) => Path.Combine(_context?.DataDirectory ?? "", name);

    private static Error NotStarted() => Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The library is not started.");

    private static DeviceProtocolsConfig With(DeviceProtocolsConfig config, List<NetworkConfig> networks) => new() { Enabled = config.Enabled, CheckForNewDevices = config.CheckForNewDevices, Networks = networks };

    private async Task<Error?> SaveAsync(CodeLogic.Framework.Libraries.LibraryContext context, DeviceProtocolsConfig config)
    {
        try
        {
            await context.Configuration.SaveAsync(config).ConfigureAwait(false);
            _config = config;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.NotSaved, $"The configuration could not be saved: {ex.Message}");
        }
    }

    private Result<Network> Make(IProtocol protocol, NetworkConfig config, CodeLogic.Framework.Libraries.LibraryContext context) =>
        protocol.Create(config, new NetworkSetup(config.Name, Path.Combine(context.DataDirectory, config.Name))
        {
            Log = context.Logger, Events = context.Events, Objects = Objects, GuideRuns = GuideRuns, DevicesFile = config.DevicesFile, Catalog = () => [.. OwnDevices, .. Catalog],
        }, context.LogsDirectory);
}
