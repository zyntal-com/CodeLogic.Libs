using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CL.Domotics.Protocols.ZWave.Home;
using CL.Domotics.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>
/// A device: what it is (<see cref="Info"/>), what can be set (<see cref="Settings"/>) and what it can do
/// (<see cref="Functions"/>). Every device class derives from it, and a node that no class knows is a
/// <see cref="GenericDevice"/>. Get one with <c>controller.GetDevice(nodeId)</c>.
/// </summary>
/// <remarks>
/// A device class describes itself in its constructor (<see cref="Lifeline"/>, <see cref="Preset"/>, <see cref="Describe"/>,
/// <see cref="ReadAtWakeUp"/>, <see cref="AddFunction"/>, <see cref="AddFeature{T}"/>) and overrides what it does differently.
/// All of <see cref="DeviceHandler"/> is there as well, for commands and command classes of the manufacturer.
/// </remarks>
public abstract class Device : DeviceHandler
{
    private readonly List<DeviceAssociation> _associations = [];
    private readonly List<(ValueId Id, object Value, Func<DeviceTraits, bool>? When)> _presets = [];
    private readonly List<(byte Endpoint, Func<CommandClass, CommandClass?> Answer)> _answers = [];
    private readonly List<IDeviceCapability> _capabilities = [];
    private readonly List<(ValueId Id, Func<ValueMetadata, ValueMetadata> Change)> _descriptions = [];
    private readonly List<ValueId> _readAtWakeUp = [];
    private readonly List<DevicePoll> _polls = [];
    private readonly List<DeviceFeature> _features = [];
    private readonly DeviceFunctions _functions;
    private DeviceSettings? _settings;

    /// <summary>Creates the device.</summary>
    protected Device() => _functions = new DeviceFunctions(() => GenericFunctions.Of(this));

    /// <summary>What the device is.</summary>
    public abstract DeviceInfo Info { get; }

    // ── For applications ────────────────────────────────────────────────────

    /// <summary>The name of the controller whose network it is in.</summary>
    public string Controller => Driver.Name;

    /// <summary>The number of the device in its network.</summary>
    public ushort Id => Node.Id;

    /// <summary>What to call it: the name the user gave it (<c>controller.RenameDeviceAsync</c>), else manufacturer and product.</summary>
    public string Name => Node.CustomName ?? Info.FullName;

    /// <summary>The object of the home it belongs to, e.g. a room, or null (<c>controller.MoveDeviceAsync</c>).</summary>
    public HomeObject? Object => Driver.Options.Objects.Resolve(Node.ObjectId);

    /// <summary>Its name with the objects it is in, e.g. "House/Kitchen/Lamp".</summary>
    public string Path => Object is { } o ? $"{Driver.Options.Objects.PathOf(o)}/{Name}" : Name;

    /// <summary>Whether it was read completely and can be used.</summary>
    public bool IsReady => Node.IsReady;

    /// <summary>Whether it can be used: false when it does not answer any more.</summary>
    public bool IsOnline => Node.Status != NodeStatus.Dead;

    /// <summary>Whether it runs on a battery and is asleep most of the time: it gets commands when it wakes up.</summary>
    public bool IsSleeping => Node.IsSleeping;

    /// <summary>When it was last heard, or null when that was not in this run.</summary>
    public DateTimeOffset? LastSeen => Node.LastSeen;

    /// <summary>What it is and measures right now, under names that are the same for every device (<see cref="StateNames"/>).</summary>
    public IReadOnlyList<DeviceState> States => DeviceStates.Of(this);

