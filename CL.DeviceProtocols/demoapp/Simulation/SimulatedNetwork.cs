using System.Collections.Concurrent;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Catalog;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace DeviceProtocols.Demo.Simulation;

/// <summary>
/// A protocol without a radio, to try everything without a stick. A network of it plays Z-Wave or Zigbee: for the application there is no difference to a real one,
/// which also shows what a new protocol has to bring along.
/// </summary>
internal sealed class SimulatedProtocol : IProtocol
{
    public const string ProtocolName = "simulated";
    public string Name => ProtocolName;
    public string Label => "Simulated";
    public IEnumerable<ConfigFieldError> Check(NetworkConfig config, string path) => [];

    public Result<Network> Create(NetworkConfig config, NetworkSetup setup, string logsDirectory) =>
        new SimulatedNetwork(setup, Plays(config.Port), config.Port.StartsWith("SIM", StringComparison.Ordinal));

    private static string Plays(string port) => port.EndsWith("zigbee", StringComparison.OrdinalIgnoreCase) ? ProtocolNames.Zigbee : ProtocolNames.ZWave;

    // ── The guide that adds a controller ────────────────────────────────────

    public bool CanRead => true;

    public async Task<Result<FoundController>> ReadControllerAsync(NetworkConfig config, IReadOnlyList<DeviceEntry> catalog, string dataDirectory, CancellationToken cancellationToken)
    {
        await Task.Delay(1500, cancellationToken);
        if (!config.Port.StartsWith("SIM", StringComparison.Ordinal)) return Error.Unavailable(DeviceProtocolsErrors.Unreachable, "Nobody answers there.");
        var plays = Plays(config.Port);
        return new FoundController(plays, $"Generic {ProtocolNames.Label(plays)} USB stick") { Facts = ["Firmware 1.0", "Region: Europe", "It is simulated"] };
    }
}

/// <summary>The USB ports of the simulated house.</summary>
internal static class SimulatedPorts
{
    private static readonly List<SerialPortInfo> Plugged = [];

    /// <summary>What is plugged in, for <see cref="DeviceProtocolsLibrary.Ports"/>.</summary>
    public static IReadOnlyList<SerialPortInfo> List() { lock (Plugged) return [.. Plugged]; }

    public static IReadOnlyList<SimulatedEvent> Events { get; } = [new("plug-zwave", "Plug in a Z-Wave stick"), new("plug-zigbee", "Plug in a Zigbee stick"), new("plug-unknown", "Plug in something else")];

    /// <summary>The sticks as the library knows them: recognised by their USB IDs, like real ones.</summary>
    public static StickEntry[] Sticks { get; } =
    [
        new(0x0658, 0x0200, "Generic Z-Wave USB stick", SimulatedProtocol.ProtocolName),
        new(0x1CF1, 0x0030, "Generic Zigbee USB stick", SimulatedProtocol.ProtocolName),
    ];

    public static bool Plug(string id)
    {
        lock (Plugged)
        {
            var n = Plugged.Count + 1;
            SerialPortInfo? port = id switch
            {
                "plug-zwave" => new($"SIM{n}-zwave") { VendorId = 0x0658, ProductId = 0x0200 },
                "plug-zigbee" => new($"SIM{n}-zigbee") { VendorId = 0x1CF1, ProductId = 0x0030 },
                "plug-unknown" => new($"PRINTER{n}") { VendorId = 0x1A86, ProductId = 0x7523, Product = "USB Serial" },
                _ => null,
            };
            if (port is null) return false;
            Plugged.Add(port);
            return true;
        }
    }
}

/// <summary>Something that a person would do to a device, e.g. press its button.</summary>
internal sealed record SimulatedEvent(string Id, string Label);

internal sealed class SimulatedNetwork(NetworkSetup setup, string plays, bool isNew = false) : Network(setup)
{
    private readonly ConcurrentDictionary<string, SimulatedLink> _links = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource<string?>? _button;
    private bool _connected;
    private int _next = 20;

    public override string Protocol => plays;
    public override bool IsConnected => _connected;
    public override FoundController? Controller => _connected ? new FoundController(plays, $"Generic {ProtocolNames.Label(plays)} USB stick") { Facts = ["Firmware 1.0", "Region: Europe", "It is simulated"], Devices = _links.Count } : null;
    protected override string? NetworkId => $"sim-{plays}";
    protected override IEnumerable<DeviceLink> Links => _links.Values.OrderBy(l => int.Parse(l.Address));

