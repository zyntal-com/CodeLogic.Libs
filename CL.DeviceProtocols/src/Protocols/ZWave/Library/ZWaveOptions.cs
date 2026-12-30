using CodeLogic.Core.Configuration;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

/// <summary>What can be set for a Z-Wave network, in the part <c>zwave</c> of its configuration. The defaults are fine for most.</summary>
public sealed class ZWaveOptions
{
    /// <summary>Interview nodes that are not ready yet when the controller starts.</summary>
    [ConfigField(Label = "Interview on start", Description = "Interview new or unfinished nodes after start-up.", Group = "Behaviour", Order = 20)]
    public bool InterviewOnStart { get; set; } = true;

    /// <summary>Interview every node again after each start, not only new or unfinished ones.</summary>
    [ConfigField(Label = "Re-interview on start", Description = "Interview every node from scratch after start-up, so supported CCs, versions and capabilities are read again. Slow, and sleeping nodes wait for their wake-up. Replaces the refresh after connect.", Group = "Behaviour", Order = 23)]
    public bool ReinterviewOnStart { get; set; }

    /// <summary>Leave battery devices out of the interview and re-interview at start-up.</summary>
    [ConfigField(Label = "Skip battery devices on start", Description = "The start-up interview and re-interview leave out battery devices that sleep, so nothing waits for them to wake up. Interview them later by hand.", Group = "Behaviour", Order = 24)]
    public bool SkipSleepingOnStart { get; set; }

    /// <summary>Ping nodes that were silent this many minutes (0 turns health checks off).</summary>
    [ConfigField(Label = "Health check minutes", Description = "Ping a node that can be reached when nothing was heard from it for this long, so a dead node is noticed. 0 turns it off. Dead nodes are pinged again with back-off.", Group = "Behaviour", Order = 27)]
    public int HealthMinutes { get; set; } = 60;

    /// <summary>Read battery (after 7 days), meter, sensor and notification values (after 6 hours) that were not reported for that long.</summary>
    [ConfigField(Label = "Refresh stale values", Description = "Read battery, meter, sensor and notification values again when a node has not reported them for days or hours. Battery devices are read when they wake up.", Group = "Behaviour", Order = 28)]
    public bool RefreshStaleValues { get; set; } = true;

    /// <summary>Tell the controller at every connect which node information to show to other nodes.</summary>
    [ConfigField(Label = "Advertise node information", Description = "Set the controller's node information (what other nodes see) at every connect. The stick uses it after its next restart.", Group = "Behaviour", Order = 29)]
    public bool AdvertiseNodeInformation { get; set; } = true;

    /// <summary>Read values at the intervals devices ask for (<c>ZWavePart.Polls</c>), for devices that do not report them.</summary>
    [ConfigField(Label = "Polling", Description = "Read the values that devices ask to poll at their interval. Values that were updated within the interval are skipped, and battery devices are never polled.", Group = "Behaviour", Order = 25)]
    public bool Polling { get; set; }

    /// <summary>The most values read per minute by polling.</summary>
    [ConfigField(Label = "Polls per minute", Description = "The most values polling reads per minute, to protect the radio.", Group = "Behaviour", Order = 26)]
    public int PollsPerMinute { get; set; } = 6;

    /// <summary>Add the stored status and code of the user to notification events that name one, e.g. an unlock at the keypad.</summary>
    [ConfigField(Label = "User codes in notifications", Description = "Notification events that name a user (e.g. an unlock at the keypad) also carry the user's status and code. Codes are secrets: leave this off unless an application needs them.", Group = "Behaviour", Order = 34)]
    public bool LookupUserIdInNotificationEvents { get; set; }

    /// <summary>Read the values of the nodes again after every connect, so cached or stale values are confirmed.</summary>
    [ConfigField(Label = "Refresh on connect", Description = "Read the changing values of every node after start-up and after the stick was reconnected. Sleeping nodes are read when they wake up.", Group = "Behaviour", Order = 22)]
    public bool RefreshOnConnect { get; set; } = true;

    /// <summary>Keep the interview results in the data directory so restarts do not re-interview the network.</summary>
    [ConfigField(Label = "Network cache", Description = "Store interview results between restarts.", Group = "Behaviour", Order = 21)]
    public bool UseCache { get; set; } = true;

    /// <summary>How long to wait for a node's report, in milliseconds (zwave-js <c>timeouts.report</c>).</summary>
    [ConfigField(Label = "Report timeout (ms)", Group = "Timeouts", Order = 30)]
    public int ReportTimeoutMs { get; set; } = 1000;

    /// <summary>Attempts when a node does not acknowledge (zwave-js <c>attempts.sendData</c>).</summary>
    [ConfigField(Label = "Send attempts", Group = "Timeouts", Order = 31)]
    public int SendAttempts { get; set; } = 3;

    /// <summary>
    /// What to do with a 700/800-series stick that is in its bootloader: <c>recover</c> starts its firmware and fails when
    /// that is not possible, <c>allow</c> then connects in bootloader mode so a firmware can be flashed
    /// (<see cref="ZWaveNetwork.UpdateControllerFirmwareAsync(string, byte[], IProgress{CL.DeviceProtocols.Protocols.ZWave.Driver.ControllerFirmwareUpdateProgress}?, CancellationToken)"/>),
    /// <c>stay</c> never leaves the bootloader on its own (zwave-js <c>bootloaderMode</c>).
    /// </summary>
    [ConfigField(Label = "Bootloader mode", Description = "When the stick is in its bootloader: 'recover' starts its firmware, 'allow' does the same but also connects when there is no working firmware so one can be flashed, 'stay' stays in the bootloader.", Group = "Behaviour", Order = 35)]
    public Serial.Modes.BootloaderMode BootloaderMode { get; set; } = Serial.Modes.BootloaderMode.Recover;

    /// <summary>
    /// Write every serial frame and node command, decoded, to <c>zwave-serial-&lt;name&gt;.log</c> in the library's
    /// logs folder (10 MB per file, 5 rolled files). For diagnosing devices; the log holds user codes and tags in
    /// clear text.
    /// </summary>
    [ConfigField(Label = "Serial log file", Group = "Diagnostics", Order = 40)]
    public bool SerialLog { get; set; }

    internal IEnumerable<ConfigFieldError> Check(string path)
    {
        if (ReportTimeoutMs is < 100 or > 60_000) yield return new($"{path}.reportTimeoutMs", "The report timeout must be between 100 and 60000 ms.");
        if (SendAttempts is < 1 or > 5) yield return new($"{path}.sendAttempts", "Send attempts must be between 1 and 5.");
    }
}
