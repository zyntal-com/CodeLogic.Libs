using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>
/// What only Z-Wave needs to know about a product: its association groups, what it does differently from the specification, commands of
/// its manufacturer. A device class has a class derived from this one in <see cref="Device.Protocols"/>, when it needs one: it describes
/// itself in its constructor and overrides what is special.
/// </summary>
public class ZWavePart : ProtocolPart, IDeviceInterviewOverrides
{
    private readonly List<DeviceAssociation> _associations = [];
    private readonly List<(ValueId Id, object Value, Func<DeviceTraits, bool>? When)> _presets = [];
    private readonly List<(byte Endpoint, Func<CommandClass, CommandClass?> Answer)> _answers = [];
    private readonly List<(ValueId Id, Func<ValueMetadata, ValueMetadata> Change)> _descriptions = [];
    private readonly List<ValueId> _readAtWakeUp = [];
    private readonly List<DevicePoll> _polls = [];
    private readonly List<ZWaveFeature> _features = [];
    private readonly List<DeviceFunction> _functions = [];
    private readonly ConcurrentDictionary<CommandClasses, CcDefinition?> _definitions = new();
    private ZWaveLink? _link;

    /// <inheritdoc/>
    public sealed override string Protocol => ProtocolNames.ZWave;

    // ── The node ────────────────────────────────────────────────────────────

    private ZWaveLink Link => _link ?? throw new InvalidOperationException("The device does not belong to a node yet.");

    /// <summary>The node.</summary>
    public ZWaveNode Node => Link.Node;

    /// <summary>Its IDs and firmware, for what not every version of it has.</summary>
    public DeviceTraits Traits => _link is { } link ? DeviceTraits.Of(link.Node) : default;

    /// <summary>The driver.</summary>
    protected internal ZWaveDriver Driver => Link.Driver;

    /// <summary>The log.</summary>
    protected ILogger Logger => Driver.Logger;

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


    // ── What the device is like ─────────────────────────────────────────────

    /// <summary>How the device differs from the specification. It is asked all the time, so return the same objects every time.</summary>
    public virtual DeviceQuirks Quirks => DeviceQuirks.None;

    /// <summary>What to do with the codes of the device on its first interview, or null for the usual way.</summary>
    public virtual UserCodeAction? UserCodes => null;

    /// <summary>What to call the status of a device that keeps one (<see cref="IStatus"/>), when its manual has better words.</summary>
    public virtual StatusText StatusText => StatusText.Standard;

    /// <summary>Whether the settings are read after the interview. Devices with Configuration version 1 or 2 cannot list them themselves.</summary>
    public virtual bool ReadsSettings => true;

    /// <summary>The association groups that are known.</summary>
    public IReadOnlyList<DeviceAssociation> Associations => [.. _associations.Where(a => Applies(a.When))];

    /// <summary>Parts of the device with a behaviour of their own, e.g. the slots of a keypad.</summary>
    public IReadOnlyList<ZWaveFeature> Features => _features;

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


    /// <summary>Adds something the device can only do with commands of Z-Wave. What works for every protocol belongs in <see cref="Device.Functions"/>.</summary>
    protected void AddFunction(DeviceFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        _functions.Add(function);
    }

    internal IEnumerable<DeviceFunction> Functions => _functions.Concat(_features.SelectMany(f => f.Functions));

    /// <summary>Adds a part with a behaviour of its own, and its functions.</summary>
    protected T AddFeature<T>(T feature) where T : ZWaveFeature
    {
        ArgumentNullException.ThrowIfNull(feature);
        _features.Add(feature);
        return feature;
    }

    // ── What it does in its own way ─────────────────────────────────────────

    /// <summary>Called once it belongs to its node.</summary>
    protected virtual void OnNode() { }

    /// <summary>
    /// How a command class works on this device, when it is not the standard way; null for the standard definition.
    /// <list type="bullet">
    /// <item>More commands in a standard class: <c>BinarySwitchCc.Definition.WithCommands(...)</c>.</item>
    /// <item>Another way to set, read or interview it: <c>BinarySwitchCc.Definition with { SetValue = ... }</c>.</item>
    /// <item>A class of the manufacturer: a new <see cref="CcDefinition"/>.</item>
    /// </list>
    /// It is used for everything the driver does with the class on this node: reading received commands, setting and
    /// polling values, groups, the interview and refreshes.
    /// </summary>
    /// <remarks>
    /// Called once per class, after it got its node. Not for security, encapsulation and protocol classes
    /// (<see cref="CcRegistry.CanBeOverridden"/>), and <see cref="CcDefinition.NeverSecure"/> has no effect: commands to a secure
    /// node stay encrypted. Until the node's manufacturer and product are known the standard definition is used.
    /// </remarks>
    /// <param name="cc">The command class.</param>
    public virtual CcDefinition? GetDefinition(CommandClasses cc) => null;

