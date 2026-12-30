namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

/// <summary>Timeouts and attempt counts of the Serial API exchange. Defaults are zwave-js's (<c>Driver.ts</c> defaultOptions).</summary>
public sealed record ZWaveTimeouts
{
    /// <summary>Wait for the ACK of a frame. INS12350 requires at least 1600 ms.</summary>
    public TimeSpan Ack { get; init; } = TimeSpan.FromMilliseconds(1600);

    /// <summary>Wait for a response.</summary>
    public TimeSpan Response { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Wait for a callback (all commands; SendData included).</summary>
    public TimeSpan SendDataCallback { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>After this long without a SendData callback, the host sends SendDataAbort and keeps waiting.</summary>
    public TimeSpan SendDataAbort { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long a node gets to answer a Get with its Report.</summary>
    public TimeSpan Report { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a generated S0 nonce stays valid.</summary>
    public TimeSpan Nonce { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Wait before retrying when the controller reports a jammed radio.</summary>
    public TimeSpan RetryJammed { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Wait for <c>SerialApiStarted</c> after a soft reset before polling the controller.</summary>
    public TimeSpan SerialApiStarted { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Timeouts and attempts for the bootloader and for detecting it.</summary>
    public Modes.BootloaderTimeouts Bootloader { get; init; } = new();

    /// <summary>Attempts per frame on ACK timeout and on CAN.</summary>
    public int ControllerAttempts { get; init; } = 3;

    /// <summary>Attempts of SendData when the node does not ACK.</summary>
    public int SendDataAttempts { get; init; } = 3;

    /// <summary>Attempts of SendData while the controller reports a jammed radio.</summary>
    public int SendDataJammedAttempts { get; init; } = 5;
}
