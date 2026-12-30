using System.Globalization;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters;

/// <summary>What a stick is, and which network it holds. Reading it changes nothing.</summary>
/// <param name="Address">Its address.</param>
/// <param name="Firmware">Its firmware for people, e.g. "EmberZNet 8.0.2" or "Z-Stack 3.x, 20240710".</param>
/// <param name="Network">The network that is stored in it, or null when it is empty.</param>
public sealed record AdapterInfo(IeeeAddress Address, string Firmware, StoredNetwork? Network)
{
    /// <summary>What the chip or board calls itself, or null.</summary>
    public string? Board { get; init; }
}

/// <summary>The network that is stored in a stick, without its keys.</summary>
/// <param name="PanId">The short number of the network.</param>
/// <param name="ExtendedPanId">The long number of the network.</param>
/// <param name="Channel">The channel, 11 to 26.</param>
/// <param name="UpdateId">Goes up with every change of the channel.</param>
public sealed record StoredNetwork(ushort PanId, IeeeAddress ExtendedPanId, int Channel, byte UpdateId = 0)
{
    /// <inheritdoc/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"network 0x{PanId:X4} ({ExtendedPanId}) on channel {Channel}");
}

/// <summary>To whom a message goes.</summary>
public enum Delivery
{
    /// <summary>To one device. The stick tells whether it arrived.</summary>
    Device,
    /// <summary>To a group.</summary>
    Group,
    /// <summary>To all, or all of a kind (<see cref="ZigbeeIds.Everyone"/> and others).</summary>
    Broadcast,
}

/// <summary>A message to send.</summary>
/// <param name="Delivery">To whom.</param>
/// <param name="Destination">The short address of the device, the number of the group, or the broadcast address.</param>
/// <param name="ClusterId">The cluster.</param>
/// <param name="Data">The bytes: a whole ZCL frame.</param>
public sealed record ApsRequest(Delivery Delivery, ushort Destination, ushort ClusterId, byte[] Data)
{
    /// <summary>The address of the device, when it is known. Some sticks need it to find a new route.</summary>
    public IeeeAddress Address { get; init; } = IeeeAddress.Unknown;

    /// <summary>The profile.</summary>
    public ushort ProfileId { get; init; } = ZigbeeIds.HomeAutomationProfile;

    /// <summary>The endpoint of the coordinator that it comes from.</summary>
    public byte SourceEndpoint { get; init; } = ZigbeeIds.HomeAutomationEndpoint;

    /// <summary>The endpoint that it is for.</summary>
    public byte DestinationEndpoint { get; init; } = 0xFF;
}

/// <summary>A message that came in.</summary>
/// <param name="Source">The short address of the sender.</param>
/// <param name="ClusterId">The cluster.</param>
/// <param name="Data">The bytes: a whole ZCL frame.</param>
public sealed record ApsMessage(ushort Source, ushort ClusterId, byte[] Data)
{
    /// <summary>The profile.</summary>
    public ushort ProfileId { get; init; } = ZigbeeIds.HomeAutomationProfile;

    /// <summary>The endpoint of the sender.</summary>
    public byte SourceEndpoint { get; init; }

    /// <summary>The endpoint of the coordinator that it is for.</summary>
    public byte DestinationEndpoint { get; init; }

    /// <summary>The group it was sent to, or null.</summary>
    public ushort? GroupId { get; init; }

    /// <summary>Whether it was sent to everyone.</summary>
    public bool WasBroadcast { get; init; }

    /// <summary>How well it was heard, 0 to 255.</summary>
    public byte LinkQuality { get; init; }

    /// <summary>The strength of the signal in dBm, or null when the stick does not tell.</summary>
    public int? Signal { get; init; }
}

/// <summary>A request to the device object of a device, or an answer of one (ZDO).</summary>
/// <param name="Node">The short address of the other side.</param>
/// <param name="ClusterId">What it is; an answer has the number of its request with 0x8000 added.</param>
/// <param name="Data">The bytes after the sequence number, which is the matter of the adapter.</param>
public sealed record ZdoMessage(ushort Node, ushort ClusterId, byte[] Data)
{
    /// <summary>The address of the device, when it is known.</summary>
    public IeeeAddress Address { get; init; } = IeeeAddress.Unknown;
}

/// <summary>
/// A Zigbee stick. Each family of chips speaks another language over its serial port; a class derived from this one knows it, and the driver above works with all of
/// them. It only does what a radio does: who is who, and what a message means, is not its matter.
/// </summary>
/// <remarks>
/// The order of calls: <see cref="OpenAsync"/>, then <see cref="ResumeAsync"/> or <see cref="FormAsync"/>, then everything else. Events are raised one after the other
/// and in the order in which things came in; whoever handles them must not wait in the handler. Failures are results, never exceptions.
/// </remarks>
/// <param name="transport">The connection, not open yet. The adapter owns it.</param>
/// <param name="log">The log. Keys never go in it.</param>
public abstract class ZigbeeAdapter(IByteTransport transport, ILogger log) : IAsyncDisposable
{
    /// <summary>The connection.</summary>
    protected IByteTransport Transport { get; } = transport ?? throw new ArgumentNullException(nameof(transport));

    /// <summary>The log.</summary>
    protected ILogger Log { get; } = log ?? NullLogger.Instance;

    /// <summary>Which family it is, one of <see cref="AdapterKinds"/>.</summary>
    public abstract string Kind { get; }