    /// <summary>Return true to leave a CC out of the interview (e.g. one the device answers wrongly).</summary>
    /// <param name="cc">The CC.</param>
    /// <param name="endpoint">The endpoint.</param>
    public virtual bool SkipInterview(CommandClasses cc, byte endpoint) => false;

    /// <summary>Called after the generic interview, before the node is marked ready: extra queries or settings.</summary>
    public virtual Task OnInterviewCompleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Called for every command received from the node, before its values are stored. Return true when the handler
    /// took care of it and the generic value handling must be skipped; events and waiters still see the command.
    /// </summary>
    /// <param name="command">The innermost command (encapsulation removed).</param>
    public virtual bool OnCommandReceived(CommandClass command) => false;

    /// <summary>Called when the node sends a Wake Up Notification.</summary>
    public virtual void OnWakeUp() { }

    /// <summary>
    /// Reports something of its own: raised as <see cref="ZWaveDriver.DeviceEvent"/> and, with the library, published as
    /// <c>ZWaveDeviceEvent</c>.
    /// </summary>
    /// <param name="name">The name of the event.</param>
    /// <param name="data">Its data, or null.</param>
    /// <param name="source">The part of the device it comes from, or null.</param>
    protected internal void RaiseEvent(string name, object? data = null, string? source = null) =>
        Driver.RaiseDeviceEvent(new DeviceEventArgs(Node, name, data, source));

    /// <summary>Whether Supervision may be used with the node. False for devices that claim it but answer it wrongly.</summary>
    public virtual bool UseSupervision => true;

    // ── The driver's side ───────────────────────────────────────────────────

    /// <inheritdoc/>
    public bool KnowsAllSettings => Device.Settings.IsComplete;

    /// <inheritdoc/>
    public virtual IReadOnlyList<int>? LifelineGroups =>
        Associations.Where(a => a is { IsLifeline: true, Endpoint: 0 }).Select(a => a.Group).Distinct().Order().ToList() is { Count: > 0 } groups ? groups : null;

    /// <inheritdoc/>
    public virtual bool UsesNodeAssociation(int group) => Associations.Any(a => a.Group == group && a is { Endpoint: 0, NodeOnly: true });

    /// <inheritdoc/>
    public virtual bool UsesEndpointAssociation(int group) => Associations.Any(a => a.Group == group && a is { Endpoint: 0, EndpointOnly: true });

    /// <inheritdoc/>
    public virtual bool IsPreset(ValueId id) => _presets.Any(p => p.Id == id && Applies(p.When));

    /// <inheritdoc/>
    public virtual bool CanRead(ValueId id) => !Device.Settings.Any(s => s.IsWriteOnly && Equals(s.Address?.Key, id));

    /// <summary>The answer to a question that would be sent to the device, or null to ask it: for devices that answer wrongly.</summary>
    /// <param name="question">The command about to be sent.</param>
    public virtual CommandClass? AnswerFor(CommandClass question)
    {
        foreach (var (endpoint, answer) in _answers)
        {
            if (endpoint == question.EndpointIndex && answer(question) is { } report) return report;
        }
        return null;
    }

    /// <summary>Values to read every so often, for a device that does not report them. Only used when polling is on.</summary>
    public virtual IReadOnlyList<DevicePoll> Polls => _polls;

    /// <summary>
    /// Whether the device means something with Basic Set (see <see cref="MapValues"/>), so that a supervised one is confirmed. Otherwise a
    /// controller refuses it, as the specification asks for.
    /// </summary>
    public virtual bool UsesBasicSet => Quirks.BasicSet != BasicSetMeaning.State;

    /// <summary>
    /// The values a received command stands for, when the device means something else than the specification says (e.g. Basic Set for motion);
    /// null for the usual ones.
    /// </summary>
    /// <param name="command">The innermost command.</param>
    public virtual IReadOnlyList<ValueUpdate>? MapValues(CommandClass command) =>
        Quirks is var quirks && ReferenceEquals(quirks, DeviceQuirks.None) ? null : QuirkMapper.Map(Node, command, quirks);

    /// <summary>Called for every command just before it is sent to the node: fixes the encoding for devices that need one.</summary>
    /// <param name="command">The command (before encapsulation); it may be changed in place.</param>
    public virtual void OnSendingCommand(CommandClass command) => Quirks.Numbers?.Apply(command);


    internal IReadOnlyList<ValueId> ReadsAtWakeUp => _readAtWakeUp;

