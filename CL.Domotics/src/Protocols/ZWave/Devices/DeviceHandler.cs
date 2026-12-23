using System.Collections.Concurrent;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Nodes;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>Manufacturer, product type and product ID of a node (Manufacturer Specific CC).</summary>
/// <param name="ManufacturerId">Manufacturer ID.</param>
/// <param name="ProductType">Product type.</param>
/// <param name="ProductId">Product ID.</param>
public readonly record struct DeviceId(ushort ManufacturerId, ushort ProductType, ushort ProductId)
{
    /// <inheritdoc/>
    public override string ToString() => $"0x{ManufacturerId:X4}:0x{ProductType:X4}:0x{ProductId:X4}";

    /// <summary>The ID of an interviewed (or cached) node, or null when Manufacturer Specific was not read.</summary>
    public static DeviceId? Of(ZWaveNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.GetValue(ManufacturerSpecificCc.ManufacturerId) is { } m
            && node.GetValue(ManufacturerSpecificCc.ProductType) is { } t
            && node.GetValue(ManufacturerSpecificCc.ProductId) is { } p
            ? new DeviceId(Convert.ToUInt16(m, System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToUInt16(t, System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToUInt16(p, System.Globalization.CultureInfo.InvariantCulture))
            : null;
    }
}

/// <summary>Which devices a <see cref="DeviceDefinition"/> applies to. A null product type or ID matches any.</summary>
/// <param name="ManufacturerId">Manufacturer ID.</param>
/// <param name="ProductType">Product type, or null for any.</param>
/// <param name="ProductId">Product ID, or null for any.</param>
public sealed record DeviceMatch(ushort ManufacturerId, ushort? ProductType = null, ushort? ProductId = null)
{
    /// <summary>Whether <paramref name="id"/> is one of these devices.</summary>
    public bool Matches(DeviceId id) =>
        id.ManufacturerId == ManufacturerId && (ProductType is null || ProductType == id.ProductType) && (ProductId is null || ProductId == id.ProductId);
}

/// <summary>
/// Device-specific behaviour for a family of products. The driver attaches a new handler (from <see cref="Create"/>) to
/// each node whose <see cref="DeviceId"/> matches one of <see cref="Devices"/>, once Manufacturer Specific is known
/// (during the interview, or when the node is restored from the cache).
/// </summary>
/// <param name="Name">Name for logs ("Wintop Mini Keypad RFID").</param>
/// <param name="Devices">The devices it applies to.</param>
/// <param name="Create">Creates the handler for one node.</param>
public sealed record DeviceDefinition(string Name, IReadOnlyList<DeviceMatch> Devices, Func<DeviceHandler> Create)
{
    /// <summary>The first firmware it is for, or null. Only for products where another firmware is another device.</summary>
    public Version? FirmwareMin { get; init; }

    /// <summary>The last firmware it is for, or null.</summary>
    public Version? FirmwareMax { get; init; }

    /// <summary>Whether it goes before others that match the same product.</summary>
    public bool IsPreferred { get; init; }

    /// <summary>Whether it is for a firmware version. Without limits it is for all; with limits, an unknown version is not enough.</summary>
    public bool MatchesFirmware(Version? firmware) =>
        (FirmwareMin is not { } min || DeviceTraits.Compare(firmware, min.Major, min.Minor, Math.Max(min.Build, 0)) >= 0)
        && (FirmwareMax is not { } max || DeviceTraits.Compare(firmware, max.Major, max.Minor, Math.Max(max.Build, 0)) <= 0);

    /// <summary>Whether the definition applies to <paramref name="id"/>.</summary>
    public bool Matches(DeviceId id) => Devices.Any(d => d.Matches(id));
}

/// <summary>
/// Where device-specific code plugs into the driver: interview tweaks, handling of non-standard reports, and extra
/// operations that only make sense for that device. Everything is optional: override what the device needs. <see cref="Device"/>
/// builds on it, with settings, functions and views: derive from that one, unless a few hooks are all you need. Get a node's handler with <see cref="ZWaveNode.Device"/> or <see cref="ZWaveNode.GetDevice{T}"/>.
/// </summary>
public abstract class DeviceHandler : IDeviceInterviewOverrides
{
    /// <inheritdoc/>
    public virtual IReadOnlyList<int>? LifelineGroups => null;

    /// <inheritdoc/>
    public virtual UserCodeAction? UserCodes => null;

    /// <inheritdoc/>
    public virtual bool IsPreset(ValueId id) => false;

    /// <inheritdoc/>
    public virtual bool UsesNodeAssociation(int group) => false;

    /// <inheritdoc/>
    public virtual bool UsesEndpointAssociation(int group) => false;

    /// <inheritdoc/>
    public virtual bool KnowsAllSettings => false;

    /// <inheritdoc/>
    public virtual bool CanRead(ValueId id) => true;

    /// <summary>How the device differs from the specification. It is asked all the time, so return the same objects every time.</summary>
    public virtual DeviceQuirks Quirks => DeviceQuirks.None;

    /// <summary>Its IDs and firmware, for what not every version of it has.</summary>
    public DeviceTraits Traits => _node is { } node ? DeviceTraits.Of(node) : default;

    /// <summary>
    /// The answer to a question that would be sent to the device, or null to ask it: for devices that answer wrongly. The driver uses
    /// the answer as if it came from the device.
    /// </summary>
    /// <param name="question">The command about to be sent.</param>
    public virtual CommandClass? AnswerFor(CommandClass question) => null;

    internal virtual void OnTraitsKnown() { }

    private readonly ConcurrentDictionary<CommandClasses, CcDefinition?> _definitions = new();
    private volatile bool _attached;
    private ZWaveDriver? _driver;
    private ZWaveNode? _node;

    /// <summary>The driver (set when the handler is attached).</summary>
    protected ZWaveDriver Driver => _driver ?? throw new InvalidOperationException("The device handler is not attached to a node.");

    /// <summary>The node (set when the handler is attached).</summary>
    public ZWaveNode Node => _node ?? throw new InvalidOperationException("The device handler is not attached to a node.");

    /// <summary>The driver's log.</summary>
    protected CodeLogic.Core.Logging.ILogger Logger => Driver.Logger;

    /// <summary>The definition it was created from.</summary>
    public DeviceDefinition Definition { get; private set; } = null!;

    internal void Attach(ZWaveDriver driver, ZWaveNode node, DeviceDefinition definition)
    {
        _driver = driver;
        _node = node;
        Definition = definition;
        OnAttached();
        _attached = true;
    }

    /// <summary>The device's own definition of a CC, or null. Asked once per class; a faulty one is logged and not used.</summary>
    internal CcDefinition? DefinitionFor(CommandClasses cc) =>
        _attached && CcRegistry.CanBeOverridden(cc) ? _definitions.GetOrAdd(cc, LoadDefinition) : null;

    private CcDefinition? LoadDefinition(CommandClasses cc)
    {
        try
        {
            var own = GetDefinition(cc);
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
        Logger.Error($"Z-Wave: device handler \"{Definition.Name}\" of node {Node.Id} {what}", ex);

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

    /// <summary>Called once the handler belongs to its node.</summary>
    protected virtual void OnAttached() { }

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
    /// Called once per class, after <see cref="OnAttached"/>. Not for security, encapsulation and protocol classes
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
    /// The values a received command stands for, when the device means something else than the specification says
    /// (e.g. Basic Set for motion); null for the generic handling. Called when <see cref="OnCommandReceived"/> did not
    /// take the command.
    /// </summary>
    /// <param name="command">The innermost command.</param>
    public virtual IReadOnlyList<ValueUpdate>? MapValues(CommandClass command) => null;

    /// <summary>Called for every command just before it is sent to the node: fixes the encoding for devices that need one.</summary>
    /// <param name="command">The command (before encapsulation); it may be changed in place.</param>
    public virtual void OnSendingCommand(CommandClass command) { }

    /// <summary>What to call the device, e.g. "Acme Blind"; null for "Node 5".</summary>
    public virtual string? DisplayName => null;

    /// <summary>
    /// Whether the device means something with Basic Set (see <see cref="MapValues"/>), so that a supervised one is confirmed. By
    /// default a controller refuses it, as the specification asks for.
    /// </summary>
    public virtual bool UsesBasicSet => false;

    /// <summary>Values to read every so often, for a device that does not report them. Only used when polling is on.</summary>
    public virtual IReadOnlyList<DevicePoll> Polls => [];

    /// <summary>
    /// Reports something of its own: raised as <see cref="ZWaveDriver.DeviceEvent"/> and, with the library, published as
    /// <c>ZWaveDeviceEvent</c>.
    /// </summary>
    /// <param name="name">The name of the event.</param>
    /// <param name="data">Its data, or null.</param>
    /// <param name="source">The part of the device it comes from, or null.</param>
    protected void RaiseEvent(string name, object? data = null, string? source = null)
    {
        if (_driver is { } driver && _node is { } node) driver.RaiseDeviceEvent(new DeviceEventArgs(node, name, data, source));
    }

    /// <summary>Whether Supervision may be used with the node. False for devices that claim it but answer it wrongly.</summary>
    public virtual bool UseSupervision => true;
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
