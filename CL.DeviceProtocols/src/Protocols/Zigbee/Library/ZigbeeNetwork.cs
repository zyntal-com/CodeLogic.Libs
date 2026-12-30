using System.Collections.Concurrent;
using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.DeviceProtocols.Protocols.Zigbee.Library;

/// <summary>
/// A Zigbee network: a stick or a serial-over-TCP bridge, and its devices. It connects, keeps reconnecting while the stick is missing, and keeps a backup with which
/// another stick can take over. What is the same for every protocol is in <see cref="Network"/>; what only Zigbee can do is here.
/// </summary>
/// <remarks>Its folder has the backup with the network key (<see cref="BackupFileName"/>) and what is known about the devices.</remarks>
public sealed partial class ZigbeeNetwork : Network
{
    /// <summary>The backup of the coordinator in the folder of the network, in the open format that Zigbee2MQTT and Home Assistant read too. It has the network key.</summary>
    public const string BackupFileName = "coordinator_backup.json";

    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly NetworkConfig _config;
    private readonly ConcurrentDictionary<IeeeAddress, ZigbeeLink> _links = new();
    private ZigbeeDriver? _driver;
    private ZigbeeStickWay? _way;
    private CoordinatorBackup? _backup;
    private ZigbeeProducts? _products;
    private CancellationTokenSource? _cts;
    private Task? _background;
    private string? _lastError;
    private DateTimeOffset _connectedAt;

