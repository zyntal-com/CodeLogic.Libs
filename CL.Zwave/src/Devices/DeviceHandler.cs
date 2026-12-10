using CL.Zwave.Cc;
using CL.Zwave.Cc.Management;
using CL.Zwave.Core;
using CL.Zwave.Driver;
using CL.Zwave.Nodes;

namespace CL.Zwave.Devices;

/// <summary>Manufacturer, product type and product ID of a node (Manufacturer Specific CC).</summary>
/// <param name="ManufacturerId">Manufacturer ID.</param>
/// <param name="ProductType">Product type.</param>
/// <param name="ProductId">Product ID.</param>
public readonly record struct DeviceId(ushort ManufacturerId, ushort ProductType, ushort ProductId)
{
    /// <inheritdoc/>
    public override string ToString() => $"0x{ManufacturerId:X4}:0x{ProductType:X4}:0x{ProductId:X4}";

    /// <summary>The ID of an interviewed (or cached) node, or null when Manufacturer Specific was not read.</summary>
    public static DeviceId? Of(ZwaveNode node)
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
/// device needs. Get a node's handler with <see cref="ZwaveNode.Device"/> or <see cref="ZwaveNode.GetDevice{T}"/>.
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

    private ZwaveDriver? _driver;
    private ZwaveNode? _node;

    /// <summary>The driver (set when the handler is attached).</summary>
    protected ZwaveDriver Driver => _driver ?? throw new InvalidOperationException("The device handler is not attached to a node.");

    /// <summary>The node (set when the handler is attached).</summary>
    public ZwaveNode Node => _node ?? throw new InvalidOperationException("The device handler is not attached to a node.");

    /// <summary>The definition it was created from.</summary>
    public DeviceDefinition Definition { get; private set; } = null!;

    internal void Attach(ZwaveDriver driver, ZwaveNode node, DeviceDefinition definition)
    {
        _driver = driver;
        _node = node;
        Definition = definition;
        OnAttached();
    }

    /// <summary>Called once the handler belongs to its node.</summary>
    protected virtual void OnAttached() { }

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
}
