using CL.ZWave.Serial.Host;
using CL.ZWave.Cc;
using CL.ZWave.Controller;
using CL.ZWave.Devices;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.ZWave.Library;

/// <summary>
/// <b>CL.ZWave</b>: CodeLogic library for one or more Z-Wave controllers (USB sticks or serial-over-TCP bridges), with
/// S2 and S0, a generic node interview, values and events. A port of zwave-js without its device database.
/// <para>
/// Lifecycle:
/// <list type="number">
///   <item><description><b>Configure</b>: registers <see cref="ZWaveConfig"/> (config.zwave.json, an array of
///     controllers).</description></item>
///   <item><description><b>Initialize</b>: validates the config and loads (or creates) each controller's network keys
///     in <c>&lt;name&gt;/keys.json</c> in the data directory.</description></item>
///   <item><description><b>Start</b>: starts every enabled controller in parallel. A missing controller does not fail
///     the start: it keeps reconnecting in the background and the health check reports it.</description></item>
///   <item><description><b>Stop</b>: saves each network cache and closes the controllers.</description></item>
/// </list>
/// Values, node status and readiness are published on the CodeLogic event bus (<see cref="ZWaveValueChangedEvent"/>
/// and the other records in ZWaveEvents.cs), each carrying the controller's name.
/// </para>
/// </summary>
public sealed class ZWaveLibrary : ILibrary, IAsyncDisposable
{
    /// <inheritdoc/>
    public LibraryManifest Manifest { get; } = new()
    {
        Id = "CL.ZWave",
        Name = "Z-Wave Library",
        Version = CL.Internal.InternalLibraryVersion.Current,
        Description = "Z-Wave controllers with Security S2/S0, node interview, values and events",
        Author = "Zyntal.com",
        Tags = ["zwave", "z-wave", "s2", "iot", "home-automation"],
    };

    private readonly Dictionary<string, ZWaveController> _controllers = new(StringComparer.OrdinalIgnoreCase);
    private LibraryContext? _context;
    private ZWaveConfig? _config;
    private string? _defaultName;

    /// <summary>The configured, enabled controllers by name (case-insensitive).</summary>
    public IReadOnlyDictionary<string, ZWaveController> Controllers => _controllers;

    /// <summary>
    /// Callbacks for S2 inclusion (grant classes, enter the PIN), used when an inclusion does not pass its own. Set them
    /// before Start; they apply to every controller.
    /// </summary>
    public InclusionUserCallbacks? InclusionUserCallbacks { get; set; }

    /// <summary>
    /// Every log line of every controller, as it is written, for live log views. Attach it before Start to also get
    /// the start-up lines. While a handler is attached, Debug and Trace lines are produced even when the log level
    /// keeps them out of the files.
    /// </summary>
    public event Action<ZWaveLogEntry>? LogWritten;

    /// <summary>
    /// Every serial frame and decoded node command of every controller, for live serial monitors: the entry and the
    /// controller's name. Attach before Start to also get the start-up frames.
    /// </summary>
    public event Action<string, SerialTraceEntry>? SerialTraced;

    /// <summary>
    /// The application's device handlers written in code, checked before device files.
    /// Add them before Start; they apply to every controller.
    /// </summary>
    public List<DeviceDefinition> Devices { get; } = [];

    /// <summary>
    /// The device files used by every controller. Folders from <see cref="ZWaveConfig.DeviceFolders"/> are added
    /// during initialization; folders or files the application adds before that come first and so win.
    /// </summary>
    public Devices.Files.DeviceRepository DeviceRepository { get; } = new();

    /// <summary>The default controller (<see cref="ZWaveConfig.DefaultController"/>, else the first enabled one).</summary>
    public Result<ZWaveController> Controller() =>
        _defaultName is not null && _controllers.TryGetValue(_defaultName, out var c)
            ? c
            : Error.NotFound(ZWaveErrors.ControllerNotFound, "No Z-Wave controller is configured.");

    /// <summary>A controller by name (case-insensitive).</summary>
    public Result<ZWaveController> Controller(string name) =>
        _controllers.TryGetValue(name, out var c)
            ? c
            : Error.NotFound(ZWaveErrors.ControllerNotFound, $"Z-Wave controller '{name}' is not configured or not enabled.");