    /// <summary>Creates the network. Nothing connects before <see cref="StartAsync"/>.</summary>
    /// <param name="config">Its settings.</param>
    /// <param name="setup">What every network is made with.</param>
    public ZigbeeNetwork(NetworkConfig config, NetworkSetup setup) : base(setup)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        Config = config.Zigbee;
    }

    /// <summary>What can be set for it.</summary>
    public ZigbeeOptions Config { get; }

    /// <summary>What manufacturers do in ways of their own.</summary>
    internal IReadOnlyList<ZigbeeManufacturer> Manufacturers { get; init; } = [];

    // Others in tests.
    internal Func<NetworkConfig, IByteTransport>? TransportFactory { get; set; }
    internal Func<Task<Result<(ZigbeeAdapter Adapter, AdapterInfo Info)>>>? AdapterFactory { get; set; }
    internal ZigbeeDriverOptions DriverOptions { get; set; } = new();

    /// <inheritdoc/>
    public override string Protocol => ProtocolNames.Zigbee;

    /// <summary>The driver while the stick is connected, else null.</summary>
    public ZigbeeDriver? Driver => _driver;

    /// <inheritdoc/>
    public override bool IsConnected => _driver is { IsRunning: true };

    /// <summary>The last problem with the connection, or null.</summary>
    public string? LastError => _lastError;

    /// <inheritdoc/>
    protected override string? NetworkId => _backup is { } b ? new StoredKey(b.ExtendedPanId).ToString() : null;

    /// <inheritdoc/>
    protected override IEnumerable<DeviceLink> Links => _driver is not { } d ? [] : d.Nodes.OrderBy(n => n.Address).Select(LinkOf);

    /// <inheritdoc/>
    public override FoundController? Controller => _driver is { } d ? ZigbeeSupport.Describe(d.Info with { Network = Stored }, d.Adapter.Kind, d.Nodes.Count, null) : null;

    private StoredNetwork? Stored => _backup is { } b ? new StoredNetwork(b.PanId, b.ExtendedPanId, b.Channel, b.UpdateId) : null;

    private string BackupPath => Path.Combine(DataDirectory, BackupFileName);
    private string CachePath => Path.Combine(DataDirectory, ZigbeeCache.FileName);
    private Error NotConnected() => Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The network '{Name}' is not connected.");
    private static Error NotHere() => Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network.");

    // ── Lifecycle ───────────────────────────────────────────────────────────

    /// <summary>Connects (one attempt) and goes on looking in the background. A missing stick is no error here: the result says why it is not connected yet.</summary>
    public override async Task<Result> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_config.Connection is null) return Error.Validation(DeviceProtocolsErrors.NotConnected, $"The network '{Name}' has no port or TCP host.");
        if (_cts is not null) return Result.Success();
        _cts = new CancellationTokenSource();
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        Result connected;
        try { connected = await ConnectAsync(both.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { connected = Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled."); }
        var stop = _cts.Token;
        _background = Task.Run(() => SuperviseAsync(stop), CancellationToken.None);
        return connected;
    }

    /// <inheritdoc/>
    public override async Task StopAsync()
    {
        if (_cts is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            if (_background is not null) await _background.ConfigureAwait(false);
            cts.Dispose();
            _cts = null;
            _background = null;
        }
        await DisconnectAsync(true).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Healthy when connected; Degraded with devices that do not answer; Unhealthy when not connected.</summary>
    public override HealthStatus Health()
    {
        if (_config.Connection is null) return HealthStatus.Degraded($"{Name}: no port or TCP host configured");
        if (_driver is not { IsRunning: true } d) return HealthStatus.Unhealthy($"{Name}: not connected: {_lastError ?? "starting"}");
        var gone = d.Nodes.Count(n => !n.IsOnline);
        var summary = $"{Name}: channel {_backup?.Channel}, {d.Nodes.Count} device(s), {d.Nodes.Count(n => n.IsReady)} ready";
        return gone > 0 ? HealthStatus.Degraded($"{summary}; {gone} do not answer") : HealthStatus.Healthy(summary);
    }

    private async Task<Result> ConnectAsync(CancellationToken ct)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        ZigbeeDriver? driver = null;
        try
        {
            if (_driver is not null) return Result.Success();
            var opened = await OpenAsync(ct).ConfigureAwait(false);
            if (opened.IsFailure) return Fail(opened.Error!);
            var (adapter, info) = opened.Value;
            // From here on the driver hears everything: a stick can tell about devices while it starts.
            driver = new ZigbeeDriver(adapter, info, Log, DriverOptions with { Manufacturers = Manufacturers, ResponseTimeout = AdapterFactory is null ? TimeSpan.FromMilliseconds(Config.ResponseTimeoutMs) : DriverOptions.ResponseTimeout });
            _products = new ZigbeeProducts(Catalog);
            _links.Clear();
            Wire(driver);
            var started = await StartNetworkAsync(adapter, info, driver, ct).ConfigureAwait(false);
            if (started.IsFailure) { var e = Fail(started.Error!); await driver.DisposeAsync().ConfigureAwait(false); return e; }

            _driver = driver;
            _lastError = null;
            _connectedAt = driver.Now;
            LoadNames();
            foreach (var n in driver.Nodes.Where(n => n.IsReady).ToList()) OnReady(LinkOf(n));
            Log.Info($"Zigbee {Name}: {info.Firmware} is ready, channel {_backup!.Channel}, {driver.Nodes.Count} device(s)");
            OnConnected();
            if (Config.TransmitPower != 0 && await adapter.SetTransmitPowerAsync((sbyte)Config.TransmitPower, ct).ConfigureAwait(false) is { IsFailure: true } power) Log.Warning($"Zigbee {Name}: the transmit power was not set: {power.Error!.Message}");
            _ = Task.Run(() => WorkAsync(driver), CancellationToken.None);
            return Result.Success();
        }
        catch (OperationCanceledException) when (driver is not null)
        {
            if (!ReferenceEquals(_driver, driver)) await driver.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally { _connectLock.Release(); }

        Error Fail(Error e) { _lastError = e.Message; return e; }
    }

    private async Task<Result<(ZigbeeAdapter Adapter, AdapterInfo Info)>> OpenAsync(CancellationToken ct)
    {
        if (AdapterFactory is { } factory) return await factory().ConfigureAwait(false);
        // What worked the last time is tried alone: it is right after a cable was pulled, too.
        var opened = await ZigbeeSticks.OpenAsync(_config, _way is { } known ? [known] : ZigbeeSticks.Ways(_config), Log, TransportFactory, ct).ConfigureAwait(false);
        if (opened.IsFailure)
        {
            if (opened.Error!.Code != DeviceProtocolsErrors.OpenFailed) _way = null;
            return opened.Error;
        }
        _way = opened.Value.Way;
        return (opened.Value.Adapter, opened.Value.Info);
    }

    // Decides what happens with the network in the stick. One that is not known here is never replaced, unless a person said so.
    private async Task<Result> StartNetworkAsync(ZigbeeAdapter adapter, AdapterInfo info, ZigbeeDriver driver, CancellationToken ct)
    {
        var read = ReadBackup();
        if (read.IsFailure) return read.Error!;
        var known = read.Value;
        var replace = Config.ReplaceNetwork;
        var isNewStick = false;
        if (info.Network is { } stored && !replace && (known is null || known.ExtendedPanId == stored.ExtendedPanId))
        {
            var resumed = await adapter.ResumeAsync(ct).ConfigureAwait(false);
            if (resumed.IsFailure) return resumed;
            if (known is null) Log.Info($"Zigbee {Name}: the stick brought {stored} along; it is used as it is");
            _backup = known;
            var saved = await SaveBackupAsync(driver, ct).ConfigureAwait(false);
            // Without a first backup there is no key and no number of the network, so nothing could be kept.
            if (saved.IsFailure && known is null) return saved;
            if (saved.IsFailure) Log.Warning($"Zigbee {Name}: no backup was made: {saved.Error!.Message}");
            if (_backup is not null && (_backup.Channel != stored.Channel || _backup.PanId != stored.PanId)) _backup = _backup with { Channel = stored.Channel, PanId = stored.PanId, UpdateId = stored.UpdateId };
        }
        else if (info.Network is { } other && !replace)
            return Error.Conflict(ZigbeeErrors.OtherNetwork, $"The stick holds {other}, but this is another one ({known}). Nothing was changed. Use the stick of this network, or add the stick as a network of its own.");
        else
        {
            var made = known ?? Create(info.Address);
            // It is on the disk before the stick has it: a power cut must not leave a network whose key nobody knows.
            if (known is null && WriteBackup(made) is { } notSaved) return notSaved;
            var formed = await adapter.FormAsync(made, ct).ConfigureAwait(false);
            if (formed.IsFailure) return formed;
            Config.ReplaceNetwork = false;
            isNewStick = known is not null && known.Coordinator != info.Address;
            _backup = made with { Coordinator = info.Address };
            Log.Info(known is null ? $"Zigbee {Name}: made a new {made}" : $"Zigbee {Name}: this stick goes on with {made}");
            var saved = await SaveBackupAsync(driver, ct).ConfigureAwait(false);
            if (saved.IsFailure) Log.Warning($"Zigbee {Name}: no backup was made: {saved.Error!.Message}");
        }

        if (File.Exists(CachePath) && Config.UseCache)
        {
            var cache = ZigbeeCache.Read(await File.ReadAllTextAsync(CachePath, ct).ConfigureAwait(false), new StoredKey(_backup!.ExtendedPanId));
            if (cache.IsFailure) Log.Warning($"Zigbee {Name}: {cache.Error!.Message}");
            else
            {
                driver.Restore(cache.Value.Nodes);
                // They report to an address that is gone: they are told the new one when they are read again.
                if (isNewStick || cache.Value.Coordinator != info.Address) foreach (var n in cache.Value.Nodes) n.ConfiguredFor = null;
            }
        }
        // Devices of a backup that somebody brought along: known by address, and read when they are there.
        driver.Restore(_backup!.Devices.Where(d => d.NetworkAddress is not null && d.Address != info.Address && driver.Node(d.Address) is null).Select(d => new ZigbeeNode(d.Address, d.NetworkAddress!.Value)));
        return Result.Success();
    }

    private CoordinatorBackup Create(IeeeAddress stick)
    {
        // Numbers that mean something else are left out.
        ushort pan;
        do pan = BitConverter.ToUInt16(RandomNumberGenerator.GetBytes(2)); while (pan is 0 or >= 0xFFF0);
        ulong extended;
        do extended = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)); while (extended is 0 or ulong.MaxValue);
        return new CoordinatorBackup { Coordinator = stick, PanId = pan, ExtendedPanId = new IeeeAddress(extended), Channel = Config.Channel != 0 ? Config.Channel : DefaultChannel, NetworkKey = RandomNumberGenerator.GetBytes(16) };
    }

    /// <summary>The channel of a new network when none is set: it lies between those of Wi-Fi, and every device can use it.</summary>
    public const int DefaultChannel = 15;

    // ── In the background ───────────────────────────────────────────────────

    private async Task SuperviseAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(_config.ReconnectSeconds), ct).ConfigureAwait(false);
                if (_driver is { IsRunning: false }) await DisconnectAsync(true).ConfigureAwait(false);
                if (_driver is null && await ConnectAsync(ct).ConfigureAwait(false) is { IsFailure: true } r) Log.Debug($"Zigbee {Name}: the stick is still not available: {r.Error!.Message}");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"Zigbee {Name}: looking for the stick stopped", ex); }
    }

    // After connecting: the channel, devices that are not set up, and how the others are. Then only now and then.
    private async Task WorkAsync(ZigbeeDriver driver)
    {
        var ct = driver.Stopping;
        try
        {
            if (Config.Channel != 0 && Config.Channel != _backup!.Channel && await ChangeChannelAsync(Config.Channel, ct).ConfigureAwait(false) is { IsFailure: true } moved) Log.Warning($"Zigbee {Name}: the channel was not changed: {moved.Error!.Message}");
            var awake = driver.Nodes.Where(n => !n.IsSleeping).ToList();
            foreach (var n in driver.Nodes.Where(n => !n.IsReady || !LinkOf(n).IsConfigured).OrderBy(n => n.IsSleeping).ToList())
                // Those that sleep wait side by side; the others come one after the other.
                if (n.IsSleeping) _ = driver.InterviewAsync(n, ct); else await driver.InterviewAsync(n, ct).ConfigureAwait(false);
            if (Config.RefreshOnConnect)
                foreach (var n in awake.Where(n => n.IsReady))
                    if (await LinkOf(n).RefreshStatesAsync(ct).ConfigureAwait(false) is { IsFailure: true } r) Log.Debug($"Zigbee {Name}: {n} did not say how it is: {r.Error!.Message}");

            var backupAt = driver.Now + TimeSpan.FromDays(1);
            while (true)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), DriverOptions.Time, ct).ConfigureAwait(false);
                await CheckHealthAsync(driver, ct).ConfigureAwait(false);
                if (_cacheIsOld) { _cacheIsOld = false; await SaveCacheAsync().ConfigureAwait(false); }
                if (driver.Now < backupAt) continue;
                backupAt = driver.Now + TimeSpan.FromDays(1);
                if (await SaveBackupAsync(driver, ct).ConfigureAwait(false) is { IsFailure: true } b) Log.Warning($"Zigbee {Name}: no backup was made: {b.Error!.Message}");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"Zigbee {Name}: work in the background failed", ex); }
    }

    private static readonly TimeSpan SleepsAtMost = TimeSpan.FromHours(25); // battery devices say something at least once a day

    internal async Task CheckHealthAsync(ZigbeeDriver driver, CancellationToken ct)
    {
        if (Config.HealthMinutes <= 0) return;
        foreach (var n in driver.Nodes.Where(n => n.IsReady).ToList())
        {
            var silent = driver.Now - (n.LastSeen ?? _connectedAt);
            if (n.IsSleeping) { if (silent > SleepsAtMost) driver.SetOnline(n, false); continue; }
            // One that is gone is asked again, but not every minute.
            if (silent < TimeSpan.FromMinutes(Config.HealthMinutes) || n.NextCheck > driver.Now) continue;
            n.NextCheck = driver.Now + TimeSpan.FromMinutes(n.IsOnline ? 1 : 10);
            if ((await LinkOf(n).PingAsync(ct).ConfigureAwait(false)).IsFailure && (await LinkOf(n).PingAsync(ct).ConfigureAwait(false)) is { IsFailure: true } r && r.Error!.Code is DeviceProtocolsErrors.Timeout or DeviceProtocolsErrors.Unreachable) driver.SetOnline(n, false);
        }
    }

    private async Task DisconnectAsync(bool save)
    {
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_driver is not { } driver) return;
            if (save) await SaveCacheAsync().ConfigureAwait(false);
            _driver = null;
            await driver.DisposeAsync().ConfigureAwait(false);
        }
        finally { _connectLock.Release(); }
    }

    // ── Files ───────────────────────────────────────────────────────────────

    private volatile bool _cacheIsOld;

    /// <summary>Saves what is known about the devices now.</summary>
    public async Task<Result> SaveCacheAsync()
    {
        if (!Config.UseCache) return Result.Success();
        if (_driver is not { } d || _backup is not { } b) return NotConnected();
        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            SecretFile.Write(CachePath, ZigbeeCache.Write(d.Info.Address, new StoredKey(b.ExtendedPanId), d.Nodes));
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Zigbee {Name}: what is known about the devices was not saved: {ex.Message}");
            return Error.Unavailable(DeviceProtocolsErrors.NotSaved, $"What is known about the devices was not saved: {ex.Message}");
        }
        finally { _saving.Release(); }
    }

    private Result<CoordinatorBackup?> ReadBackup()
    {
        if (!File.Exists(BackupPath)) return Result<CoordinatorBackup?>.Success(null);
        try
        {
            SecretFile.Restrict(BackupPath);
            var read = CoordinatorBackup.Read(File.ReadAllText(BackupPath));
            return read.IsFailure ? read.Error! : Result<CoordinatorBackup?>.Success(read.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Error.Unavailable(DeviceProtocolsErrors.FileInvalid, $"The backup {BackupPath} cannot be read: {ex.Message}"); }
    }

    private Error? WriteBackup(CoordinatorBackup backup)
    {
        try
        {
            SecretFile.Write(BackupPath, backup.ToJson("CodeLogic.DeviceProtocols", DriverOptions.Time.GetUtcNow()).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Error.Unavailable(DeviceProtocolsErrors.NotSaved, $"The backup of the network could not be written: {ex.Message}"); }
    }

    /// <summary>Makes a backup now (<see cref="BackupFileName"/>). It also happens at every start and once a day.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The path of the file. It has the network key: whoever has it can listen.</returns>
    public async Task<Result<string>> BackupAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is not { } d) return NotConnected();
        var saved = await SaveBackupAsync(d, cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error! : BackupPath;
    }

    private async Task<Result> SaveBackupAsync(ZigbeeDriver driver, CancellationToken ct)
    {
        var made = await driver.Adapter.BackupAsync([.. driver.Nodes.Select(n => n.Address)], ct).ConfigureAwait(false);
        if (made.IsFailure) return made.Error!;
        var now = made.Value!;
        // A stick can forget the key of a device. The one from before still fits, as long as the device is here.
        var lost = _backup?.IsSameNetwork(now) == true ? _backup.Devices.Where(o => o.LinkKey is not null && !now.Devices.Any(n => n.Address == o.Address && n.LinkKey is not null) && driver.Node(o.Address) is not null).ToList() : [];
        if (lost.Count > 0) now = now with { Devices = [.. now.Devices.Where(n => !lost.Any(l => l.Address == n.Address)), .. lost] };
        _backup = now;
        return WriteBackup(now) is { } problem ? problem : Result.Success();
    }

    // ── What the driver tells ───────────────────────────────────────────────

    private ZigbeeLink LinkOf(ZigbeeNode node) => _links.AddOrUpdate(node.Address, _ => Make(node), (_, old) => ReferenceEquals(old.Node, node) ? old : Make(node));

    private ZigbeeLink Make(ZigbeeNode node)
    {
        var entry = _products?.Find(node);
        Device? device = null;
        try { device = entry?.Create(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"Zigbee {Name}: the class of {entry} could not be created", ex); }
        return new ZigbeeLink(this, _wired!, node, device is null ? null : entry, device ?? new UnknownDevice());
    }

    private ZigbeeDriver? _wired; // the last one, also while it still starts

    private void Wire(ZigbeeDriver driver)
    {
        _wired = driver;
        // While it still starts, the devices are not known to anybody yet.
        bool IsOurs() => ReferenceEquals(driver, _driver);
        driver.Configure = (n, ct) => LinkOf(n).ConfigureAsync(ct);
        driver.NodeJoined += n => { if (IsOurs()) { OnAdded(LinkOf(n)); _cacheIsOld = true; } };
        driver.NodeLeft += n =>
        {
            if (IsOurs() && _links.TryGetValue(n.Address, out var link)) OnRemoved(link);
            _links.TryRemove(n.Address, out _);
            if (IsOurs()) _ = SaveCacheAsync();
        };
        driver.ReadingChanged += n => { if (IsOurs()) OnReading(LinkOf(n)); };
        driver.ProductKnown += n =>
        {
            // The class of its product takes the place of the unknown one, with the name it has.
            var old = LinkOf(n);
            // One that nobody knows is made again, too: now it has said what it is called.
            if (_products?.Find(n) is { } entry && entry == old.Entry) return;
            var link = Make(n);
            link.Names = old.Names;
            _links[n.Address] = link;
            OnDevicesChanged();
        };
        driver.NodeReady += n => { if (IsOurs()) { OnReady(LinkOf(n)); _ = SaveCacheAsync(); } };
        driver.OnlineChanged += (n, on) => { if (IsOurs()) OnOnline(LinkOf(n), on); };
        driver.ValuesChanged += v =>
        {
            _cacheIsOld = true;
            if (!IsOurs()) return;
            var link = LinkOf(v.Node);
            if (v.ByDevice && v.Node.IsReady) foreach (var (key, _, now) in v.Values) if (ButtonOf(link, key, now) is { } b) OnButton(link, b.Number, b.Action, b.Presses);
            OnValuesChanged(link);
        };
        driver.CommandReceived += c =>
        {
            if (!IsOurs() || IsRepeated(c)) return;
            var link = LinkOf(c.Node);
            if (link.Part.OnCommand(c)) return;
            if ((driver.ManufacturersOf(c.Node).Select(m => m.ButtonOf(c)).FirstOrDefault(b => b is not null) ?? ZigbeeButtons.Read(c)) is var (button, action, presses)) OnButton(link, button, action, presses);
        };
        driver.Announced += n =>
        {
            if (!IsOurs() || !n.IsReady) return;
            // It lost its power, so it may be on or off now, whatever it was before.
            var link = LinkOf(n);
            if (!n.IsSleeping || driver.ManufacturersOf(n).Any(m => m.RefreshesWhenAnnounced(n))) _ = link.RefreshStatesAsync(driver.Stopping);
        };
        driver.Lost += reason =>
        {
            if (!IsOurs()) return;
            _lastError = reason;
            OnLost(reason);
        };
    }

    // Remotes send to a group and to the stick, and again when nobody confirms: one press must stay one press.
    private bool IsRepeated(ZigbeeCommand c)
    {
        var now = _wired!.Now;
        var same = c.Node.LastCommand is { } last && last.Sequence == c.Header.Sequence && last.Endpoint == c.Endpoint && last.Cluster == c.Cluster && last.Command == c.Header.Command && now - last.At < TimeSpan.FromSeconds(3);
        c.Node.LastCommand = (c.Header.Sequence, c.Endpoint, c.Cluster, c.Header.Command, now);
        return same;
    }

    private static (int Number, ButtonAction Action, int Presses)? ButtonOf(ZigbeeLink link, ValueKey key, object? value)
    {
        if (ZigbeeAddress.ToNumber(value) is not { } n) return null;
        foreach (var s in link.Part.Parts<ZigbeeButtonSource>())
        {
            var fits = s.Source is ZigbeeAttribute a ? a.Cluster == key.Cluster && a.Id == key.Id && (a.Endpoint == 0 || a.Endpoint == key.Endpoint) : s.Source.KeyOf(link.Node) == key;
            if (fits && s.Actions.TryGetValue((long)n, out var done)) return (s.Button != 0 ? s.Button : key.Endpoint, done.Action, done.Presses);
        }
        return null;
    }
}
