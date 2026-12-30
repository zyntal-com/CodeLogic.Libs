using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Home;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>
/// A device, whatever protocol it speaks: what it is (<see cref="Info"/>), what can be set (<see cref="Settings"/>), what it can do
/// (<see cref="Functions"/>), how it is set up (<see cref="Setup"/>) and what it guides people through (<see cref="Guides"/>).
/// </summary>
/// <remarks>
/// Every product class derives from it and overrides the parts it knows more about, each with a class of its own; for the rest there is a
/// default that works from what the device tells about itself. What only one protocol needs is in <see cref="Protocols"/>.
/// </remarks>
public abstract class Device
{
    private DeviceLink? _link;

    // ── The parts of a product ──────────────────────────────────────────────

    /// <summary>What it is.</summary>
    public abstract DeviceInfo Info { get; }

    /// <summary>What can be set.</summary>
    public virtual DeviceSettings Settings => field ??= new DeviceSettings();

    /// <summary>
    /// What it can do, for menus and buttons: the functions of its class, and those that follow from its <see cref="Capabilities"/>, which
    /// have the same names for every device (<c>turnOn</c>, <c>setLevel</c>, <c>setTemperature</c> ...).
    /// </summary>
    public virtual DeviceFunctions Functions => field ??= new DeviceFunctions();

    /// <summary>How it is set up after it was added. By default it looks at what the device can do.</summary>
    public virtual DeviceSetup Setup => field ??= new DeviceSetup();

    /// <summary>What people are guided through, step by step. Every function has a guide, also without one of its own.</summary>
    public virtual DeviceGuides Guides => field ??= new DeviceGuides();

    /// <summary>What only one protocol needs to know, at most one part for each.</summary>
    public virtual IReadOnlyList<ProtocolPart> Protocols => [];

    // ── What it is right now ────────────────────────────────────────────────

    /// <summary>The connection to its network.</summary>
    /// <exception cref="InvalidOperationException">It is not in a network, e.g. because it was taken from a catalogue.</exception>
    public DeviceLink Link => _link ?? throw new InvalidOperationException($"{Info.FullName} is not in a network.");

    /// <summary>Whether it is in a network.</summary>
    public bool IsLinked => _link is not null;

    /// <summary>The network it is in.</summary>
    public Network Network => Link.Network;

    /// <summary>Its number or address in the network.</summary>
    public string Address => Link.Address;

    /// <summary>What tells it from every other device in every network, e.g. <c>House/5</c>.</summary>
    public string Key => $"{Network.Name}/{Address}";

    /// <summary>What to call it: the name the user gave it, else manufacturer and product.</summary>
    public string Name => _link?.Names.Name ?? Info.FullName;

    /// <summary>The object of the home it belongs to, e.g. a room, or null.</summary>
    public HomeObject? Object => Network.Objects.Resolve(Link.Names.ObjectId);

    /// <summary>Its name with the objects it is in, e.g. "House/Kitchen/Lamp".</summary>
    public string Path => Object is { } o ? $"{Network.Objects.PathOf(o)}/{Name}" : Name;

    /// <summary>Whether it was read completely and can be used.</summary>
    public bool IsReady => Link.IsReady;

    /// <summary>How far reading it is: which product it is, what it can do, how it is set. <see cref="Network.ReadDevices"/> starts it again.</summary>
    public DeviceReading Reading => Link.Reading;

    /// <summary>What feeds it: what it does in the network counts, else what is known about the product. Null when neither tells.</summary>
    public PowerSource? Power => _link?.Power ?? Info.Power;

    /// <summary>Whether it can be used: false when it does not answer any more.</summary>
    public bool IsOnline => Link.IsOnline;

    /// <summary>Whether it runs on a battery and is asleep most of the time: it gets commands when it wakes up.</summary>
    public bool IsSleeping => Link.IsSleeping;

    /// <summary>When it was last heard, or null when that was not in this run.</summary>
    public DateTimeOffset? LastSeen => Link.LastSeen;

    /// <summary>The firmware version, or null when it is not known yet.</summary>
    public Version? Firmware => _link?.Firmware;

    /// <summary>What it is and measures right now, under names that are the same for every device (<see cref="StateNames"/>).</summary>
    public IReadOnlyList<DeviceState> States => DeviceStates.Of(this);