    // ── Phase 1: Configure ────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnConfigureAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        context.Logger.Info($"Configuring {Manifest.Name} v{Manifest.Version}");
        context.Configuration.Register<ZWaveConfig>("zwave");
        return Task.CompletedTask;
    }

    // ── Phase 2: Initialize ───────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnInitializeAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        var config = context.Configuration.Get<ZWaveConfig>();
        _config = config;
        if (!config.Enabled)
        {
            context.Logger.Warning($"{Manifest.Name} is disabled in configuration — skipping initialization.");
            return Task.CompletedTask;
        }
        var validation = config.Validate();
        if (!validation.IsValid)
            throw new InvalidOperationException($"{Manifest.Name} configuration is invalid: {string.Join("; ", validation.Errors)}");

        foreach (var folder in config.DeviceFolders)
        {
            var full = Path.GetFullPath(folder, AppContext.BaseDirectory);
            var added = DeviceRepository.AddFolder(full);
            context.Logger.Info($"{Manifest.Name}: {added} device file(s) from {full}");
        }
        foreach (var error in DeviceRepository.Errors)
            context.Logger.Warning($"{Manifest.Name}: device file skipped: {error}");

        foreach (var c in config.EnabledControllers)
        {
            if (!c.IsConfigured)
            {
                context.Logger.Warning($"{Manifest.Name}: controller '{c.Name}' has no port or TCP host — it stays off until one is set.");
                continue;
            }
            var folder = Path.Combine(context.DataDirectory, c.Name);
            var keys = ZWaveKeyStore.LoadOrCreate(Path.Combine(folder, ZWaveKeyStore.FileName));
            if (keys.IsFailure) throw new InvalidOperationException($"{Manifest.Name} ({c.Name}): {keys.Error!.Message}");
            var controller = new ZWaveController(c, keys.Value!, folder, context.Logger, context.Events, () => InclusionUserCallbacks, () => [.. Devices], DeviceRepository, context.LogsDirectory);
            var name = c.Name;
            controller.ForwardSerial(e => SerialTraced?.Invoke(name, e), () => SerialTraced is not null);
            controller.ForwardLog(e => LogWritten?.Invoke(e), () => LogWritten is not null);
            _controllers[c.Name] = controller;
            context.Logger.Info($"{Manifest.Name}: controller '{c.Name}' on {c.Endpoint}");
        }
        _defaultName = !string.IsNullOrWhiteSpace(config.DefaultController) ? config.DefaultController : _controllers.Keys.FirstOrDefault();
        return Task.CompletedTask;
    }

    // ── Phase 3: Start ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task OnStartAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        await Task.WhenAll(_controllers.Values.Select(async c =>
        {
            var started = await c.StartAsync().ConfigureAwait(false);
            if (started.IsFailure)
                context.Logger.Warning($"{Manifest.Name}: controller '{c.Name}' not available yet ({started.Error!.Message}); retrying every {c.Config.ReconnectSeconds} s");
        })).ConfigureAwait(false);
        context.Logger.Info($"{Manifest.Name} started ({_controllers.Count} controller(s))");
    }

    // ── Phase 4: Stop ─────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task OnStopAsync()
    {
        _context?.Logger.Info($"Stopping {Manifest.Name}");
        await DisposeAsync().ConfigureAwait(false);
        _context?.Logger.Info($"{Manifest.Name} stopped");
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() =>
        await Task.WhenAll(_controllers.Values.Select(c => c.StopAsync())).ConfigureAwait(false);

    /// <inheritdoc/>
    public void Dispose() => CL.Internal.AsyncCleanup.Observe(DisposeAsync().AsTask(), _context?.Logger);

    // ── Health check ──────────────────────────────────────────────────────────

    /// <summary>The worst status of all controllers, with each one's summary.</summary>
    public Task<HealthStatus> HealthCheckAsync()
    {
        if (_config is not { Enabled: true }) return Task.FromResult(HealthStatus.Healthy($"{Manifest.Name} is disabled"));
        if (_controllers.Count == 0) return Task.FromResult(HealthStatus.Degraded("No Z-Wave controller configured (port or tcpHost)."));
        var all = _controllers.Values.Select(c => c.Health()).ToList();
        var message = string.Join(" | ", all.Select(h => h.Message));
        if (all.Any(h => h.Status == HealthStatusLevel.Unhealthy)) return Task.FromResult(HealthStatus.Unhealthy(message));
        if (all.Any(h => h.Status == HealthStatusLevel.Degraded)) return Task.FromResult(HealthStatus.Degraded(message));
        return Task.FromResult(HealthStatus.Healthy(message));
    }

    // ── Shortcuts to the default controller ───────────────────────────────────

    /// <summary>Sets a value on the default controller's network.</summary>
    public Task<Result> SetValueAsync(ushort nodeId, ValueId valueId, object? value, ValueSetOptions? options = null, CancellationToken cancellationToken = default)
    {
        var c = Controller();
        return c.IsFailure ? Task.FromResult<Result>(c.Error!) : c.Value!.SetValueAsync(nodeId, valueId, value, options, cancellationToken);
    }

    /// <summary>Polls a value on the default controller's network.</summary>
    public Task<Result<object?>> PollValueAsync(ushort nodeId, ValueId valueId, CancellationToken cancellationToken = default)
    {
        var c = Controller();
        return c.IsFailure ? Task.FromResult<Result<object?>>(c.Error!) : c.Value!.PollValueAsync(nodeId, valueId, cancellationToken);
    }
}
