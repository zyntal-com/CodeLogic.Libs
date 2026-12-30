namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

/// <summary>How long to wait for what. The defaults are those of zigbee-herdsman; tests use shorter ones.</summary>
internal sealed record EmberTimings
{
    /// <summary>For the firmware to start again, in each of <see cref="ResetAttempts"/>.</summary>
    public TimeSpan Reset { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>How often it is asked to start again.</summary>
    public int ResetAttempts { get; init; } = 5;
    /// <summary>For the first frame to be confirmed; later it follows from how long that takes.</summary>
    public TimeSpan Ack { get; init; } = TimeSpan.FromMilliseconds(800);
    /// <summary>The shortest time for that.</summary>
    public TimeSpan AckMin { get; init; } = TimeSpan.FromMilliseconds(400);
    /// <summary>The longest time for that.</summary>
    public TimeSpan AckMax { get; init; } = TimeSpan.FromMilliseconds(2400);
    /// <summary>For the answer to a command. After that the stick is lost.</summary>
    public TimeSpan Answer { get; init; } = TimeSpan.FromMilliseconds(6 * 2400);
    /// <summary>For the network to go up or down.</summary>
    public TimeSpan Network { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>After the network was left.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(200);
    /// <summary>For the stick to tell whether a message arrived.</summary>
    public TimeSpan Delivery { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Before a message is sent again when the stick was busy, and between two broadcasts.</summary>
    public TimeSpan Busy { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>Before a message is sent again when the network was down.</summary>
    public TimeSpan NetworkDown { get; init; } = TimeSpan.FromMilliseconds(1500);
}
