namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>
/// Timeouts and attempts for the bootloader, the end device command line and telling them from the Serial API. The
/// defaults are the values zwave-js hard-codes (<c>Driver.ts</c>).
/// </summary>
public sealed record BootloaderTimeouts
{
    /// <summary>Start-up: how long a command line may take to answer the NAK that is sent first.</summary>
    public TimeSpan DetectNak { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Start-up: how long to wait for a bootloader menu or a command line prompt after that.</summary>
    public TimeSpan Detect { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Output without its end marker is used as it is after this long.</summary>
    public TimeSpan PartialOutput { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Wait for the menu after the controller was told to enter the bootloader.</summary>
    public TimeSpan Enter { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Wait for "begin upload".</summary>
    public TimeSpan BeginUpload { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Wait for the bootloader to ask for the first block.</summary>
    public TimeSpan ReadyForData { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Wait for the answer to a block. The bootloader itself sends a NAK after waiting 3 s for a complete block.</summary>
    public TimeSpan Block { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Wait for the reason, and then for the menu, after the bootloader aborted an upload.</summary>
    public TimeSpan AbortReason { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Wait for "upload complete" and the menu after the last block.</summary>
    public TimeSpan Complete { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Wait for the menu after cancelling an upload. Longer than the 3 s the bootloader gives an incomplete block: a CAN
    /// sent during that time becomes part of the block and must be sent again.
    /// </summary>
    public TimeSpan Cancel { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>Wait for the application to report after it was started from the bootloader.</summary>
    public TimeSpan RunApplication { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Wait before a failed upload is started again.</summary>
    public TimeSpan RetryUpload { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Wait between attempts to open a port that disappeared while the module restarted.</summary>
    public TimeSpan ReopenPort { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Waits between polls of an application that does not report its start.</summary>
    public IReadOnlyList<TimeSpan> PollDelays { get; init; } =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15)];

    /// <summary>Wait for the answer to a command line command.</summary>
    public TimeSpan CliAnswer { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Wait before the command line is asked for its commands.</summary>
    public TimeSpan CliReady { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Wait before asking again when the command line did not answer.</summary>
    public TimeSpan CliRetry { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How often one block is sent.</summary>
    public int BlockAttempts { get; init; } = 3;

    /// <summary>How often a cancel is sent.</summary>
    public int CancelAttempts { get; init; } = 3;

    /// <summary>How often opening a port that disappeared is tried.</summary>
    public int ReopenAttempts { get; init; } = 10;
}
