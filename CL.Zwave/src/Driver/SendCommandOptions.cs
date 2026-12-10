using CL.Zwave.Core;

namespace CL.Zwave.Driver;

/// <summary>Options for <see cref="ZwaveDriver.SendCommandAsync"/>.</summary>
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
}

/// <summary>Driver settings.</summary>
public sealed record ZwaveDriverOptions
{
    /// <summary>Network keys per class (S2 classes and <see cref="SecurityClass.S0Legacy"/>).</summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> NetworkKeys { get; init; } = new Dictionary<SecurityClass, byte[]>();

    /// <summary>Long Range network keys (S2 Authenticated and Access Control).</summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> LongRangeNetworkKeys { get; init; } = new Dictionary<SecurityClass, byte[]>();

    /// <summary>Report timeout after delivery (zwave-js <c>timeouts.report</c>).</summary>
    public TimeSpan ReportTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Nonce report timeout (zwave-js <c>timeouts.nonce</c>).</summary>
    public TimeSpan NonceTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long an S0 nonce we handed out stays valid.</summary>
    public TimeSpan S0NonceLifetime { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Attempts when a node does not ACK (zwave-js <c>attempts.sendData</c>).</summary>
    public int MaxSendAttempts { get; init; } = 3;

    /// <summary>Wait between Transport Service segments before asking for a missing one.</summary>
    public TimeSpan TransportServiceSegmentTimeout { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>How long a sleeping node must be idle after waking before it is sent back to sleep.</summary>
    public TimeSpan SleepAfterIdle { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Extra time a Working Supervision report may take beyond its announced duration.</summary>
    public TimeSpan SupervisionGrace { get; init; } = TimeSpan.FromSeconds(5);
}
