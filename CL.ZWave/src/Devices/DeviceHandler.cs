using System.Collections.Concurrent;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Management;
using CL.ZWave.Core;
using CL.ZWave.Driver;
using CL.ZWave.Nodes;

namespace CL.ZWave.Devices;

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
    /// <summary>Whether the definition applies to <paramref name="id"/>.</summary>
    public bool Matches(DeviceId id) => Devices.Any(d => d.Matches(id));
}

/// <summary>
/// Base class for device-specific code: interview tweaks, handling of non-standard reports, and extra operations that
/// only make sense for that device (device files cover most needs: see <see cref="DeviceFileHandler"/>). Everything is optional: override what the
/// device needs. Get a node's handler with <see cref="ZWaveNode.Device"/> or <see cref="ZWaveNode.GetDevice{T}"/>.
/// </summary>
/// <remarks>
/// zwave-js keeps such knowledge as data (device configuration files with compat flags). Here it is code, so a device
/// can also get its own workflow, like learning RFID tags into keypad slots.
/// </remarks>
public abstract class DeviceHandler : IDeviceInterviewOverrides
{
    /// <inheritdoc/>
    public virtual IReadOnlyList<int>? LifelineGroups => null;

    /// <inheritdoc/>
    public virtual UserCodeAction? UserCodes => null;

    /// <inheritdoc/>
    public virtual bool IsPreset(ValueId id) => false;

    private readonly ConcurrentDictionary<CommandClasses, CcDefinition?> _definitions = new();
    private volatile bool _attached;
    private ZWaveDriver? _driver;
    private ZWaveNode? _node;

    /// <summary>The driver (set when the handler is attached).</summary>
    protected ZWaveDriver Driver => _driver ?? throw new InvalidOperationException("The device handler is not attached to a node.");

    /// <summary>The node (set when the handler is attached).</summary>
    public ZWaveNode Node => _node ?? throw new InvalidOperationException("The device handler is not attached to a node.");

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
            Log($"returned the definition of {own.CommandClass} for {cc}", null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log($"could not define {cc}", ex);
        }
        return null;
    }

    private void Log(string what, Exception? ex) =>
        Driver.Logger.Error($"Z-Wave: device handler \"{Definition.Name}\" of node {Node.Id} {what}", ex);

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
                    Log($"could not read command 0x{c.Key:X2} of {own.CommandClass}", ex);
                    throw new ArgumentException(ex.Message, ex);
                }
            })),
            SetValue = own.SetValue is not { } set ? null : (id, value, options) =>
            {
                try { return set(id, value, options); }
                catch (Exception ex) when (ex is not OutOfMemoryException and not ArgumentException and not InvalidCastException
                    and not FormatException and not OverflowException)
                {
                    Log($"could not set {id}", ex);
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
                Log($"threw in {what} of {own.CommandClass}", ex);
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

    /// <summary>Whether Supervision may be used with the node. False for devices that claim it but answer it wrongly.</summary>
    public virtual bool UseSupervision => true;
}
