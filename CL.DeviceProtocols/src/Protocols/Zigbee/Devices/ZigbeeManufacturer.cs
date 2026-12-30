using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>
/// What a manufacturer does in a way of its own on all of its devices, also on those that no class knows. This library knows no manufacturer: it only asks at the right
/// moments. The package CodeLogic.DeviceProtocols.Catalog brings some along, and an application can add its own to <see cref="ZigbeeSupport.Manufacturers"/>.
/// </summary>
/// <remarks>
/// Everything that is not overridden does nothing. What is special about one product belongs in its <see cref="ZigbeePart"/>. The methods that return at once are called
/// while a message is handled, so they must not wait for anything.
/// </remarks>
public abstract class ZigbeeManufacturer
{
    /// <summary>
    /// Whether a device is one of its own. It is asked again when more is known: while a device joins there is only its address, then the number of its manufacturer, and
    /// then its names.
    /// </summary>
    /// <param name="node">The device.</param>
    public abstract bool Includes(ZigbeeNode node);

    /// <summary>Its own clusters, and what it adds to those of the standard.</summary>
    public virtual IReadOnlyList<ZclCluster> Clusters => [];

    // ── While a device joins ────────────────────────────────────────────────

    /// <summary>The number of the manufacturer that the coordinator must have for a device to stay, or null for the usual one.</summary>
    /// <param name="device">The device that joins.</param>
    public virtual ushort? CoordinatorCodeFor(IeeeAddress device) => null;

    /// <summary>Called when it is known what kind of device it is, before its endpoints are read, e.g. to wait, or to read its names while it is still awake.</summary>
    /// <param name="driver">The driver.</param>
    /// <param name="node">The device.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public virtual Task BeforeReadingAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Called when a device could not be read completely. Devices that never answer to everything, and work all the same, are given what is known about them here.
    /// </summary>
    /// <param name="node">The device.</param>
    /// <returns>What it is, to go on with that; null when reading has to be tried again.</returns>
    public virtual ZigbeeProduct? Accept(ZigbeeNode node) => null;

    /// <summary>Called when a device is set up, before the usual reports.</summary>
    /// <param name="driver">The driver.</param>
    /// <param name="node">The device.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public virtual Task<Result> ConfigureAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken) => Task.FromResult(Result.Success());

    /// <summary>Asks a device how it is, in addition to the usual way.</summary>
    /// <param name="driver">The driver.</param>
    /// <param name="node">The device.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public virtual Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken) => Task.FromResult(Result.Success());

    /// <summary>Whether a device must be asked how it is each time it tells that it is there, even one that sleeps.</summary>
    /// <param name="node">The device.</param>
    public virtual bool RefreshesWhenAnnounced(ZigbeeNode node) => false;

    // ── When something comes in ─────────────────────────────────────────────

    /// <summary>The device that really sent a message, when others pass it on with their own address; null for the one that is named.</summary>
    /// <param name="node">The device that is named.</param>
    /// <param name="message">The message.</param>
    public virtual ushort? SenderOf(ZigbeeNode node, ApsMessage message) => null;

    /// <summary>Reads the value of an attribute that has another form than its type says.</summary>
    /// <param name="cluster">The cluster.</param>
    /// <param name="id">The attribute.</param>
    /// <param name="type">Its type.</param>
    /// <param name="reader">Where from; it stands at the value.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether it was read; false leaves the reader where it was, and reads it the usual way.</returns>
    public virtual bool ReadAttribute(ushort cluster, ushort id, ZclType type, ZigbeeReader reader, out object? value)
    {
        value = null;
        return false;
    }

    /// <summary>The single values in an attribute that holds several of them. They are stored like attributes of their own.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="cluster">The cluster.</param>
    /// <param name="attribute">The attribute as it was read.</param>
    public virtual IEnumerable<(ValueKey Key, object? Value)> Unpack(byte endpoint, ushort cluster, AttributeRecord attribute) => [];

    /// <summary>What to answer when a device asks the coordinator for an attribute that only its manufacturer knows; null for the usual answer.</summary>
    /// <param name="node">The device.</param>
    /// <param name="cluster">The cluster.</param>
    /// <param name="id">The attribute.</param>
    public virtual AttributeRecord? AnswerRead(ZigbeeNode node, ushort cluster, ushort id) => null;

    /// <summary>Called for every command of a device, e.g. to note values (<see cref="ZigbeeDriver.Note"/>) or to answer (<see cref="ZigbeeDriver.AnswerAsync(ZigbeeCommand, byte, byte[], bool)"/>).</summary>
    /// <param name="driver">The driver.</param>
    /// <param name="command">The command.</param>
    public virtual void OnCommand(ZigbeeDriver driver, ZigbeeCommand command) { }

    // ── Buttons ─────────────────────────────────────────────────────────────

    /// <summary>The buttons of a device.</summary>
    /// <param name="node">The device.</param>
    /// <param name="usual">Those that follow from what it says about itself, to give back when they are right.</param>
    public virtual IReadOnlyList<DeviceButton> ButtonsOf(ZigbeeNode node, IReadOnlyList<DeviceButton> usual) => usual;

    /// <summary>What was done with which button, when a command says it in a way of its own; null for the usual way.</summary>
    /// <param name="command">The command.</param>
    public virtual (int Button, ButtonAction Action, int Presses)? ButtonOf(ZigbeeCommand command) => null;
}
