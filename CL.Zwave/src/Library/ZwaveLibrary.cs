using CL.Zwave.Cc;
using CL.Zwave.Driver;
using CL.Zwave.Nodes;
using CL.Zwave.Serial.Host;
using CL.Zwave.Transport;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.Zwave.Library;

/// <summary>
/// <b>CL.Zwave</b>: CodeLogic library for a Z-Wave controller (USB stick or serial-over-TCP bridge), with S2 and S0,
/// a generic node interview, values and events. A port of zwave-js without its device database.
/// <para>
/// Lifecycle:
/// <list type="number">
///   <item><description><b>Configure</b>: registers <see cref="ZwaveConfig"/> (config.zwave.json).</description></item>
///   <item><description><b>Initialize</b>: validates the config and loads (or creates) the network keys in
///     <c>keys.json</c> in the data directory.</description></item>
///   <item><description><b>Start</b>: opens the controller, reads its identity, restores the network cache and starts
///     interviewing nodes that are not ready, in the background. A missing controller does not fail the start: the
///     library keeps trying every <see cref="ZwaveConfig.ReconnectSeconds"/> and the health check reports it.</description></item>
///   <item><description><b>Stop</b>: saves the network cache and closes the controller.</description></item>
/// </list>
/// Values, node status and readiness are published on the CodeLogic event bus (<see cref="ZwaveValueChangedEvent"/>
/// and the other records in ZwaveEvents.cs) and are also available as .NET events on <see cref="Driver"/>.
/// </para>
/// </summary>
public sealed class ZwaveLibrary : ILibrary, IAsyncDisposable
{
    /// <inheritdoc/>
    public LibraryManifest Manifest { get; } = new()
    {
        Id = "CL.Zwave",
        Name = "Z-Wave Library",
        Version = CL.Internal.InternalLibraryVersion.Current,
        Description = "Z-Wave controller with Security S2/S0, node interview, values and events",
        Author = "Zyntal.com",
        Tags = ["zwave", "z-wave", "s2", "iot", "home-automation"],
    };

    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private LibraryContext? _context;
    private ZwaveConfig? _config;
    private ZwaveKeyStore? _keys;
    private SerialApiHost? _host;
    private ZwaveDriver? _driver;
    private CancellationTokenSource? _cts;
    private Task? _background;
    private string? _lastError;

    /// <summary>The driver while the controller is connected, else null.</summary>
    public ZwaveDriver? Driver => _driver;

    /// <summary>Whether the controller is connected and started.</summary>
    public bool IsConnected => _driver is not null && _host is not null;

    /// <summary>
    /// Callbacks for S2 inclusion (grant classes, enter the PIN), used when an inclusion does not pass its own. Set them
    /// before Start.
    /// </summary>
    public Controller.InclusionUserCallbacks? InclusionUserCallbacks { get; set; }

    /// <summary>The last connection error, if any.</summary>
    public string? LastError => _lastError;

