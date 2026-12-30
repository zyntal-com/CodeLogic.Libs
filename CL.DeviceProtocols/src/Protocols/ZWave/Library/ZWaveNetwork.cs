using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

/// <summary>
/// A Z-Wave network: a stick or a serial-over-TCP bridge, and its devices. It connects, keeps reconnecting while the stick is missing, restores and
/// saves the network cache, and interviews nodes. What is the same for every protocol is in <see cref="Network"/>; what only Z-Wave can do is here.
/// </summary>
/// <remarks>Its folder has its keys (<c>keys.json</c>) and the network cache.</remarks>
public sealed partial class ZWaveNetwork : Network
{
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly NetworkConfig _connectionConfig;
    private SerialApiHost? _host;
    private ZWaveDriver? _driver;
    private CancellationTokenSource? _cts;
    private Task? _background;
    private CancellationTokenSource? _connection;
    private string? _lastError;

    /// <summary>Creates the network. Nothing connects before <see cref="StartAsync"/>.</summary>
    /// <param name="config">Its settings.</param>
    /// <param name="setup">What every network is made with.</param>
    /// <param name="keys">Its network keys.</param>
    /// <param name="logsDirectory">Where the serial log file goes when <see cref="ZWaveOptions.SerialLog"/> is on; null for no file.</param>
    public ZWaveNetwork(NetworkConfig config, NetworkSetup setup, ZWaveKeyStore keys, string? logsDirectory = null) : base(setup)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(keys);
        _connectionConfig = config;
        Config = config.ZWave;
        Keys = keys;
        if (Config.SerialLog && logsDirectory is not null)
        {
            _serialLog = new CodeLogic.Core.Logging.Logger($"zwave-serial-{Name}", logsDirectory, LogLevel.Trace,
                new LoggingOptions { Mode = LoggingMode.SingleFile, GlobalLevel = LogLevel.Trace, MaxFileSizeMb = 10, MaxRolledFiles = 5, IncludeMachineName = false });
        }
    }

    private readonly CodeLogic.Core.Logging.Logger? _serialLog;

    /// <summary>
    /// Every frame on the wire and every node command (decoded, after decryption), as it happens: the live serial
    /// monitor. With <see cref="ZWaveOptions.SerialLog"/> the same lines also go to the serial log file.
    /// </summary>
    public event Action<SerialTraceEntry>? SerialTraced;

    private void OnSerialTrace(SerialTraceEntry entry)
    {
        _serialLog?.Info(entry.ToString());
        SerialTraced?.Invoke(entry);
    }

    /// <inheritdoc/>
    public override string Protocol => ProtocolNames.ZWave;

    /// <inheritdoc/>
    protected override string? NetworkId => _driver is { Identity: not null } d ? $"{d.Context.HomeId:x8}" : null;

    /// <inheritdoc/>
    protected override IEnumerable<DeviceLink> Links => _driver is not { Identity: not null } d ? []
        : d.Nodes.Values.Where(n => n.Id != d.Context.OwnNodeId).OrderBy(n => n.Id).Select(d.GetLink);

    /// <inheritdoc/>
    public override FoundController? Controller => _driver?.Identity is { } identity ? ZWaveSupport.Describe(identity, Catalog, "") : null;

    /// <summary>What can be set for it.</summary>
    public ZWaveOptions Config { get; }

    /// <summary>Its network keys.</summary>
    public ZWaveKeyStore Keys { get; }

    /// <summary>The driver while the controller is connected, else null.</summary>
    public ZWaveDriver? Driver => _driver;

    /// <summary>Whether the controller is connected and started. False in bootloader mode (see <see cref="Mode"/>).</summary>
    public override bool IsConnected => _host is not null && _driver is { Mode: SerialMode.SerialApi };

    /// <summary>The last connection error, if any.</summary>
    public string? LastError => _lastError;

    /// <summary>
    /// Connects (one attempt) and starts the background supervision that reconnects. A missing controller is not an
    /// error here: the result says why it is not connected yet, and it keeps trying.
    /// </summary>
    public override async Task<Result> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_connectionConfig.Connection is null) return Error.Validation(DeviceProtocolsErrors.NotConnected, $"The network '{Name}' has no port or TCP host.");
        if (_cts is not null) return Result.Success();
        _cts = new CancellationTokenSource();
        var connected = await ConnectAsync(_cts.Token).ConfigureAwait(false);
        _background = Task.Run(() => SuperviseAsync(_cts.Token), CancellationToken.None);
        return connected;
    }

    /// <summary>Stops the supervision, saves the network cache and closes the controller.</summary>
    public override async Task StopAsync()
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
    public override async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Healthy when connected; Degraded with dead nodes or a long queue; Unhealthy when not connected.</summary>
    public override HealthStatus Health()
    {
        if (_connectionConfig.Connection is null) return HealthStatus.Degraded($"{Name}: no port or TCP host configured");
        var driver = _driver;
        if (driver is null) return HealthStatus.Unhealthy($"{Name}: not connected: {_lastError ?? "starting"}");
        if (ModeHealth(driver) is { } unusable) return unusable;
        var nodes = driver.Nodes.Values.Where(n => n.Id != driver.Context.OwnNodeId).ToList();
        var dead = nodes.Where(n => n.Status == NodeStatus.Dead).Select(n => n.Id).ToList();
        var summary = $"{Name}: home {driver.Context.HomeId:X8}, {nodes.Count} node(s), {nodes.Count(n => n.IsReady)} ready";
        if (driver.QueueLength > 50) return HealthStatus.Degraded($"{summary}; {driver.QueueLength} commands queued");
        if (dead.Count > 0) return HealthStatus.Degraded($"{summary}; dead: {string.Join(", ", dead)}");
        return HealthStatus.Healthy(summary);
    }

    /// <summary>Sets a writeable value of a node (see <see cref="ZWaveDriver.SetValueAsync"/>).</summary>
    public Task<Result> SetValueAsync(ushort nodeId, ValueId valueId, object? value, ValueSetOptions? options = null, CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.SetValueAsync(nodeId, valueId, value, options, cancellationToken) : Task.FromResult<Result>(NotConnected());

    /// <summary>Sets a value on several nodes with as few radio frames as possible (see <see cref="ZWaveDriver.SetGroupValueAsync"/>).</summary>
    /// <param name="nodeIds">The nodes; null for every node of the network.</param>
    /// <param name="valueId">The value; the target value of Basic reaches all kinds of devices.</param>
    /// <param name="value">The new value.</param>
    /// <param name="options">Options, e.g. the transition duration.</param>
    /// <param name="cancellationToken">Stops sending.</param>
    /// <returns>What happened per node.</returns>
    public async Task<Result<GroupSendResult>> SetGroupValueAsync(IEnumerable<ushort>? nodeIds, ValueId valueId, object? value, ValueSetOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (_driver is not { } d) return NotConnected();
        var group = nodeIds is null ? d.GetBroadcastGroup() : d.GetMulticastGroup(nodeIds);
        return group.IsFailure ? group.Error! : await d.SetGroupValueAsync(group.Value!, valueId, value, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Refreshes a value from the node (see <see cref="ZWaveDriver.PollValueAsync(ushort, ValueId, CancellationToken)"/>).</summary>
    public Task<Result<object?>> PollValueAsync(ushort nodeId, ValueId valueId, CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.PollValueAsync(nodeId, valueId, cancellationToken) : Task.FromResult<Result<object?>>(NotConnected());

    /// <summary>The users and credentials of a lock or keypad (see <see cref="ZWaveDriver.GetAccessControl"/>).</summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="endpoint">The endpoint.</param>
    public Result<CL.DeviceProtocols.Protocols.ZWave.AccessControl.AccessControlApi> GetAccessControl(ushort nodeId, byte endpoint = 0) =>
        _driver is { } d ? d.GetAccessControl(nodeId, endpoint) : NotConnected();

    /// <summary>Saves the network cache now.</summary>
    public async Task<Result> SaveCacheAsync(CancellationToken cancellationToken = default) =>
        _driver is { Identity: not null } d ? await d.SaveCacheAsync(CachePath(d), cancellationToken).ConfigureAwait(false) : NotConnected();

    private Error NotConnected() => Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The network '{Name}' is not connected.");

    private string CachePath(ZWaveDriver d) => Path.Combine(DataDirectory, NetworkCache.FileName(d.Context.HomeId));

    private async Task<Result> ConnectAsync(CancellationToken ct)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_driver is not null) return Result.Success();
            IByteTransport transport = TransportFactory is { } factory ? factory() : string.IsNullOrWhiteSpace(_connectionConfig.Port)
                ? new TcpTransport(_connectionConfig.TcpHost.Trim(), _connectionConfig.TcpPort)
                : new SerialPortTransport(_connectionConfig.Port.Trim());
            var host = new SerialApiHost(transport, HostTimeouts, Log);
            host.FrameTraced += OnSerialTrace;
            var started = await host.StartAsync(ct).ConfigureAwait(false);
            if (started.IsFailure)
            {
                await host.DisposeAsync().ConfigureAwait(false);
                _lastError = started.Error!.Message;
                return started;
            }
            var driver = new ZWaveDriver(host, new ZWaveDriverOptions
            {
                Network = this,
                Catalog = () => Catalog,
                NetworkKeys = Keys.NetworkKeys,
                LongRangeNetworkKeys = Keys.LongRangeKeys,
                LearnModePrivateKey = Keys.LearnModePrivateKey,
                ReportTimeout = TimeSpan.FromMilliseconds(Config.ReportTimeoutMs),
                MaxSendAttempts = Config.SendAttempts,
                RefreshStaleValues = Config.RefreshStaleValues,
                LookupUserIdInNotificationEvents = Config.LookupUserIdInNotificationEvents,
                BootloaderMode = EffectiveBootloaderMode,
            }, Log);
            driver.CommandTraced += OnSerialTrace;
            var identity = await driver.StartAsync(ct).ConfigureAwait(false);
            if (identity.IsSuccess) identity = UseJoinedKeys(driver);
            if (identity.IsFailure)
            {
                await driver.DisposeAsync().ConfigureAwait(false);
                await host.DisposeAsync().ConfigureAwait(false);
                _lastError = identity.Error!.Message;
                ReportStuckInBootloader(identity.Error!);
                return identity;
            }
            Wire(driver);
            _host = host;
            _driver = driver;
            _lastError = null;
            _stuckReported = false;
            if (driver.Mode != SerialMode.SerialApi)
            {
                OnConnectedInOtherMode(driver);
                return Result.Success();
            }
            _firmwareUpdateFailed = false;
            lock (_expectedLock) _expected = null; // read it again
            if (ExpectedDevices.Count > 0)
            {
                var smartStart = await ApplySmartStartAsync(driver, ct).ConfigureAwait(false);
                if (smartStart.IsFailure) Log.Warning($"Z-Wave {Name}: SmartStart could not be started: {smartStart.Error!.Message}");
            }
            if (Config.UseCache)
            {
                var cache = await driver.LoadCacheAsync(CachePath(driver), ct).ConfigureAwait(false);
                if (cache.IsFailure) Log.Warning($"Z-Wave {Name}: network cache ignored: {cache.Error!.Message}");
            }
            LoadNames();
            foreach (var link in Links.Where(l => l.IsReady).ToList()) OnReady(link);
            var count = driver.Identity!.AllNodeIds.Count();
            Log.Info($"Z-Wave {Name}: controller ready, home {driver.Context.HomeId:X8}, node {driver.Context.OwnNodeId}, {count} node(s)");
            OnConnected();
            // What runs in the background belongs to this connection; the next one starts its own.
            _connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var work = _connection.Token;
            // The refresh covers the nodes that are interviewed already (the interview reads the others), at the lowest priority.
            if (Config.HealthMinutes > 0) _ = Task.Run(() => driver.RunHealthChecksAsync(TimeSpan.FromMinutes(Config.HealthMinutes), work), CancellationToken.None);
            if (Config.AdvertiseNodeInformation)
            {
                var nif = await driver.SetControllerNodeInformationAsync(work).ConfigureAwait(false);
                if (nif.IsFailure) Log.Warning($"Z-Wave {Name}: the controller's node information was not set: {nif.Error!.Message}");
            }
            if (Config.RefreshStaleValues) _ = Task.Run(() => driver.RunStaleRefreshAsync(work), CancellationToken.None);
            if (Config.Polling) _ = Task.Run(() => driver.RunPollingAsync(Math.Clamp(Config.PollsPerMinute, 1, 60), work), CancellationToken.None);
            if (Config.RefreshOnConnect && !(Config.ReinterviewOnStart && !_reinterviewed)) _ = Task.Run(() => RefreshOnConnectAsync(driver, work), CancellationToken.None);
            if (Config.RefreshOnConnect)
            {
                _ = Task.Run(async () =>
                {
                    try { await driver.ReadMissingFirmwareAsync(node => { OnDevicesChanged(); if (Config.UseCache) _ = SaveCacheAsync(); }, work).ConfigureAwait(false); await ReadNewSettingsAsync(driver, work).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"Z-Wave {Name}: reading what is new about the devices failed", ex); }
                }, CancellationToken.None);
            }
            if (Config.InterviewOnStart || Config.ReinterviewOnStart) _ = Task.Run(() => InterviewAsync(driver, work, Config.ReinterviewOnStart && !_reinterviewed), CancellationToken.None);
            return Result.Success();
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private void Wire(ZWaveDriver driver)
    {
        driver.ControllerAssociationsChanged += () =>
        {
            if (Config.UseCache) _ = SaveCacheAsync();
        };
        driver.JoinNetworkFinished += r => OnJoinNetworkFinished(driver, r);
        WireDevices(driver);
        WireSmartStart(driver);
        driver.ReadingChanged += n =>
        {
            if (ReferenceEquals(driver, _driver) || _driver is null) OnReading(driver.GetLink(n));
        };
        if (Events is not { } events) return;
        driver.AssociationsChanged += n => events.Publish(new LinksChangedEvent(driver.GetDevice(n)));
        driver.NetworkLeft += () => events.Publish(new ZWaveNetworkLeftEvent(Name, true));
        driver.LeavingNetworkFailed += () => events.Publish(new ZWaveNetworkLeftEvent(Name, false));
        driver.ModeChanged += m => events.Publish(new ZWaveControllerModeEvent(Name, m, driver.Host.Bootloader?.Version));
        driver.ControllerFirmwareUpdateProgressed += p => events.Publish(new ZWaveControllerFirmwareProgressEvent(Name, p.SentFragments, p.TotalFragments, p.Progress));
        driver.ControllerFirmwareUpdateFinished += r => events.Publish(new ZWaveControllerFirmwareFinishedEvent(Name, r));
        driver.ValueChanged += e => events.Publish(new ZWaveValueChangedEvent(Name, e.Node.Id, e.Id, e.PreviousValue, e.Value, e.Source));
        driver.ValueConfirmed += e => events.Publish(new ZWaveValueConfirmedEvent(Name, e.Node.Id, e.Id, e.Value, e.Source));
        driver.NodeRoutesChanged += n => events.Publish(new ZWaveNodeRoutesChangedEvent(Name, n.Id));
        driver.NeighborsRefreshed += e => events.Publish(new ZWaveNeighborsRefreshedEvent(Name, e.Nodes, e.Moved));
        driver.NodeMoveSuspected += n => events.Publish(new ZWaveNodeMovedEvent(Name, n.Id, n.MoveSuspicion?.Reasons ?? []));
        driver.HealProgressed += e => events.Publish(new ZWaveHealProgressEvent(Name, e.Done, e.Total, e.NodeId, e.Status?.ToString(), e.Message));
        driver.NodeRefreshed += e => events.Publish(new ZWaveNodeRefreshedEvent(Name, e.Node.Id, e.Success, e.Error?.Message));
        driver.ValueNotification += e => events.Publish(new ZWaveValueNotificationEvent(Name, e.Node.Id, e.Id, e.Value));
        driver.NodeNotification += e => events.Publish(new ZWaveNodeNotificationEvent(Name, e.Node.Id, e.Endpoint, e.Name, e.Command));
        driver.AccessControlChanged += e => events.Publish(new ZWaveAccessControlEvent(Name, e.Node.Id, e.Endpoint, e.Change));
        driver.IdentifyRequested += n => events.Publish(new ZWaveIdentifyRequestedEvent(Name, n.Id));
    }

    private async Task RefreshOnConnectAsync(ZWaveDriver driver, CancellationToken ct)
    {
        try
        {
            // The controller answers from memory, so reading the neighbour tables is free; it also lets a moved node show up now.
            var nb = await driver.RefreshNeighborsAsync(false, ct).ConfigureAwait(false);
            if (nb.IsFailure) Log.Debug($"Z-Wave {Name}: neighbour tables after connect: {nb.Error!.Message}");
            var r = await driver.RefreshAsync(null, ct).ConfigureAwait(false);
            if (r.IsFailure) Log.Debug($"Z-Wave {Name}: refresh after connect: {r.Error!.Message}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"Z-Wave {Name}: refresh after connect failed", ex);
        }
    }

    /// <summary>
    /// Reads the changing values of a node, or of every node, again (see <see cref="ZWaveDriver.RefreshAsync"/>).
    /// A sleeping node is read at its next wake-up.
    /// </summary>
    /// <param name="nodeId">One node, or null for every node.</param>
    /// <param name="cancellationToken">Cancels the refresh.</param>
    public Task<Result> RefreshAsync(ushort? nodeId = null, CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.RefreshAsync(nodeId, cancellationToken) : Task.FromResult<Result>(NotConnected());

    private bool _reinterviewed; // only the first connect after start-up re-interviews, not every reconnect

    /// <summary>
    /// Reads the neighbour table of every node from the controller (no radio traffic) and notes nodes that seem to have moved.
    /// At most once a minute unless <paramref name="force"/> is set.
    /// </summary>
    /// <param name="force">Read again even when the tables were read less than a minute ago.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public Task<Result<int>> RefreshNeighborsAsync(bool force = false, CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.RefreshNeighborsAsync(force, cancellationToken) : Task.FromResult<Result<int>>(NotConnected());

    /// <summary>The network as plain facts, for drawing it and for <see cref="AnalyzeMesh"/>.</summary>
    public Result<CL.DeviceProtocols.Protocols.ZWave.Mesh.MeshSnapshot> GetMeshSnapshot() =>
        _driver is { } d ? d.GetMeshSnapshot() : NotConnected();

    /// <summary>What is wrong with the mesh, why, and what would help (see <see cref="CL.DeviceProtocols.Protocols.ZWave.Mesh.MeshAnalyzer"/>).</summary>
    /// <param name="options">Thresholds; null uses the defaults.</param>
    public Result<CL.DeviceProtocols.Protocols.ZWave.Mesh.MeshAnalysis> AnalyzeMesh(CL.DeviceProtocols.Protocols.ZWave.Mesh.MeshAnalyzerOptions? options = null) =>
        _driver is { } d ? d.AnalyzeMesh(options) : NotConnected();

    /// <summary>Sends a few No Operation frames to a node and reports the success rate, timing, route and signal.</summary>
    /// <param name="nodeId">The node (a node that sleeps must be awake).</param>
    /// <param name="count">How many frames (1 to 20).</param>
    /// <param name="cancellationToken">Stops the test.</param>
    public Task<Result<LinkTestResult>> TestLinkAsync(ushort nodeId, int count = 5, CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.TestLinkAsync(nodeId, count, cancellationToken) : Task.FromResult<Result<LinkTestResult>>(NotConnected());

    /// <summary>
    /// Rebuilds the routes of the network node by node (see <see cref="ZWaveDriver.HealNetworkAsync"/>). This writes to the
    /// controller and the nodes. The library has no timer: an application schedules it.
    /// </summary>
    /// <param name="options">What to heal; null heals every node.</param>
    /// <param name="progress">Told about every step.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    public Task<Result<HealResult>> HealNetworkAsync(HealOptions? options = null, IProgress<HealProgress>? progress = null, CancellationToken cancellationToken = default) =>
        _driver is { } d ? d.HealNetworkAsync(options, progress, cancellationToken) : Task.FromResult<Result<HealResult>>(NotConnected());

    private async Task InterviewAsync(ZWaveDriver driver, CancellationToken ct, bool reinterview = false)
    {
        try
        {
            if (reinterview) _reinterviewed = true;
            await driver.InterviewAllAsync(ct, reinterview, Config.SkipSleepingOnStart).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"Z-Wave {Name}: interview failed", ex);
        }
    }

    /// <inheritdoc/>
    public override Result ReadDevices(IReadOnlyList<Device>? devices = null)
    {
        if (_driver is not { Identity: not null } driver || _connection is not { } connection) return NotConnected();
        var nodes = devices is null ? driver.Nodes.Values.Where(n => n.Id != driver.Context.OwnNodeId).OrderBy(n => n.Id).ToList() : [];
        foreach (var d in devices ?? [])
        {
            // The device may have got the class of its product since the caller found it: the address counts.
            if (!ReferenceEquals(d?.Network, this) || !ushort.TryParse(d.Address, out var id) || !driver.Nodes.TryGetValue(id, out var node)) return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network.");
            nodes.Add(node);
        }
        CancellationToken ct;
        try { ct = connection.Token; }
        catch (ObjectDisposedException) { return NotConnected(); }
        _ = ReadAsync(); // up to the first question right here, so that the devices are in line when this returns
        return Result.Success();

        async Task ReadAsync()
        {
            try { await driver.InterviewAsync(nodes, true, false, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"Z-Wave {Name}: reading devices again failed", ex); }
        }
    }

    /// <summary>Reconnects when the controller is missing or the connection broke.</summary>
    private async Task SuperviseAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(_connectionConfig.ReconnectSeconds);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
                if (_restartingController) continue; // the port may close and the driver may be replaced meanwhile
                if (_host is { IsRunning: false })
                {
                    _lastError = "connection to the controller lost";
                    Log.Warning($"Z-Wave {Name}: {_lastError}; reconnecting");
                    OnLost(_lastError);
                    await DisconnectAsync(saveCache: true).ConfigureAwait(false);
                }
                if (_driver is null)
                {
                    var r = await ConnectAsync(ct).ConfigureAwait(false);
                    if (r.IsFailure) Log.Debug($"Z-Wave {Name}: controller still not available: {r.Error!.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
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
            if (_connection is { } connection)
            {
                _connection = null;
                await connection.CancelAsync().ConfigureAwait(false);
                connection.Dispose();
            }
            if (driver is not null)
            {
                // Without an identity (bootloader mode only) there is no network to save.
                if (saveCache && Config.UseCache && driver.Identity is not null)
                {
                    var saved = await driver.SaveCacheAsync(CachePath(driver)).ConfigureAwait(false);
                    if (saved.IsFailure) Log.Warning($"Z-Wave {Name}: {saved.Error!.Message}");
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