    /// <summary>One of its states, or null when it does not have it.</summary>
    /// <param name="name">The name, e.g. <see cref="StateNames.On"/>, in any case.</param>
    /// <param name="endpoint">The endpoint, or null for the first one that has it.</param>
    public DeviceState? State(string name, byte? endpoint = null) =>
        States.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (endpoint is null || s.Endpoint == endpoint));

    /// <summary>What to call an endpoint: the name the user gave it, else the one of the product, else "Output 2".</summary>
    /// <param name="endpoint">The endpoint.</param>
    public string NameOfEndpoint(byte endpoint) => Node.EndpointNames.GetValueOrDefault(endpoint) ?? Info.Endpoints.GetValueOrDefault(endpoint) ?? (endpoint == 0 ? Name : $"Output {endpoint}");

    /// <summary>
    /// Runs one of its <see cref="Functions"/> by name. When the device sleeps this does not wait for it, unless
    /// <paramref name="waitForSleeping"/> is set: the result then says <see cref="DeviceFunctionResult.IsQueued"/>, and
    /// <c>ZWaveQueuedFunctionEvent</c> tells how it ended. Wrong arguments fail at once.
    /// </summary>
    /// <param name="function">The name, e.g. "turnOn", in any case.</param>
    /// <param name="arguments">The arguments, or null for none.</param>
    /// <param name="waitForSleeping">Whether to wait until a sleeping device woke up and did it.</param>
    /// <param name="cancellationToken">Cancels waiting, or a queued call.</param>
    public async Task<Result<DeviceFunctionResult>> RunAsync(string function, DeviceArguments? arguments = null, bool waitForSleeping = false, CancellationToken cancellationToken = default)
    {
        if (Functions.Find(function) is not { } f) return Error.NotFound(ZWaveErrors.NotSupported, $"{Name} cannot do \"{function}\".");
        var run = f.InvokeAsync(arguments, cancellationToken);
        if (waitForSleeping || run.IsCompleted || !IsSleeping || Node.Status == NodeStatus.Awake) return await run.ConfigureAwait(false);
        _ = Task.Run(async () =>
        {
            Result<DeviceFunctionResult> done;
            try { done = await run.ConfigureAwait(false); }
            catch (OperationCanceledException) { done = Error.Unavailable(ZWaveErrors.Cancelled, "Cancelled."); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Error($"Z-Wave: \"{f.Name}\" of node {Id} failed", ex);
                done = Error.Internal(ZWaveErrors.DeviceFailed, ex.Message);
            }
            Driver.RaiseQueuedFunction(this, f.Name, done);
        }, CancellationToken.None);
        return new DeviceFunctionResult($"{Name} is asleep; it gets this when it wakes up.") { IsQueued = true };
    }

    /// <summary>
    /// What can be set. A device class overrides it with a settings class of its own, which has a property per setting; all
    /// of them can also be found by name.
    /// </summary>
    public virtual DeviceSettings Settings => _settings ??= new DeviceSettings();

    /// <summary>
    /// What the device can do, for menus and buttons: the functions of its class, and those that follow from its
    /// <see cref="Capabilities"/>, which have the same names for every device (<c>turnOn</c>, <c>setLevel</c>, <c>setTemperature</c> ...).
    /// </summary>
    public DeviceFunctions Functions => _functions;

    /// <summary>Its parts with a behaviour of their own, e.g. the slots of a keypad.</summary>
    public IReadOnlyList<DeviceFeature> Features => _features;

    /// <summary>The association groups that are known.</summary>
    public IReadOnlyList<DeviceAssociation> Associations => [.. _associations.Where(a => Applies(a.When))];

    /// <summary>What an application shows for it. Empty: a view made from the values of the node.</summary>
    public virtual IReadOnlyList<ViewDefinition> Views => [];

    /// <summary>The firmware version, or null when it is not known yet.</summary>
    public Version? Firmware => Traits.Firmware;

    /// <summary>
    /// What the device can do, as contracts that are the same for every device. An endpoint that does the same as the device itself
    /// takes its place, e.g. the outlets of a power strip.
    /// </summary>
    public IReadOnlyList<IDeviceCapability> Capabilities
    {
        get
        {
            var all = AllCapabilities().ToList();
            return Quirks.KeepsRootValues ? all : [.. all.Where(c => c.Endpoint != 0 || !all.Any(o => o.Endpoint != 0 && o.GetType() == c.GetType()))];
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

    // The class itself first, then what it added, then what every device with these command classes can do.
    private IEnumerable<IDeviceCapability> AllCapabilities()
    {
        List<IDeviceCapability> own = this is IDeviceCapability self ? [self, .. _capabilities] : _capabilities;
        foreach (var c in own) yield return c;
        foreach (var endpoint in (byte[])[0, .. Node.EndpointIndexes])
        {
            foreach (var c in GenericCapabilities.Of(this, endpoint))
            {
                if (!own.Any(o => o.Endpoint == endpoint && Contracts(o).Intersect(Contracts(c)).Any())) yield return c;
            }
        }
    }

    // By hand and not by reflection, so that the library can be trimmed.
    private static IEnumerable<string> Contracts(IDeviceCapability c)
    {
        if (c is ISwitch) yield return nameof(ISwitch);
        if (c is IColorLight) yield return nameof(IColorLight);
        if (c is ICover) yield return nameof(ICover);
        if (c is IThermostat) yield return nameof(IThermostat);
        if (c is ILock) yield return nameof(ILock);
        if (c is ISensor) yield return nameof(ISensor);
        if (c is IMeter) yield return nameof(IMeter);
        if (c is IDetector) yield return nameof(IDetector);
        if (c is ISiren) yield return nameof(ISiren);
        if (c is IButtons) yield return nameof(IButtons);
        if (c is IBattery) yield return nameof(IBattery);
    }

    internal static IReadOnlyList<string> NamesOf(IDeviceCapability c) =>
        [.. Contracts(c).Concat(c is IDimmer ? [nameof(IDimmer)] : []).Select(n => char.ToLowerInvariant(n[1]) + n[2..])];

    /// <inheritdoc/>
    public override string? DisplayName => Info.FullName;

    // ── For device classes: what the device is like ──────────────────────────

    /// <summary>
    /// Whether the settings are read after the interview. Devices with Configuration version 1 or 2 cannot list them
    /// themselves.
    /// </summary>
    protected virtual bool ReadsSettings => true;

    /// <summary>Adds an association group.</summary>
    /// <param name="group">The group (1–255).</param>
    /// <param name="label">What it is for.</param>
    /// <param name="maxNodes">How many nodes fit, or null.</param>
    /// <param name="lifeline">Whether the controller must be in it.</param>
    protected void Association(int group, string label, int? maxNodes = null, bool lifeline = false) =>
        Association(new DeviceAssociation(group, label, maxNodes, lifeline));

    /// <summary>Adds an association group.</summary>
    protected void Association(DeviceAssociation association) => _associations.Add(association);

    /// <summary>
    /// Adds something the device can do in its own way. It takes the place of what <see cref="Capabilities"/> has by default for
    /// the same contract and endpoint.
    /// </summary>
    protected T AddCapability<T>(T capability) where T : class, IDeviceCapability
    {
        ArgumentNullException.ThrowIfNull(capability);
        _capabilities.Add(capability);
        return capability;
    }

    /// <summary>
    /// Answers a question for the device, which answers it wrongly: it is not sent, and the answer is used as if it came from the
    /// device. Return null to ask the device after all.
    /// </summary>
    /// <typeparam name="TGet">The question.</typeparam>
    /// <param name="answer">Returns the report.</param>
    /// <param name="endpoint">The endpoint that is asked.</param>
    protected void Answer<TGet>(Func<TGet, CommandClass?> answer, byte endpoint = 0) where TGet : CommandClass
    {
        ArgumentNullException.ThrowIfNull(answer);
        _answers.Add((endpoint, q => q is TGet get ? answer(get) : null));
    }

    /// <summary>Adds the association group through which the device reports to the controller.</summary>
    /// <param name="group">The group (1–255).</param>
    /// <param name="maxNodes">How many nodes fit, or null.</param>
    /// <param name="label">What it is for.</param>
    protected void Lifeline(int group, int? maxNodes = null, string label = "Lifeline") => Association(group, label, maxNodes, lifeline: true);

    /// <summary>Sets a value before the interview, which then trusts it instead of asking a device that answers it wrongly.</summary>
    /// <param name="id">The value.</param>
    /// <param name="value">What it is.</param>
    /// <param name="when">The versions of the device that need it, or null for all.</param>
    protected void Preset(ValueId id, object value, Func<DeviceTraits, bool>? when = null) => _presets.Add((id, value, when));

    /// <summary>Corrects what the interview says about a value, e.g. its range.</summary>
    /// <param name="id">The value.</param>
    /// <param name="change">Returns the corrected description.</param>
    protected void Describe(ValueId id, Func<ValueMetadata, ValueMetadata> change) => _descriptions.Add((id, change));

    /// <summary>Reads these values every time the device wakes up.</summary>
    protected void ReadAtWakeUp(params ValueId[] ids) => _readAtWakeUp.AddRange(ids);

    /// <summary>Reads a value every so often, when polling is on.</summary>
    /// <param name="id">The value.</param>
    /// <param name="interval">At least a minute.</param>
    protected void PollEvery(ValueId id, TimeSpan interval) => _polls.Add(new DevicePoll(id, (int)interval.TotalSeconds));

    /// <summary>Adds something the device can do.</summary>
    protected void AddFunction(DeviceFunction function) => _functions.Add(function);

    /// <summary>Adds a part with a behaviour of its own, and its functions.</summary>
    protected T AddFeature<T>(T feature) where T : DeviceFeature
    {
        ArgumentNullException.ThrowIfNull(feature);
        _features.Add(feature);
        foreach (var function in feature.Functions) _functions.Add(function);
        return feature;
    }

    // ── For device classes: working with values ──────────────────────────────

    /// <summary>A stored value as <typeparamref name="T"/>, or its default when it is not known.</summary>
    protected T? Read<T>(ValueId id)
    {
        var value = Node.GetValue(id);
        if (value is T t) return t;
        if (value is null) return default;
        try
        {
            return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return default;
        }
    }

    /// <summary>Sets a value of the device.</summary>
    protected Task<Result> WriteAsync(ValueId id, object? value, CancellationToken cancellationToken = default) =>
        Driver.SetValueAsync(Node.Id, id, value, null, cancellationToken);

    /// <summary>Sends a command to the device. The answer is null for a command without one.</summary>
    protected Task<Result<CommandClass?>> SendAsync(CommandClass command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.NodeId = Node.Id;
        return Driver.SendCommandAsync(command, null, cancellationToken);
    }

    // ── Recommended settings ─────────────────────────────────────────────────

    /// <summary>The settings with a recommended value: what each one is now, and whether it is in place.</summary>
    public IReadOnlyList<RecommendedSetting> Recommendations =>
        [.. Settings.Where(s => s.Recommended is not null).Select(s => new RecommendedSetting(s.ValueId, s.Label, s.Parameter, s.Value,
            s.Recommended!.Value, s.Recommended.Reason, s.IsAsRecommended))];

    /// <summary>
    /// Writes every recommended setting that is not in place yet. The parts of one parameter are written one after the other,
    /// the rest at once, so a sleeping device gets them all at its next wake-up.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting (commands not sent yet are dropped).</param>
    /// <returns>One result per setting written (none when everything is in place).</returns>
    public async Task<IReadOnlyList<RecommendedResult>> ApplyRecommendedAsync(CancellationToken cancellationToken = default)
    {
        var pending = Settings.Where(s => s is { Recommended: not null, IsAsRecommended: false }).ToList();
        var results = await Task.WhenAll(pending.GroupBy(s => s.Parameter is { } n ? $"p{n}" : s.ValueId.ToString()).Select(async group =>
        {
            var done = new List<RecommendedResult>();
            foreach (var s in group)
            {
                var set = await s.SetAsync(s.Recommended!.Value, cancellationToken).ConfigureAwait(false);
                done.Add(new RecommendedResult(s.ValueId, s.Label, set.IsSuccess, set.Error?.Message));
            }
            return done;
        })).ConfigureAwait(false);
        return [.. results.SelectMany(r => r)];
    }

    // ── The driver's side ────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override IReadOnlyList<int>? LifelineGroups =>
        Associations.Where(a => a is { IsLifeline: true, Endpoint: 0 }).Select(a => a.Group).Distinct().Order().ToList() is { Count: > 0 } groups ? groups : null;

    /// <inheritdoc/>
    public override bool UsesNodeAssociation(int group) => Associations.Any(a => a.Group == group && a is { Endpoint: 0, NodeOnly: true });

    /// <inheritdoc/>
    public override bool UsesEndpointAssociation(int group) => Associations.Any(a => a.Group == group && a is { Endpoint: 0, EndpointOnly: true });

    /// <inheritdoc/>
    public override bool IsPreset(ValueId id) => _presets.Any(p => p.Id == id && Applies(p.When));

    /// <inheritdoc/>
    public override bool CanRead(ValueId id) => !Settings.Any(s => s.IsWriteOnly && s.ValueId == id);

    /// <inheritdoc/>
    public override CommandClass? AnswerFor(CommandClass question)
    {
        foreach (var (endpoint, answer) in _answers)
        {
            if (endpoint == question.EndpointIndex && answer(question) is { } report) return report;
        }
        return null;
    }

    private bool Applies(Func<DeviceTraits, bool>? when) => when is null || when(Traits);

    /// <inheritdoc/>
    public override IReadOnlyList<DevicePoll> Polls => _polls;

    /// <inheritdoc/>
    public override bool UsesBasicSet => Quirks.BasicSet != BasicSetMeaning.State;

    /// <inheritdoc/>
    public override IReadOnlyList<ValueUpdate>? MapValues(CommandClass command) =>
        Quirks is var quirks && ReferenceEquals(quirks, DeviceQuirks.None) ? null : QuirkMapper.Map(Node, command, quirks);

    /// <inheritdoc/>
    public override void OnSendingCommand(CommandClass command) => Quirks.Numbers?.Apply(command);

    /// <inheritdoc/>
    public override CcDefinition? GetDefinition(CommandClasses cc) =>
        _features.Select(f => f.GetDefinition(cc)).FirstOrDefault(d => d is not null);

    /// <summary>Called once the device belongs to its node. Call the base method when you override it.</summary>
    protected override void OnAttached()
    {
        Settings.Attach(this);
        OnTraitsKnown();
        foreach (var feature in _features) feature.Attach(this);
    }

    /// <summary>Called when the IDs are known, and again when the firmware is.</summary>
    internal override void OnTraitsKnown()
    {
        foreach (var (id, value, when) in _presets)
        {
            if (Node.GetValue(id) is null && Applies(when)) Driver.StoreValue(Node, new ValueUpdate(id, value));
        }
        ApplyDescriptions();
    }

    /// <summary>Called after the interview. Call the base method when you override it.</summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public override async Task OnInterviewCompleteAsync(CancellationToken cancellationToken)
    {
        ApplyDescriptions();
        if (ReadsSettings && Node.Supports(CommandClasses.Configuration, 0))
        {
            await ReadSettingsAsync(MessagePriority.Normal, cancellationToken).ConfigureAwait(false);
        }
        foreach (var feature in _features)
        {
            try
            {
                await feature.OnInterviewCompleteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                Logger.Error($"Z-Wave: \"{feature.Id}\" of node {Node.Id} failed after the interview", ex);
            }
        }
    }

    /// <summary>Called for each received command. Call the base method when you override it.</summary>
    /// <param name="command">The command.</param>
    public override bool OnCommandReceived(CommandClass command)
    {
        var handled = false;
        foreach (var feature in _features) handled |= feature.OnCommandReceived(command);
        return handled;
    }

    /// <summary>Called when the device wakes up. Call the base method when you override it.</summary>
    public override void OnWakeUp()
    {
        foreach (var feature in _features) feature.OnWakeUp();
        if (_readAtWakeUp.Count == 0 || Node.InterviewStage != InterviewStage.Complete) return;
        // In the background: the commands are queued for the node while it is awake.
        _ = Task.Run(async () =>
        {
            foreach (var id in _readAtWakeUp)
            {
                var r = await Driver.PollValueAsync(Node.Id, id).ConfigureAwait(false);
                if (r.IsFailure) Logger.Debug($"Z-Wave: node {Node.Id}: reading {id} at the wake-up failed: {r.Error!.Message}");
            }
        });
    }

    // With the firmware: another one can have other settings, and other parts of a parameter.
    private string SettingsKey => $"{Info.Id}:{Settings.Defined.Count}:{Traits.Firmware}";

    /// <summary>
    /// Whether this class has settings that were never read: the device was read before the class was known, e.g. before an
    /// update of the package that brought it.
    /// </summary>
    internal bool HasUnreadSettings => ReadsSettings && Settings.Defined.Count > 0 && Node.Supports(CommandClasses.Configuration, 0) && Node.SettingsReadFor != SettingsKey;

    internal async Task ReadSettingsAsync(MessagePriority priority, CancellationToken cancellationToken)
    {
        var reached = await Settings.ReadUnknownAsync(priority, cancellationToken).ConfigureAwait(false);
        ApplyDescriptions(); // the reports store their own metadata
        // Not when the device did not answer at all, or the work was stopped: then they are read at a later start.
        if (reached) Node.SettingsReadFor = SettingsKey;
    }

    // After anything the interview stored.
    private void ApplyDescriptions()
    {
        Settings.DescribeParameters();
        foreach (var (id, change) in _descriptions) Node.SetMetadata(id, change(Node.GetMetadata(id) ?? new ValueMetadata()));
    }

    // Features and settings work through their device.
    internal CL.Domotics.Protocols.ZWave.Driver.ZWaveDriver DriverOfNode => Driver;
    internal CodeLogic.Core.Logging.ILogger Log => Logger;
    internal void Raise(string name, object? data, string? source) => RaiseEvent(name, data, source);
}

/// <summary>What a device is.</summary>
public sealed record DeviceInfo
{
    /// <summary>A unique ID, e.g. <c>danfoss/lc-13</c>; null for a device that is not known.</summary>
    public string? Id { get; init; }

    /// <summary>The manufacturer, or null when it is not known.</summary>
    public string? Manufacturer { get; init; }

    /// <summary>The product name.</summary>
    public required string Name { get; init; }

    /// <summary>A short description.</summary>
    public string? Description { get; init; }

    /// <summary>An icon name for applications, e.g. "radiator".</summary>
    public string? Icon { get; init; }

    /// <summary>A category for applications, e.g. "climate".</summary>
    public string? Category { get; init; }

    /// <summary>Good to know: how to wake it, what it does differently.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>How to include, exclude, reset and wake it.</summary>
    public DeviceInstructions Instructions { get; init; } = DeviceInstructions.None;

    /// <summary>The address of the manual, or null.</summary>
    public string? Manual { get; init; }

    /// <summary>Names of its endpoints, e.g. of the outlets of a power strip.</summary>
    public IReadOnlyDictionary<int, string> Endpoints { get; init; } = new Dictionary<int, string>();

    /// <summary>Endpoints that belong to the same part of the device.</summary>
    public IReadOnlyList<DevicePart> Parts { get; init; } = [];

    /// <summary>Names of its buttons.</summary>
    public IReadOnlyList<DeviceButton> Buttons { get; init; } = [];

    /// <summary>Where the data comes from.</summary>
    public string? Credits { get; init; }

    /// <summary>Manufacturer and name.</summary>
    public string FullName => Manufacturer is null ? Name : $"{Manufacturer} {Name}";
}

/// <summary>An association group.</summary>
/// <param name="Group">The group (1–255).</param>
/// <param name="Label">What it is for.</param>
/// <param name="MaxNodes">How many nodes fit, or null.</param>
/// <param name="IsLifeline">Whether the controller must be in it.</param>
public sealed record DeviceAssociation(int Group, string Label, int? MaxNodes, bool IsLifeline)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>The endpoint that has it.</summary>
    public byte Endpoint { get; init; }

    /// <summary>Whether the controller must be in it without an endpoint, although the device takes one.</summary>
    public bool NodeOnly { get; init; }

    /// <summary>Whether the controller must be in it with its endpoint 0: the device then tells which of its endpoints a report is from.</summary>
    public bool EndpointOnly { get; init; }

    /// <summary>The versions of the device that have it, or null for all.</summary>
    public Func<DeviceTraits, bool>? When { get; init; }
}