    public override Task<Result> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_connected) return Task.FromResult(Result.Success());
        foreach (var (address, make) in isNew ? [] : plays == ProtocolNames.ZWave ? SimulatedHome.ZWave : SimulatedHome.Zigbee) Add(address, make());
        LoadNames();
        _connected = true;
        foreach (var l in _links.Values) OnReady(l);
        OnConnected();
        Log.Info($"{Name}: simulated {plays} network with {_links.Count} devices");
        _ = Task.Run(() => LiveAsync(_stop.Token));
        return Task.FromResult(Result.Success());
    }

    private SimulatedLink Add(string address, SimulatedDevice made)
    {
        var link = new SimulatedLink(this, address, made);
        _links[address] = link;
        return link;
    }

    public override HealthStatus Health() => _connected ? HealthStatus.Healthy($"{Name}: simulated, {_links.Count} devices") : HealthStatus.Degraded($"{Name}: not started");

    public override async Task StopAsync() => await _stop.CancelAsync();

    public override async ValueTask DisposeAsync() => await StopAsync();

    // ── What happens by itself ──────────────────────────────────────────────

    private async Task LiveAsync(CancellationToken ct)
    {
        var random = new Random(1);
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                foreach (var l in _links.Values.Where(l => l.IsOnline)) l.Live(random);
            }
        }
        catch (OperationCanceledException) { }
    }

    internal void Tell(SimulatedLink link) => OnValuesChanged(link);
    internal void Button(SimulatedLink link, int number, ButtonAction action, int presses, int? slot = null) => OnButton(link, number, action, presses, slot);
    internal void Notice(SimulatedLink link, string name, object? data) => OnNotice(link, name, data);
    internal void Online(SimulatedLink link, bool on) => OnOnline(link, on);
    internal void Write(string message) => Log.Debug($"{Name}: {message}");

    // ── Adding and removing ─────────────────────────────────────────────────

    /// <summary>What people can do to the network: only while it waits for a button.</summary>
    public IReadOnlyList<SimulatedEvent> Presses => _button is null ? []
        : [new("join", "Press the button of a new device"), .. Devices.Select(d => new SimulatedEvent($"leave:{d.Address}", $"Press the button of {d.Name}"))];

    /// <summary>The product that joins next, or null for one that nobody knows.</summary>
    public string? NextProduct { get; set; }

    public bool Press(string id) => _button?.TrySetResult(id.StartsWith("leave:", StringComparison.Ordinal) ? id[6..] : null) == true;

    private async Task<Result<string?>> ButtonAsync(TimeSpan timeout, string busy, CancellationToken ct)
    {
        var mine = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _button, mine, null) is not null) return Error.Conflict(DeviceProtocolsErrors.Busy, busy);
        try { return Result<string?>.Success(await mine.Task.WaitAsync(timeout, ct)); }
        catch (TimeoutException) { return Error.Timeout(DeviceProtocolsErrors.Timeout, "No device was found in time."); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
        finally { _button = null; }
    }

    protected override Task<Result<AddedDevice>> AddAsync(AddDeviceRequest request, CancellationToken cancellationToken) => JoinAsync($"{Interlocked.Increment(ref _next)}", request, cancellationToken);

    protected override async Task<Result<AddedDevice>> ReplaceAsync(Device old, AddDeviceRequest request, CancellationToken cancellationToken)
    {
        if (old.IsOnline) return Error.Conflict(DeviceProtocolsErrors.Refused, $"{old.Name} still answers.");
        if (_links.TryGetValue(old.Address, out var gone)) NextProduct = gone.Product;
        return await JoinAsync(old.Address, request, cancellationToken);
    }

    private async Task<Result<AddedDevice>> JoinAsync(string address, AddDeviceRequest request, CancellationToken ct)
    {
        request.Progress?.Invoke(AddDeviceStage.Waiting);
        var pressed = await ButtonAsync(request.Timeout, "A device is being added or removed already.", ct);
        if (pressed.IsFailure) return pressed.Error!;
        if (pressed.Value is { } known) return Error.Conflict(DeviceProtocolsErrors.AddFailed, $"{(_links.TryGetValue(known, out var l) ? l.Device.Name : "This device")} is in this network already.");
        request.Progress?.Invoke(AddDeviceStage.Joining);
        await Task.Delay(1200, CancellationToken.None);
        // Z-Wave has a PIN, Zigbee an install code: the guide asks the same question.
        var code = request.AskCodeAsync is { } ask ? await ask(plays == ProtocolNames.ZWave ? "The first five digits of the code on its label. Any five digits work here." : "The install code on its label. Anything works here.", ct) : null;
        var link = Add(address, SimulatedHome.Make(NextProduct is { } id ? Catalog.FirstOrDefault(e => e.Id == id) : null, plays));
        NextProduct = null;
        OnAdded(link);
        request.Progress?.Invoke(AddDeviceStage.Reading);
        await Task.Delay(1800, CancellationToken.None);
        OnReady(link);
        return new AddedDevice(link.Device, code is { Length: > 0 } ? DeviceSecurity.Authenticated : DeviceSecurity.None, code is null or "", true);
    }

    public override async Task<Result<string?>> RemoveDeviceAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var pressed = await ButtonAsync(timeout ?? TimeSpan.FromMinutes(1), "A device is being added or removed already.", cancellationToken);
        if (pressed.IsFailure) return pressed.Error!;
        if (pressed.Value is not { } address || !_links.TryGetValue(address, out var link)) return Result<string?>.Success(null);
        var name = link.Device.Name;
        Forget(link);
        return Result<string?>.Success(name);
    }

    public override Task<Result> RemoveDeadDeviceAsync(Device device, CancellationToken cancellationToken = default)
    {
        if (device.Link is not SimulatedLink link || !_links.ContainsKey(link.Address)) return Task.FromResult<Result>(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network."));
        if (link.IsOnline) return Task.FromResult<Result>(Error.Conflict(DeviceProtocolsErrors.RemoveFailed, $"{device.Name} still answers. Remove it with its button."));
        Forget(link);
        return Task.FromResult(Result.Success());
    }

    private void Forget(SimulatedLink link)
    {
        OnRemoved(link);
        _links.TryRemove(link.Address, out _);
    }

    public override async Task<Result> RefreshDeviceAsync(Device device, CancellationToken cancellationToken = default) => await device.Link.PingAsync(cancellationToken);

    // ── Reading devices again ───────────────────────────────────────────────

    private readonly SemaphoreSlim _turn = new(1, 1);

    public override Result ReadDevices(IReadOnlyList<Device>? devices = null)
    {
        foreach (var d in devices ?? Devices)
        {
            if (!_links.TryGetValue(d.Address, out var link) || link.Now is { IsRunning: true }) continue;
            Reading(link, new(ReadingState.Queued));
            _ = ReadAsync(link, _stop.Token);
        }
        return Result.Success();
    }

    private void Reading(SimulatedLink link, DeviceReading now)
    {
        link.Now = now;
        OnReading(link);
    }

    private async Task ReadAsync(SimulatedLink link, CancellationToken ct)
    {
        try
        {
            if (link.IsSleeping)
            {
                if (!link.IsAwake) Reading(link, new(ReadingState.WaitingToWake));
                await link.WaitUntilAwakeAsync(ct);
            }
            else await _turn.WaitAsync(ct);
            try
            {
                string[] steps = ["What kind of device it is", "Which product it is", "Firmware", "Outputs", "What it can do", "Settings", "Settings", "Settings"];
                for (var i = 0; i < steps.Length; i++)
                {
                    Reading(link, new(ReadingState.Reading, (double)i / steps.Length, steps[i]));
                    await Task.Delay(link.IsOnline ? 350 : 1500, ct);
                    if (!link.IsOnline) { Reading(link, new(ReadingState.Failed, 0, null, "It does not answer.")); return; }
                    if (i != 1 || link.Really is not { } really) continue;
                    link = Add(link.Address, really()); // now it is known what it is
                }
                Reading(link, new(ReadingState.Read, 1));
                OnReady(link);
            }
            finally { if (!link.IsSleeping) _turn.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"{Name}: reading {link.Address} failed", ex);
            Reading(link, new(ReadingState.Failed, 0, null, ex.Message));
        }
    }

    // ── The map ─────────────────────────────────────────────────────────────

    public override bool HasMap => true;

    // Everyone near enough hears each other; the way to the controller goes through at most one other. The same every time.
    private readonly ConcurrentDictionary<string, string?> _via = new();

    private string? Via(SimulatedLink link) => _via.GetOrAdd(link.Address, a =>
    {
        var routers = _links.Values.Where(l => l.Address != a && int.Parse(l.Address) % 3 != 0 && l is { IsSleeping: false, IsOnline: true }).Select(l => l.Address).Order().ToList();
        return int.Parse(a) % 3 != 0 || routers.Count == 0 ? null : routers[int.Parse(a) % routers.Count];
    });

    private int Signal(SimulatedLink link) => link.Weak ? -94 : -52 - Seed(link.Address) % 28;
    private static int Seed(string address) => int.Parse(address) * 7919 % 97;

    public override Result<NetworkMap> GetMap()
    {
        if (!_connected) return Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The network {Name} is not connected.");
        const string stick = "1";
        var all = _links.Values.OrderBy(l => int.Parse(l.Address)).ToList();
        List<MapNode> nodes = [new(stick, "Controller") { IsController = true, IsRepeater = true, Hops = 0 }];
        List<MapLink> links = [];
        List<MapFinding> findings = [];
        foreach (var l in all)
        {
            var via = Via(l) is { } v && _links.TryGetValue(v, out var r) && r.IsOnline && r != l && Via(r) != l.Address ? r : null;
            nodes.Add(new MapNode(l.Address, l.Device.Name)
            {
                IsRepeater = !l.IsSleeping, IsSleeping = l.IsSleeping, IsOnline = l.IsOnline, Hops = l.IsOnline ? via is null ? 1 : 2 : null, LastSeen = l.LastSeen,
                Score = !l.IsOnline ? 0 : l.Weak ? 45 : 100 - (Seed(l.Address) % 15), Signal = l.IsOnline ? Signal(l) : null, RoundTripMs = l.IsOnline ? 20 + Seed(l.Address) : null,
            });
            foreach (var o in all.Where(o => int.Parse(o.Address) > int.Parse(l.Address) && !(o.IsSleeping && l.IsSleeping) && (Seed(o.Address) + Seed(l.Address)) % 5 < 2)) links.Add(new(MapLinkKind.Neighbor, l.Address, o.Address));
            if (!l.IsOnline) { links.Add(new(MapLinkKind.Failed, stick, l.Address)); continue; }
            links.Add(new(MapLinkKind.Route, via?.Address ?? stick, l.Address, Signal(l)));
            if (via is not null) links.Add(new(MapLinkKind.Neighbor, stick, l.Address));
        }
        if (all.Where(l => !l.IsOnline).ToList() is { Count: > 0 } dead)
            findings.Add(new("dead", MapSeverity.Problem, [.. dead.Select(l => l.Address)], $"{string.Join(", ", dead.Select(l => l.Device.Name))} {(dead.Count == 1 ? "does" : "do")} not answer", "No message got through the last times.", MapAction.CheckPower));
        if (all.Where(l => l is { IsOnline: true, Weak: true }).ToList() is { Count: > 0 } weak)
            findings.Add(new("weak-signal", MapSeverity.Warning, [.. weak.Select(l => l.Address)], $"{string.Join(", ", weak.Select(l => l.Device.Name))}: the signal is weak", "At -94 dBm messages get lost now and then. A device that is always on, halfway to the stick, would help.", MapAction.AddRepeater));
        var online = nodes.Where(n => n is { IsController: false, Score: not null }).ToList();
        return new NetworkMap(DateTimeOffset.UtcNow, online.Count == 0 ? 100 : (int)online.Average(n => n.Score!.Value), nodes, links, findings);
    }

    public override async Task<Result> RefreshMapAsync(CancellationToken cancellationToken = default)
    {
        await Task.Delay(600, cancellationToken);
        return Result.Success();
    }

    public override async Task<Result<LinkTest>> TestLinkAsync(Device device, CancellationToken cancellationToken = default)
    {
        if (device.Link is not SimulatedLink l) return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network.");
        if (!l.IsAwake) return Error.Conflict(DeviceProtocolsErrors.Unreachable, $"{device.Name} sleeps. Wake it first.");
        await Task.Delay(900, cancellationToken);
        return !l.IsOnline ? new LinkTest(5, 0, null, null) : new LinkTest(5, l.Weak ? 3 : 5, 20 + Seed(l.Address), Signal(l));
    }

    public override async Task<Result<RepairResult>> RepairAsync(IReadOnlyList<Device>? devices = null, IProgress<RepairProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var all = (devices ?? Devices).ToList();
        var failed = new Dictionary<string, string>();
        for (var i = 0; i < all.Count; i++)
        {
            progress?.Report(new(i, all.Count, all[i].Address, $"{all[i].Name}…"));
            try { await Task.Delay(700, cancellationToken); }
            catch (OperationCanceledException) { return new RepairResult(i - failed.Count, failed, true); }
            if (!all[i].IsOnline) failed[all[i].Address] = "It does not answer.";
            else _via.TryRemove(all[i].Address, out _);
            progress?.Report(new(i + 1, all.Count, all[i].Address, all[i].IsOnline ? $"{all[i].Name} has new routes." : $"{all[i].Name} does not answer."));
        }
        return new RepairResult(all.Count - failed.Count, failed, false);
    }
}
