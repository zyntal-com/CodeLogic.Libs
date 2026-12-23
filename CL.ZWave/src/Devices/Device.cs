using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Core;
using CL.ZWave.Devices.Views;
using CL.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.ZWave.Devices;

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
    private readonly Dictionary<ValueId, object> _presets = [];
    private readonly List<(ValueId Id, Func<ValueMetadata, ValueMetadata> Change)> _descriptions = [];
    private readonly List<ValueId> _readAtWakeUp = [];
    private readonly List<DevicePoll> _polls = [];
    private readonly List<DeviceFeature> _features = [];
    private readonly DeviceFunctions _functions = new();
    private DeviceSettings? _settings;

    /// <summary>What the device is.</summary>
    public abstract DeviceInfo Info { get; }

    /// <summary>
    /// What can be set. A device class overrides it with a settings class of its own, which has a property per setting; all
    /// of them can also be found by name.
    /// </summary>
    public virtual DeviceSettings Settings => _settings ??= new DeviceSettings();

    /// <summary>What the device can do, for menus and buttons. Device classes have methods for the same things.</summary>
    public DeviceFunctions Functions => _functions;

    /// <summary>Its parts with a behaviour of their own, e.g. the slots of a keypad.</summary>
    public IReadOnlyList<DeviceFeature> Features => _features;

    /// <summary>The association groups that are known.</summary>
    public IReadOnlyList<DeviceAssociation> Associations => _associations;

    /// <summary>What an application shows for it. Empty: a view made from the values of the node.</summary>
    public virtual IReadOnlyList<ViewDefinition> Views => [];

    /// <summary>The firmware version, or null when it is not known yet.</summary>
    public Version? Firmware =>
        Node.GetValue(new ValueId(CommandClasses.Version, 0, "firmwareVersions")) is IEnumerable<string> versions
        && versions.FirstOrDefault() is { } first && Version.TryParse(first, out var v) ? v : null;

    /// <inheritdoc/>
    public override string? DisplayName => Info.FullName;

    // ── For device classes: what the device is like ──────────────────────────

    /// <summary>How Basic Set commands of the device are read. Default: as a report of its state.</summary>
    protected virtual BasicSetMeaning BasicSet => BasicSetMeaning.State;

    /// <summary>The number encoding the device accepts in setpoints, or null for the smallest one.</summary>
    protected virtual NumberEncoding? NumberEncoding => null;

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
        _associations.Add(new DeviceAssociation(group, label, maxNodes, lifeline));

    /// <summary>Adds the association group through which the device reports to the controller.</summary>
    /// <param name="group">The group (1–255).</param>
    /// <param name="maxNodes">How many nodes fit, or null.</param>
    /// <param name="label">What it is for.</param>
    protected void Lifeline(int group, int? maxNodes = null, string label = "Lifeline") => Association(group, label, maxNodes, lifeline: true);

    /// <summary>Sets a value before the interview, which then trusts it instead of asking a device that answers it wrongly.</summary>
    /// <param name="id">The value.</param>
    /// <param name="value">What it is.</param>
    protected void Preset(ValueId id, object value) => _presets[id] = value;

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
        _associations.Any(a => a.IsLifeline) ? [.. _associations.Where(a => a.IsLifeline).Select(a => a.Group)] : null;

    /// <inheritdoc/>
    public override bool IsPreset(ValueId id) => _presets.ContainsKey(id);

    /// <inheritdoc/>
    public override IReadOnlyList<DevicePoll> Polls => _polls;

    /// <inheritdoc/>
    public override bool UsesBasicSet => BasicSet != BasicSetMeaning.State;

    /// <inheritdoc/>
    public override IReadOnlyList<ValueUpdate>? MapValues(CommandClass command) =>
        BasicSet == BasicSetMeaning.State ? null : BasicSetMapper.Map(Node, command, BasicSet);

    /// <inheritdoc/>
    public override void OnSendingCommand(CommandClass command) => NumberEncoding?.Apply(command);

    /// <inheritdoc/>
    public override CcDefinition? GetDefinition(CommandClasses cc) =>
        _features.Select(f => f.GetDefinition(cc)).FirstOrDefault(d => d is not null);

    /// <summary>Called once the device belongs to its node. Call the base method when you override it.</summary>
    protected override void OnAttached()
    {
        Settings.Attach(this);
        foreach (var (id, value) in _presets)
        {
            if (Node.GetValue(id) is null) Driver.StoreValue(Node, new ValueUpdate(id, value));
        }
        ApplyDescriptions();
        foreach (var feature in _features) feature.Attach(this);
    }

    /// <summary>Called after the interview. Call the base method when you override it.</summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public override async Task OnInterviewCompleteAsync(CancellationToken cancellationToken)
    {
        ApplyDescriptions();
        if (ReadsSettings && Node.Supports(CommandClasses.Configuration, 0))
        {
            await Settings.ReadUnknownAsync(cancellationToken).ConfigureAwait(false);
            ApplyDescriptions(); // the reports store their own metadata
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

    // After anything the interview stored.
    private void ApplyDescriptions()
    {
        Settings.DescribeParameters();
        foreach (var (id, change) in _descriptions) Node.SetMetadata(id, change(Node.GetMetadata(id) ?? new ValueMetadata()));
    }

    // Features and settings work through their device.
    internal CL.ZWave.Driver.ZWaveDriver DriverOfNode => Driver;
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
public sealed record DeviceAssociation(int Group, string Label, int? MaxNodes, bool IsLifeline);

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