    /// <summary>One of its states, or null when it does not have it.</summary>
    /// <param name="name">The name, e.g. <see cref="StateNames.On"/>, in any case.</param>
    /// <param name="endpoint">The endpoint, or null for the first one that has it.</param>
    public DeviceState? State(string name, byte? endpoint = null) =>
        States.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (endpoint is null || s.Endpoint == endpoint));

    /// <summary>What to call an endpoint: the name the user gave it, else the one of the product, else "Output 2".</summary>
    /// <param name="endpoint">The endpoint.</param>
    public string NameOfEndpoint(byte endpoint) =>
        _link?.Names.Endpoints.GetValueOrDefault(endpoint) ?? Info.Endpoints.GetValueOrDefault(endpoint) ?? (endpoint == 0 ? Name : $"Output {endpoint}");

    /// <summary>One of its states changed.</summary>
    public event Action<StateChangedEvent>? StateChanged;

    /// <summary>One of its buttons was used.</summary>
    public event Action<ButtonEvent>? ButtonUsed;

    // ── What it can do ──────────────────────────────────────────────────────

    /// <summary>
    /// What the device can do, as contracts that are the same for every device. An endpoint that does the same as the device itself
    /// takes its place, e.g. the outlets of a power strip.
    /// </summary>
    public IReadOnlyList<IDeviceCapability> Capabilities
    {
        get
        {
            var all = AllCapabilities().ToList();
            return _link?.KeepsRoot == true ? all : [.. all.Where(c => c.Endpoint != 0 || c is ILinks or IFirmwareUpdate || !all.Any(o => o.Endpoint != 0 && NamesOf(o).SequenceEqual(NamesOf(c))))];
        }
    }

    /// <summary>The device as something that it can do, or null when it cannot: <c>device.As&lt;IThermostat&gt;()</c>.</summary>
    /// <typeparam name="T">The contract, e.g. <see cref="ISwitch"/>.</typeparam>
    /// <param name="endpoint">The endpoint, or null for the first one that can.</param>
    public T? As<T>(byte? endpoint = null) where T : class, IDeviceCapability =>
        AllCapabilities().OfType<T>().FirstOrDefault(c => endpoint is null || c.Endpoint == endpoint);

    /// <summary>Everything of the device that can do something, e.g. every outlet of a power strip.</summary>
    /// <typeparam name="T">The contract, e.g. <see cref="ISwitch"/>.</typeparam>
    public IReadOnlyList<T> All<T>() where T : class, IDeviceCapability => [.. Capabilities.OfType<T>()];

    // The class itself first, then what it added, then what the device told about itself.
    private IEnumerable<IDeviceCapability> AllCapabilities()
    {
        List<IDeviceCapability> own = this is IDeviceCapability self ? [self, .. Functions.OwnCapabilities] : [.. Functions.OwnCapabilities];
        foreach (var c in own) yield return c;
        foreach (var c in _link?.Capabilities ?? [])
            if (!own.Any(o => o.Endpoint == c.Endpoint && Contracts(o).Intersect(Contracts(c)).Any())) yield return c;
    }

    // By hand and not by reflection, so that the library can be trimmed.
    private static IEnumerable<string> Contracts(IDeviceCapability c)
    {
        if (c is ISwitch) yield return nameof(ISwitch);
        if (c is IStatus) yield return nameof(IStatus);
        if (c is IColorLight) yield return nameof(IColorLight);
        if (c is IWhiteLight) yield return nameof(IWhiteLight);
        if (c is ICover) yield return nameof(ICover);
        if (c is IThermostat) yield return nameof(IThermostat);
        if (c is ILock) yield return nameof(ILock);
        if (c is ISensor) yield return nameof(ISensor);
        if (c is IMeter) yield return nameof(IMeter);
        if (c is IDetector) yield return nameof(IDetector);
        if (c is ISiren) yield return nameof(ISiren);
        if (c is IButtons) yield return nameof(IButtons);
        if (c is IBattery) yield return nameof(IBattery);
        if (c is ICodeSlots) yield return nameof(ICodeSlots);
        if (c is ILinks) yield return nameof(ILinks);
        if (c is IIdentify) yield return nameof(IIdentify);
        if (c is IFirmwareUpdate) yield return nameof(IFirmwareUpdate);
    }

    internal static IReadOnlyList<string> NamesOf(IDeviceCapability c) =>
        [.. Contracts(c).Concat(c is IDimmer ? [nameof(IDimmer)] : []).Select(n => char.ToLowerInvariant(n[1]) + n[2..])];

    /// <summary>
    /// Runs one of its <see cref="Functions"/> by name. When the device sleeps this does not wait for it, unless
    /// <paramref name="waitForSleeping"/> is set: the result then says <see cref="DeviceFunctionResult.IsQueued"/>, and
    /// <see cref="FunctionFinishedEvent"/> tells how it ended. Wrong arguments fail at once.
    /// </summary>
    /// <param name="function">The name, e.g. "turnOn", in any case.</param>
    /// <param name="arguments">The arguments, or null for none.</param>
    /// <param name="waitForSleeping">Whether to wait until a sleeping device woke up and did it.</param>
    /// <param name="cancellationToken">Cancels waiting, or a queued call.</param>
    public async Task<Result<DeviceFunctionResult>> RunAsync(string function, DeviceArguments? arguments = null, bool waitForSleeping = false, CancellationToken cancellationToken = default)
    {
        if (Functions.Find(function) is not { } f) return Error.NotFound(DeviceProtocolsErrors.FunctionNotFound, $"{Name} cannot do \"{function}\".");
        var run = f.InvokeAsync(arguments, cancellationToken);
        if (waitForSleeping || run.IsCompleted || Link.IsAwake) return await run.ConfigureAwait(false);
        _ = Task.Run(async () =>
        {
            Result<DeviceFunctionResult> done;
            try { done = await run.ConfigureAwait(false); }
            catch (OperationCanceledException) { done = Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled."); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Network.Log.Error($"{Key}: \"{f.Name}\" failed", ex);
                done = Error.Internal(DeviceProtocolsErrors.DeviceFailed, ex.Message);
            }
            Network.FunctionFinished(this, f.Name, done);
        }, CancellationToken.None);
        return new DeviceFunctionResult($"{Name} is asleep; it gets this when it wakes up.") { IsQueued = true };
    }

    // ── Changing it ─────────────────────────────────────────────────────────

    /// <summary>Gives it a name, or null for the one of the product.</summary>
    public Task<Result> RenameAsync(string? name, CancellationToken cancellationToken = default) => Network.RenameAsync(this, name, cancellationToken);

    /// <summary>Puts it in an object of the home, or in none.</summary>
    public Task<Result> MoveAsync(HomeObject? item, CancellationToken cancellationToken = default) => Network.MoveAsync(this, item, cancellationToken);

    /// <summary>Gives an endpoint a name, e.g. an outlet of a power strip, or null for the one of the product.</summary>
    public Task<Result> RenameEndpointAsync(byte endpoint, string? name, CancellationToken cancellationToken = default) => Network.RenameEndpointAsync(this, endpoint, name, cancellationToken);

    /// <summary>The settings with a recommended value.</summary>
    public IReadOnlyList<DeviceSetting> Recommended => [.. Settings.Where(s => s.Recommended is not null)];

    /// <summary>
    /// Writes every recommended setting that is not in place yet. The parts of one parameter are written one after the other,
    /// the rest at once, so a sleeping device gets them all at its next wake-up.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting; what was not sent yet is dropped.</param>
    /// <returns>One result per setting written; none when everything is in place.</returns>
    public async Task<IReadOnlyList<SettingResult>> ApplyRecommendedAsync(CancellationToken cancellationToken = default)
    {
        var pending = Recommended.Where(s => !s.IsAsRecommended && s.Address is not null).ToList();
        var results = await Task.WhenAll(pending.GroupBy(s => s.Address!.Group).Select(async group =>
        {
            var done = new List<SettingResult>();
            foreach (var s in group) done.Add(new SettingResult(s, await s.SetAsync(s.Recommended!.Value, cancellationToken).ConfigureAwait(false)));
            return done;
        })).ConfigureAwait(false);
        return [.. results.SelectMany(r => r)];
    }

    /// <summary>Called once it is in a network and all its parts work. Call the base method when you override it.</summary>
    protected virtual void OnLinked() { }

    internal void Attach(DeviceLink link)
    {
        _link = link;
        foreach (var part in (DeviceSection[])[Info, Settings, Functions, Setup, Guides, .. Protocols]) part.Attach(this);
        OnLinked();
    }

    internal void Raise(StateChangedEvent e) => StateChanged?.Invoke(e);

    internal void Raise(ButtonEvent e) => ButtonUsed?.Invoke(e);
}

/// <summary>The outcome of writing one setting.</summary>
/// <param name="Setting">The setting.</param>
/// <param name="Result">Whether the device took it.</param>
public sealed record SettingResult(DeviceSetting Setting, Result Result);

/// <summary>A device that is in no catalogue. It works from what it tells about itself.</summary>
public sealed class UnknownDevice : Device
{
    /// <inheritdoc/>
    public override DeviceInfo Info => IsLinked ? field ??= Link.DescribeUnknown() : field ?? new DeviceInfo();
}
