namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

/// <summary>How long things may take. Those of zigbee-herdsman, except that a stick must answer the first question sooner. Tests use shorter ones.</summary>
internal sealed record ZStackTimings
{
    /// <summary>For an answer while the stick may still be in its bootloader.</summary>
    public TimeSpan BootloaderPing { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>What the firmware needs to start when it leaves the bootloader.</summary>
    public TimeSpan BootloaderStart { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>For the first answer.</summary>
    public TimeSpan Ping { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>For the answer to a request.</summary>
    public TimeSpan Request { get; init; } = TimeSpan.FromSeconds(6);
    /// <summary>For the answer to a request that starts a network.</summary>
    public TimeSpan LongRequest { get; init; } = TimeSpan.FromSeconds(40);
    /// <summary>For the light of the stick: not every one has it.</summary>
    public TimeSpan Light { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>Until the stick is there again after it was started anew.</summary>
    public TimeSpan Reset { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Until a stored network runs.</summary>
    public TimeSpan Start { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Until a new network runs.</summary>
    public TimeSpan Commissioning { get; init; } = TimeSpan.FromSeconds(100);
    /// <summary>Between two looks at whether the network was stored.</summary>
    public TimeSpan StoreCheck { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>What the stick needs to store what was written.</summary>
    public TimeSpan StoreSettle { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Until a device confirms a message.</summary>
    public TimeSpan Confirm { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Until a message to a group is on its way.</summary>
    public TimeSpan GroupConfirm { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>For the answer of a device object.</summary>
    public TimeSpan ZdoAnswer { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Before something is tried again.</summary>
    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>What the network needs to find a route.</summary>
    public TimeSpan RouteSettle { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>What a message to many needs to get around.</summary>
    public TimeSpan ManySettle { get; init; } = TimeSpan.FromMilliseconds(200);
    /// <summary>How long no other route is looked for when a device announces itself again.</summary>
    public TimeSpan AnnouncePause { get; init; } = TimeSpan.FromSeconds(60);
}