    internal void Attach(ZWaveLink link)
    {
        _link = link;
        foreach (var feature in _features) feature.Attach(this);
        ApplyPresets();
        OnNode();
    }

    internal void ApplyPresets()
    {
        foreach (var (id, value, when) in _presets)
        {
            if (Node.GetValue(id) is null && Applies(when)) Driver.StoreValue(Node, new ValueUpdate(id, value));
        }
    }

    internal void ApplyDescriptions()
    {
        foreach (var (id, change) in _descriptions) Node.SetMetadata(id, change(Node.GetMetadata(id) ?? new ValueMetadata()));
    }

    private bool Applies(Func<DeviceTraits, bool>? when) => when is null || when(Traits);

    /// <summary>The device's own definition of a CC, or null. Asked once per class; a faulty one is logged and not used.</summary>
    internal CcDefinition? DefinitionFor(CommandClasses cc) =>
        IsAttached && CcRegistry.CanBeOverridden(cc) ? _definitions.GetOrAdd(cc, LoadDefinition) : null;

    private CcDefinition? LoadDefinition(CommandClasses cc)
    {
        try
        {
            var own = GetDefinition(cc) ?? _features.Select(f => f.GetDefinition(cc)).FirstOrDefault(d => d is not null);
            if (own is null || ReferenceEquals(own, CcRegistry.Get(cc))) return null;
            if (own.CommandClass == cc) return Guard(own);
            LogError($"returned the definition of {own.CommandClass} for {cc}", null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"could not define {cc}", ex);
        }
        return null;
    }

    private void LogError(string what, Exception? ex) =>
        Logger.Error($"Z-Wave: device \"{Device.Info.FullName}\" of node {Node.Id} {what}", ex);

    // Code of a device must not break the driver: errors are logged, and end as "invalid value" or as "nothing".
    private CcDefinition Guard(CcDefinition own)
    {
        return own with
        {
            Commands = own.Commands.ToDictionary(c => c.Key, c => (CcParser)((frame, context) =>
            {
                try { return c.Value(frame, context); }
                catch (Exception ex) when (ex is not OutOfMemoryException and not PayloadTooShortException and not ArgumentException)
                {
                    LogError($"could not read command 0x{c.Key:X2} of {own.CommandClass}", ex);
                    throw new ArgumentException(ex.Message, ex);
                }
            })),
            SetValue = own.SetValue is not { } set ? null : (id, value, options) =>
            {
                try { return set(id, value, options); }
                catch (Exception ex) when (ex is not OutOfMemoryException and not ArgumentException and not InvalidCastException
                    and not FormatException and not OverflowException)
                {
                    LogError($"could not set {id}", ex);
                    throw new ArgumentException(ex.Message, ex);
                }
            },
            PollValue = own.PollValue is not { } poll ? null : id => Try(() => poll(id), "PollValue"),
            StoreOnly = own.StoreOnly is not { } storeOnly ? null : (id, stored) => Try(() => storeOnly(id, stored), "StoreOnly"),
            CurrentValueFor = own.CurrentValueFor is not { } current ? null : id => Try(() => current(id), "CurrentValueFor"),
            MapBasicValue = own.MapBasicValue is not { } map ? null : (endpoint, value) => Try(() => map(endpoint, value).ToList(), "MapBasicValue") ?? [],
        };

        T? Try<T>(Func<T?> run, string what)
        {
            try { return run(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogError($"threw in {what} of {own.CommandClass}", ex);
                return default;
            }
        }
    }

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

/// <summary>Something a device reported, e.g. a keypad that read a tag.</summary>
/// <param name="Node">The node.</param>
/// <param name="Name">The event name, defined by the device.</param>
/// <param name="Data">Event data, or null.</param>
/// <param name="Source">The part of the device it comes from, or null.</param>
public sealed record DeviceEventArgs(ZWaveNode Node, string Name, object? Data, string? Source);

/// <summary>A value that is read at an interval, for devices that do not report it by themselves.</summary>
/// <param name="Value">The value to read.</param>
/// <param name="Seconds">Interval, at least <see cref="MinSeconds"/>.</param>
public sealed record DevicePoll(ValueId Value, int Seconds)
{
    /// <summary>The shortest interval allowed; it protects the radio.</summary>
    public const int MinSeconds = 60;
}

/// <summary>The words for a status (<see cref="IStatus"/>).</summary>
/// <param name="Name">What it is.</param>
/// <param name="Active">What it says when it is active.</param>
/// <param name="Inactive">What it says when it is not.</param>
public sealed record StatusText(string Name, string Active, string Inactive)
{
    /// <summary>For a device that nobody knows better.</summary>
    public static StatusText Standard { get; } = new("Status", "On", "Off");
}