/// <summary>What to do with a device by hand, as its manufacturer says it.</summary>
public sealed record DeviceInstructions
{
    /// <summary>No instructions.</summary>
    public static DeviceInstructions None { get; } = new();

    /// <summary>How to add it to a network.</summary>
    public string? Inclusion { get; init; }

    /// <summary>How to remove it from a network.</summary>
    public string? Exclusion { get; init; }

    /// <summary>How to set it back to its factory settings.</summary>
    public string? Reset { get; init; }

    /// <summary>How to wake it.</summary>
    public string? WakeUp { get; init; }
}

/// <summary>A part of a device with several endpoints, e.g. a clamp of an energy meter.</summary>
/// <param name="Label">Its name.</param>
/// <param name="Endpoints">Its endpoints.</param>
/// <param name="IsMain">Whether it stands for the device as a whole.</param>
public sealed record DevicePart(string Label, IReadOnlyList<int> Endpoints, bool IsMain = false);

/// <summary>A recommended setting of a node and its state.</summary>
/// <param name="Value">The value.</param>
/// <param name="Label">Label.</param>
/// <param name="Parameter">Configuration parameter number, or null for other values.</param>
/// <param name="Current">The current value, or null when it is not known.</param>
/// <param name="Recommended">The recommended value.</param>
/// <param name="Reason">Why.</param>
/// <param name="Applied">Whether the current value is the recommended one.</param>
public sealed record RecommendedSetting(ValueId Value, string Label, int? Parameter, object? Current, object? Recommended, string Reason, bool Applied);

/// <summary>The outcome of writing one recommended setting.</summary>
/// <param name="Value">The value.</param>
/// <param name="Label">Label.</param>
/// <param name="Success">Whether the device took it.</param>
/// <param name="Error">The error message, when it failed.</param>
public sealed record RecommendedResult(ValueId Value, string Label, bool Success, string? Error);