    /// <summary>How many messages it can have on their way at once.</summary>
    public abstract int MaxConcurrent { get; }

    /// <summary>Whether it is open and was not lost.</summary>
    public abstract bool IsRunning { get; }

    /// <summary>
    /// The number of the manufacturer that the coordinator says it is from while a device joins, or null for its own. The driver sets it: some devices only stay with a
    /// coordinator of their own maker. Not every stick can change it.
    /// </summary>
    public Func<IeeeAddress, ushort?>? ManufacturerCodeFor { get; set; }

    /// <summary>A message came in.</summary>
    public event Action<ApsMessage>? MessageReceived;

    /// <summary>A request to, or an answer of, a device object came in.</summary>
    public event Action<ZdoMessage>? ZdoReceived;

    /// <summary>A device joined, or came back with another short address.</summary>
    public event Action<IeeeAddress, ushort>? DeviceJoined;

    /// <summary>A device left. The short address can be <see cref="ZigbeeIds.Everyone"/> when it is not known.</summary>
    public event Action<IeeeAddress, ushort>? DeviceLeft;

    /// <summary>The stick is gone, or started again by itself. It must be opened again. Raised once.</summary>
    public event Action<string>? Lost;

    /// <summary>
    /// Opens the connection, starts the firmware anew if it has to be, and asks what the stick is and which network it holds. Nothing that is stored in it is changed.
    /// The network is not running yet.
    /// </summary>
    public abstract Task<Result<AdapterInfo>> OpenAsync(CancellationToken cancellationToken);

    /// <summary>Starts the network that is stored in the stick.</summary>
    public abstract Task<Result> ResumeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Makes the stick the coordinator of a network, and starts it: a new one, or one from another stick. Whatever network it held before is gone.
    /// </summary>
    /// <param name="network">The network. A new one has the frame counter 0 and no devices.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public abstract Task<Result> FormAsync(CoordinatorBackup network, CancellationToken cancellationToken);

    /// <summary>Reads everything that is needed to continue the network with another stick. Works after <see cref="OpenAsync"/> already, when it holds one.</summary>
    /// <param name="devices">The devices that are known: some sticks can only be asked for the key of one that is named.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    public abstract Task<Result<CoordinatorBackup>> BackupAsync(IReadOnlyCollection<IeeeAddress> devices, CancellationToken cancellationToken);

    /// <summary>Lets devices join at the coordinator itself, and gives them the network key. The routers are told by the driver.</summary>
    /// <param name="seconds">How long, up to 254; 0 ends it.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public abstract Task<Result> PermitJoinAsync(byte seconds, CancellationToken cancellationToken);

    /// <summary>Sets the key that a device joins with, from its install code (<see cref="ZigbeeCrypto.InstallCodeKey"/>).</summary>
    /// <param name="device">The device.</param>
    /// <param name="key">The key, 16 bytes.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public abstract Task<Result> AddJoinKeyAsync(IeeeAddress device, byte[] key, CancellationToken cancellationToken);

    /// <summary>
    /// Sends a message. For one to a device the result tells whether it arrived: a device that does not confirm is an error with the code
    /// <see cref="DeviceProtocolsErrors.Unreachable"/>. An answer comes in as <see cref="MessageReceived"/>.
    /// </summary>
    public abstract Task<Result> SendAsync(ApsRequest request, CancellationToken cancellationToken);

    /// <summary>Sends a request to the device object of a device, or to all with a broadcast address. The answer comes in as <see cref="ZdoReceived"/>.</summary>
    public abstract Task<Result> SendZdoAsync(ZdoMessage request, CancellationToken cancellationToken);

    /// <summary>Sets the strength of the radio.</summary>
    /// <param name="dBm">The strength in dBm.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public abstract Task<Result> SetTransmitPowerAsync(sbyte dBm, CancellationToken cancellationToken);

    /// <inheritdoc/>
    public abstract ValueTask DisposeAsync();

    /// <summary>Raises <see cref="MessageReceived"/>.</summary>
    protected void OnMessage(ApsMessage message) => Raise(() => MessageReceived?.Invoke(message));

    /// <summary>Raises <see cref="ZdoReceived"/>.</summary>
    protected void OnZdo(ZdoMessage message) => Raise(() => ZdoReceived?.Invoke(message));

    /// <summary>Raises <see cref="DeviceJoined"/>.</summary>
    protected void OnJoined(IeeeAddress device, ushort node) => Raise(() => DeviceJoined?.Invoke(device, node));

    /// <summary>Raises <see cref="DeviceLeft"/>.</summary>
    protected void OnLeft(IeeeAddress device, ushort node) => Raise(() => DeviceLeft?.Invoke(device, node));

    /// <summary>Raises <see cref="Lost"/>.</summary>
    protected void OnLost(string reason) => Raise(() => Lost?.Invoke(reason));

    // The loop that reads the port runs in here, and must go on whatever a handler does.
    private void Raise(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error($"Zigbee: handling what {Transport.Name} told failed", ex); }
    }
}

/// <summary>The families of sticks.</summary>
public static class AdapterKinds
{
    /// <summary>Chips of Silicon Labs with the firmware EmberZNet, version 13 of its protocol or later.</summary>
    public const string Ember = "ember";
    /// <summary>Chips of Texas Instruments with the firmware Z-Stack.</summary>
    public const string ZStack = "zstack";
}
