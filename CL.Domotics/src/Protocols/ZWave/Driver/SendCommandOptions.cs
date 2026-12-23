using CL.Domotics.Protocols.ZWave.Core;

namespace CL.Domotics.Protocols.ZWave.Driver;

/// <summary>Options for <see cref="ZWaveDriver.SendCommandAsync"/>.</summary>
public sealed record SendCommandOptions
{
    /// <summary>Default options.</summary>
    public static SendCommandOptions Default { get; } = new();

    /// <summary>Queue priority.</summary>
    public MessagePriority Priority { get; init; } = MessagePriority.Normal;

    /// <summary>
    /// Security class to use. Null: decided from the node (its highest class if the CC is secure there). Set
    /// <see cref="SecurityClass.None"/> to force an unencrypted frame.
    /// </summary>
    public SecurityClass? SecurityClass { get; init; }

    /// <summary>Wrap a Set in Supervision when the node supports it, and wait for the final status.</summary>
    public bool UseSupervision { get; init; }

    /// <summary>Add CRC-16 encapsulation (unencrypted frames only).</summary>
    public bool UseCrc16 { get; init; }

    /// <summary>How long to wait for the report after the frame was delivered. Null: driver default.</summary>
    public TimeSpan? ReportTimeout { get; init; }

    /// <summary>Attempts when the node does not ACK. Null: driver default.</summary>
    public int? MaxSendAttempts { get; init; }

    /// <summary>Transmit options.</summary>
    public TransmitOptions TransmitOptions { get; init; } = TransmitOptions.Default;

    /// <summary>Send to a sleeping node without waiting for its wake-up (replies, No More Information).</summary>
    public bool SendEvenIfAsleep { get; init; }

    /// <summary>Do not wait for a report even if the command expects one.</summary>
    public bool NoReport { get; init; }

    /// <summary>
    /// Encrypts S0 with this key instead of the network key: the all-zero temporary key while S0 bootstrapping sends
    /// the network key.
    /// </summary>
    public byte[]? S0NetworkKeyOverride { get; init; }

    /// <summary>
    /// Do not wait whether the node could decrypt an S2 frame without a report (zwave-js <c>s2VerifyDelivery</c>), where the
    /// timing matters.
    /// </summary>
    internal bool SkipS2Verification { get; init; }

    /// <summary>Encrypts with S2 under the S0 key: how a joining node proves in an S2 key exchange that it got the S0 key.</summary>
    internal bool S0KeyWithS2 { get; init; }

    /// <summary>The S2 multicast group this singlecast follows up on.</summary>
    internal byte? MulticastGroupId { get; init; }
}

/// <summary>Driver settings.</summary>
public sealed record ZWaveDriverOptions
{
    /// <summary>Network keys per class (S2 classes and <see cref="SecurityClass.S0Legacy"/>).</summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> NetworkKeys { get; init; } = new Dictionary<SecurityClass, byte[]>();

    /// <summary>Long Range network keys (S2 Authenticated and Access Control).</summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> LongRangeNetworkKeys { get; init; } = new Dictionary<SecurityClass, byte[]>();

    /// <summary>The name of the controller, for devices (<see cref="Devices.Device.Controller"/>) and events.</summary>
    public string Name { get; init; } = "Default";

    /// <summary>The objects of the home, for <see cref="Devices.Device.Object"/>.</summary>
    public Home.HomeObjects Objects { get; init; } = new();