    // ── Phase 1: Configure ────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnConfigureAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        context.Logger.Info($"Configuring {Manifest.Name} v{Manifest.Version}");
        context.Configuration.Register<ZwaveConfig>("zwave");
        return Task.CompletedTask;
    }

    // ── Phase 2: Initialize ───────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnInitializeAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        var config = context.Configuration.Get<ZwaveConfig>();
        _config = config;
        if (!config.Enabled)
        {
            context.Logger.Warning($"{Manifest.Name} is disabled in configuration — skipping initialization.");
            return Task.CompletedTask;
        }
        var validation = config.Validate();
        if (!validation.IsValid)
            throw new InvalidOperationException($"{Manifest.Name} configuration is invalid: {string.Join("; ", validation.Errors)}");

        if (!config.IsConfigured)
        {
            context.Logger.Warning($"{Manifest.Name}: no serial port or TCP host in config.zwave.json — the controller stays off until one is set.");
            return Task.CompletedTask;
        }
        var keys = ZwaveKeyStore.LoadOrCreate(Path.Combine(context.DataDirectory, ZwaveKeyStore.FileName));
        if (keys.IsFailure) throw new InvalidOperationException($"{Manifest.Name}: {keys.Error!.Message}");
        _keys = keys.Value;
        context.Logger.Info($"{Manifest.Name} initialized ({Endpoint(config)})");
        return Task.CompletedTask;
    }

    // ── Phase 3: Start ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task OnStartAsync(LibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        if (_config is not { Enabled: true } || !_config.IsConfigured) return;
        _cts = new CancellationTokenSource();
        var connected = await ConnectAsync(_cts.Token).ConfigureAwait(false);
        if (connected.IsFailure)
            context.Logger.Warning($"{Manifest.Name}: controller not available yet ({connected.Error!.Message}); retrying every {_config.ReconnectSeconds} s");
        _background = Task.Run(() => SuperviseAsync(_cts.Token));
        context.Logger.Info($"{Manifest.Name} started");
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
    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            if (_background is not null)
            {
                try { await _background.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            _cts.Dispose();
            _cts = null;
            _background = null;
        }
        await DisconnectAsync(saveCache: true).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Dispose() => CL.Internal.AsyncCleanup.Observe(DisposeAsync().AsTask(), _context?.Logger);

    // ── Health check ──────────────────────────────────────────────────────────

    /// <summary>
    /// Healthy when the controller is connected; Degraded when nodes are dead or the queue is long; Unhealthy when the
    /// controller cannot be reached.
    /// </summary>
    public Task<HealthStatus> HealthCheckAsync()
    {
        if (_config is not { Enabled: true }) return Task.FromResult(HealthStatus.Healthy($"{Manifest.Name} is disabled"));
        if (!_config.IsConfigured) return Task.FromResult(HealthStatus.Degraded("No Z-Wave controller configured (port or tcpHost)."));
        var driver = _driver;
        if (driver is null) return Task.FromResult(HealthStatus.Unhealthy($"Z-Wave controller not connected: {_lastError ?? "starting"}"));
        var nodes = driver.Nodes.Values.Where(n => n.Id != driver.Context.OwnNodeId).ToList();
        var dead = nodes.Where(n => n.Status == NodeStatus.Dead).Select(n => n.Id).ToList();
        var summary = $"home {driver.Context.HomeId:X8}, {nodes.Count} node(s), {nodes.Count(n => n.IsReady)} ready";
        if (driver.QueueLength > 50) return Task.FromResult(HealthStatus.Degraded($"{summary}; {driver.QueueLength} commands queued"));
        if (dead.Count > 0) return Task.FromResult(HealthStatus.Degraded($"{summary}; dead: {string.Join(", ", dead)}"));
        return Task.FromResult(HealthStatus.Healthy(summary));
    }

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>Sets a writeable value of a node (see <see cref="ZwaveDriver.SetValueAsync"/>).</summary>
    public Task<Result> SetValueAsync(ushort nodeId, ValueId valueId, object? value, ValueSetOptions? options = null, CancellationToken cancellationToken = default) =>
        _driver is { } d
            ? d.SetValueAsync(nodeId, valueId, value, options, cancellationToken)
            : Task.FromResult<Result>(Error.Unavailable(ZwaveErrors.NotConnected, "The Z-Wave controller is not connected."));

    /// <summary>Refreshes a value from the node (see <see cref="ZwaveDriver.PollValueAsync"/>).</summary>
    public Task<Result<object?>> PollValueAsync(ushort nodeId, ValueId valueId, CancellationToken cancellationToken = default) =>
        _driver is { } d
            ? d.PollValueAsync(nodeId, valueId, cancellationToken)
            : Task.FromResult<Result<object?>>(Error.Unavailable(ZwaveErrors.NotConnected, "The Z-Wave controller is not connected."));

    /// <summary>Saves the network cache now.</summary>
    public async Task<Result> SaveCacheAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is not { } d || _context is null) return Error.Unavailable(ZwaveErrors.NotConnected, "The Z-Wave controller is not connected.");
        return await d.SaveCacheAsync(CachePath(d), cancellationToken).ConfigureAwait(false);
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    private static string Endpoint(ZwaveConfig c) => string.IsNullOrWhiteSpace(c.Port) ? $"tcp://{c.TcpHost}:{c.TcpPort}" : c.Port;

    private string CachePath(ZwaveDriver d) => Path.Combine(_context!.DataDirectory, NetworkCache.FileName(d.Context.HomeId));

    private async Task<Result> ConnectAsync(CancellationToken ct)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_driver is not null) return Result.Success();
            var config = _config!;
            var log = _context!.Logger;
            IZwaveTransport transport = string.IsNullOrWhiteSpace(config.Port)
                ? new TcpTransport(config.TcpHost, config.TcpPort)
                : new SerialPortTransport(config.Port);
            var host = new SerialApiHost(transport, logger: log);
            var started = await host.StartAsync(ct).ConfigureAwait(false);
            if (started.IsFailure)
            {
                await host.DisposeAsync().ConfigureAwait(false);
                _lastError = started.Error!.Message;
                return started;
            }
            var driver = new ZwaveDriver(host, new ZwaveDriverOptions
            {
                NetworkKeys = _keys!.NetworkKeys,
                LongRangeNetworkKeys = _keys.LongRangeKeys,
                ReportTimeout = TimeSpan.FromMilliseconds(config.ReportTimeoutMs),
                MaxSendAttempts = config.SendAttempts,
                InclusionUserCallbacks = InclusionUserCallbacks,
            }, log);
            var identity = await driver.StartAsync(ct).ConfigureAwait(false);
            if (identity.IsFailure)
            {
                await driver.DisposeAsync().ConfigureAwait(false);
                await host.DisposeAsync().ConfigureAwait(false);
                _lastError = identity.Error!.Message;
                return identity;
            }
            Wire(driver);
            _host = host;
            _driver = driver;
            _lastError = null;
            if (config.UseCache)
            {
                var cache = await driver.LoadCacheAsync(CachePath(driver), ct).ConfigureAwait(false);
                if (cache.IsFailure) log.Warning($"{Manifest.Name}: network cache ignored: {cache.Error!.Message}");
            }
            log.Info($"{Manifest.Name}: controller ready, home {driver.Context.HomeId:X8}, node {driver.Context.OwnNodeId}, {driver.Identity!.AllNodeIds.Count()} node(s)");
            _context.Events.Publish(new ZwaveControllerReadyEvent(driver.Context.HomeId, driver.Context.OwnNodeId, driver.Identity!.AllNodeIds.Count()));
            if (config.InterviewOnStart) _ = Task.Run(() => InterviewAsync(driver, ct), CancellationToken.None);
            return Result.Success();
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private void Wire(ZwaveDriver driver)
    {
        var events = _context!.Events;
        driver.ValueChanged += e => events.Publish(new ZwaveValueChangedEvent(e.Node.Id, e.Id, e.PreviousValue, e.Value));
        driver.ValueNotification += e => events.Publish(new ZwaveValueNotificationEvent(e.Node.Id, e.Id, e.Value));
        driver.NodeStatusChanged += (n, s) => events.Publish(new ZwaveNodeStatusEvent(n.Id, s));
        driver.NodeReady += n =>
        {
            events.Publish(new ZwaveNodeReadyEvent(n.Id));
            if (_config?.UseCache == true) _ = SaveCacheAsync();
        };
    }

    private async Task InterviewAsync(ZwaveDriver driver, CancellationToken ct)
    {
        try
        {
            await driver.InterviewAllAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _context?.Logger.Error($"{Manifest.Name}: interview failed", ex);
        }
    }

    /// <summary>Reconnects when the controller is missing or the connection broke.</summary>
    private async Task SuperviseAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(_config!.ReconnectSeconds);
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(interval, ct).ConfigureAwait(false);
            if (_host is { IsRunning: false })
            {
                _lastError = "connection to the controller lost";
                _context?.Logger.Warning($"{Manifest.Name}: {_lastError}; reconnecting");
                _context?.Events.Publish(new ZwaveControllerLostEvent(_lastError));
                await DisconnectAsync(saveCache: true).ConfigureAwait(false);
            }
            if (_driver is null)
            {
                var r = await ConnectAsync(ct).ConfigureAwait(false);
                if (r.IsFailure) _context?.Logger.Debug($"{Manifest.Name}: controller still not available: {r.Error!.Message}");
            }
        }
    }

    private async Task DisconnectAsync(bool saveCache)
    {
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var driver = _driver;
            var host = _host;
            _driver = null;
            _host = null;
            if (driver is not null)
            {
                if (saveCache && _config?.UseCache == true && _context is not null)
                {
                    var saved = await driver.SaveCacheAsync(Path.Combine(_context.DataDirectory, NetworkCache.FileName(driver.Context.HomeId))).ConfigureAwait(false);
                    if (saved.IsFailure) _context.Logger.Warning($"{Manifest.Name}: {saved.Error!.Message}");
                }
                await driver.DisposeAsync().ConfigureAwait(false);
            }
            if (host is not null) await host.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectLock.Release();
        }
    }
}