    /// <summary>Report timeout after delivery (zwave-js <c>timeouts.report</c>).</summary>
    public TimeSpan ReportTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Nonce report timeout (zwave-js <c>timeouts.nonce</c>).</summary>
    public TimeSpan NonceTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long an S0 nonce we handed out stays valid.</summary>
    public TimeSpan S0NonceLifetime { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Attempts when a node does not ACK (zwave-js <c>attempts.sendData</c>).</summary>
    public int MaxSendAttempts { get; init; } = 3;

    /// <summary>What to do with a controller that is in its bootloader (zwave-js <c>bootloaderMode</c>).</summary>
    public Serial.Modes.BootloaderMode BootloaderMode { get; init; } = Serial.Modes.BootloaderMode.Recover;

    /// <summary>
    /// How often the firmware of a 700/800-series controller is uploaded when the transfer fails, 1 to 5 (zwave-js
    /// <c>attempts.firmwareUpdateOTW</c>).
    /// </summary>
    public int ControllerFirmwareUpdateAttempts { get; init; } = 3;

    /// <summary>Wait between Transport Service segments before asking for a missing one.</summary>
    public TimeSpan TransportServiceSegmentTimeout { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>How long a sleeping node must be idle after waking before it is sent back to sleep.</summary>
    public TimeSpan SleepAfterIdle { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long an interview waits for a sleeping node when its wake-up interval is not known.</summary>
    public TimeSpan WakeUpWaitFallback { get; init; } = TimeSpan.FromHours(24);

    /// <summary>An interview waits this many wake-up intervals for a sleeping node before it marks the node dead.</summary>
    public int WakeUpWaitIntervals { get; init; } = 2;

    /// <summary>Wait before a value is read back after it was set and nobody confirmed it (zwave-js <c>timeouts.refreshValue</c>).</summary>
    public TimeSpan VerifyDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The same for values that change at once, and after the end of a transition of known length (zwave-js
    /// <c>timeouts.refreshValueAfterTransition</c>).
    /// </summary>
    public TimeSpan VerifyDelayFast { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Read values that should have been reported long ago (battery, meters, sensors) when a sleeping node wakes up. For the
    /// other nodes see <see cref="ZWaveDriver.RunStaleRefreshAsync"/>.
    /// </summary>
    public bool RefreshStaleValues { get; init; } = true;

    /// <summary>
    /// Add the stored status and code of the user to notification events that name one, e.g. "keypad unlock operation" (zwave-js
    /// <c>preferences.lookupUserIdInNotificationEvents</c>). Off by default: the events then carry <b>user codes</b>, which must
    /// not be logged or shown.
    /// </summary>
    public bool LookupUserIdInNotificationEvents { get; init; }

    /// <summary>Extra time a Working Supervision report may take beyond its announced duration.</summary>
    public TimeSpan SupervisionGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Timeout of each S2 key exchange step (TA1–TA5).</summary>
    public TimeSpan KexTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the user has to grant classes and to enter the PIN (TAI1, TAI2).</summary>
    public TimeSpan KexUserTimeout { get; init; } = TimeSpan.FromSeconds(240);

    /// <summary>
    /// How long to wait for the key exchange after joining another network (TB1). Without security, joining takes this long.
    /// </summary>
    public TimeSpan JoinBootstrapTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The private key (32 bytes) behind the DSK of this controller, which another controller needs to include it with S2
    /// Authenticated. Null: a new one every time.
    /// </summary>
    public byte[]? LearnModePrivateKey { get; init; }

    /// <summary>Timeout of each S0 bootstrapping step.</summary>
    public TimeSpan S0BootstrapTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Default callbacks for S2 inclusion when <see cref="Controller.InclusionOptions.UserCallbacks"/> is not set.</summary>
    public Controller.InclusionUserCallbacks? InclusionUserCallbacks { get; init; }

    /// <summary>The application's own device handlers. The first match wins, before <see cref="CatalogDevices"/>.</summary>
    public IReadOnlyList<Devices.DeviceDefinition> Devices { get; init; } = [];

    /// <summary>Device handlers of a collection, such as the package CodeLogic.Domotics.Devices. None by default.</summary>
    public IReadOnlyList<Devices.DeviceDefinition> CatalogDevices { get; init; } = [];

    /// <summary>The handler for devices that nothing else matches (see <see cref="ZWaveDriver.GetDevice(Nodes.ZWaveNode)"/>), or null for none.</summary>
    public Devices.DeviceDefinition? DefaultDevice { get; init; } = CL.Domotics.Protocols.ZWave.Devices.GenericDevice.CatalogEntry;
}
