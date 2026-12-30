using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>Something that a product measures or tells, in a place of its own.</summary>
/// <param name="State">The name of the state, the same for every device (<see cref="StateNames"/>).</param>
/// <param name="Label">Its name for people.</param>
/// <param name="Source">Where it is.</param>
public sealed record ZigbeeReading(string State, string Label, ZigbeeAddress Source)
{
    /// <summary>Unit, or null.</summary>
    public string? Unit { get; init; }

    /// <summary>What the number is divided by.</summary>
    public double Divisor { get; init; } = 1;

    /// <summary>What is added after that.</summary>
    public double Offset { get; init; }

    /// <summary>How many bits the number has when it has a sign that its type does not know of; 0 for none.</summary>
    public int SignedBits { get; init; }

    /// <summary>The names of its values, when there are only some.</summary>
    public IReadOnlyDictionary<long, string> Options { get; init; } = new Dictionary<long, string>();

    /// <summary>The endpoint that it is shown at; 0 for the device itself.</summary>
    public byte Endpoint { get; init; }

    internal double? Convert(double? raw)
    {
        if (raw is not { } n) return null;
        if (SignedBits > 0 && n >= 1L << SignedBits - 1) n -= 1L << SignedBits;
        return Divisor == 1 ? n + Offset : Math.Round(n / Divisor + Offset, 6);
    }
}

/// <summary>Something that a product detects or not, in a place of its own.</summary>
/// <param name="State">The name of the state, the same for every device (<see cref="StateNames"/>).</param>
/// <param name="Label">Its name for people.</param>
/// <param name="Source">Where it is.</param>
/// <param name="Active">The number that means yes.</param>
public sealed record ZigbeeDetection(string State, string Label, ZigbeeAddress Source, long Active = 1)
{
    /// <summary>Whether every other number than <see cref="Active"/> means yes.</summary>
    public bool IsInverted { get; init; }

    /// <summary>The endpoint that it is shown at; 0 for the device itself.</summary>
    public byte Endpoint { get; init; }
}

/// <summary>Something that a product switches, in a place of its own.</summary>
/// <param name="Source">Where it is.</param>
/// <param name="On">The number for on.</param>
/// <param name="Off">The number for off.</param>
/// <param name="Endpoint">The endpoint that it is shown at; 0 for the device itself.</param>
public sealed record ZigbeeSwitch(ZigbeeAddress Source, long On = 1, long Off = 0, byte Endpoint = 0);

/// <summary>Something that a product dims, in a place of its own.</summary>
/// <param name="Switch">What turns it on and off.</param>
/// <param name="Level">Where the brightness is.</param>
/// <param name="Max">The number for the full brightness.</param>
public sealed record ZigbeeDimmer(ZigbeeSwitch Switch, ZigbeeAddress Level, long Max = 1000);

/// <summary>A cover of a product, in places of its own.</summary>
/// <param name="Position">Where its position is set, or null when it has none.</param>
public sealed record ZigbeeCover(ZigbeeAddress? Position)
{
    /// <summary>Where the position is reported, when that is another place.</summary>
    public ZigbeeAddress? Reported { get; init; }

    /// <summary>What it is told to open, close and stop with, or null.</summary>
    public ZigbeeAddress? Command { get; init; }

    /// <summary>The number that opens it.</summary>
    public long Open { get; init; }

    /// <summary>The number that closes it.</summary>
    public long Close { get; init; } = 2;

    /// <summary>The number that stops it, or null when it cannot stop.</summary>
    public long? Stop { get; init; } = 1;

    /// <summary>Whether 100 is closed for the device.</summary>
    public bool IsInverted { get; init; }

    /// <summary>The endpoint that it is shown at; 0 for the device itself.</summary>
    public byte Endpoint { get; init; }
}

/// <summary>A thermostat of a product, in places of its own.</summary>
/// <param name="Target">Where the temperature is set.</param>
/// <param name="TargetDivisor">What its number is divided by.</param>
public sealed record ZigbeeThermostat(ZigbeeAddress Target, double TargetDivisor = 10)
{
    /// <summary>Where the measured temperature is, or null.</summary>
    public ZigbeeReading? Measured { get; init; }

    /// <summary>Lowest temperature, or null.</summary>
    public double? Min { get; init; }

    /// <summary>Highest temperature, or null.</summary>
    public double? Max { get; init; }

    /// <summary>Where the mode is, or null when it has only one.</summary>
    public ZigbeeAddress? Mode { get; init; }

    /// <summary>The names of the modes.</summary>
    public IReadOnlyDictionary<long, string> Modes { get; init; } = new Dictionary<long, string>();

    /// <summary>What turns it on and off, or null.</summary>
    public ZigbeeSwitch? Switch { get; init; }
}

/// <summary>A lock of a product, in a place of its own.</summary>
/// <param name="Source">Where it is.</param>
/// <param name="Locked">The number for locked.</param>
/// <param name="Unlocked">The number for not locked.</param>
public sealed record ZigbeeLock(ZigbeeAddress Source, long Locked = 1, long Unlocked = 0);

/// <summary>A battery of a product, in places of its own.</summary>
/// <param name="Level">Where the level is, or null.</param>
/// <param name="Low">Where it says that it is empty, or null.</param>
public sealed record ZigbeeBattery(ZigbeeReading? Level, ZigbeeDetection? Low = null)
{
    /// <summary>How the level follows from the number, when that is a voltage in millivolts.</summary>
    public BatteryCurve? Curve { get; init; }
}

/// <summary>Something that is written once, when the device was added, so that it works the way this library expects it.</summary>
/// <param name="Source">Where.</param>
/// <param name="Value">What.</param>
public sealed record ZigbeeSetup(ZigbeeAttribute Source, object Value);

/// <summary>An attribute that says which button was used, and how.</summary>
/// <param name="Source">The attribute, on any endpoint: the endpoint is the number of the button. Or another place.</param>
/// <param name="Actions">What the numbers mean.</param>
/// <param name="Button">The number of the button, or 0 for the endpoint.</param>
public sealed record ZigbeeButtonSource(ZigbeeAddress Source, IReadOnlyDictionary<long, (ButtonAction Action, int Presses)> Actions, int Button = 0);

/// <summary>What a product does differently from the specification.</summary>
public sealed record ZigbeeQuirks
{
    /// <summary>Nothing.</summary>
    public static ZigbeeQuirks None { get; } = new();

    /// <summary>Clusters that it names, but whose values say nothing.</summary>
    public IReadOnlyList<ushort> IgnoredClusters { get; init; } = [];

    /// <summary>Endpoints that it names, but that do nothing.</summary>
    public IReadOnlyList<byte> IgnoredEndpoints { get; init; } = [];

    /// <summary>Whether it is a lamp or a dimmer: true or false, or null to find out from what it says.</summary>
    public bool? IsDimmer { get; init; }

    /// <summary>Whether 100 in the position of its cover is open, and not closed.</summary>
    public bool IsCoverInverted { get; init; }

    /// <summary>Whether a full battery is 100, and not 200.</summary>
    public bool IsBatteryWhole { get; init; }

    /// <summary>How the level of the battery follows from its voltage, for those that do not tell the level.</summary>
    public BatteryCurve? Battery { get; init; }

    /// <summary>What its alarm sensor is for, a name of a state (<see cref="StateNames"/>), when it says it wrongly or not at all.</summary>
    public string? Zone { get; init; }

    /// <summary>The names of the modes of its thermostat, when it has others than it says.</summary>
    public IReadOnlyDictionary<long, string>? ThermostatModes { get; init; }

    /// <summary>Whether it does not answer to commands, so that nobody waits for that.</summary>
    public bool NoAnswers { get; init; }
}

/// <summary>How the level of a battery follows from its voltage.</summary>
/// <param name="Empty">The voltage in millivolts when it is empty.</param>
/// <param name="Full">The voltage in millivolts when it is full.</param>
public sealed record BatteryCurve(int Empty, int Full)
{
    /// <summary>A button cell of 3 V, whose voltage stays high for a long time and then falls fast.</summary>
    public static BatteryCurve ButtonCell { get; } = new(2100, 3000) { Points = [(2100, 0), (2440, 6), (2740, 18), (2900, 42), (3000, 100)] };

    /// <summary>A lithium cell of 3 V in devices that go on working with little voltage.</summary>
    public static BatteryCurve LowVoltageCell { get; } = new(1575, 2740) { Points = [(1575, 0), (1700, 17), (1850, 35), (2000, 50), (2200, 67), (2450, 84), (2740, 100)] };

    /// <summary>Points between which the level goes in a straight line, or empty for one line from empty to full.</summary>
    public IReadOnlyList<(int Millivolts, int Percent)> Points { get; init; } = [];

    /// <summary>The level at a voltage.</summary>
    public int LevelAt(int millivolts)
    {
        IReadOnlyList<(int, int)> points = Points.Count > 0 ? Points : [(Empty, 0), (Full, 100)];
        var (lowV, lowP) = points[0];
        if (millivolts <= lowV) return lowP;
        foreach (var (v, p) in points.Skip(1))
        {
            if (millivolts <= v) return (int)Math.Round(lowP + (double)(p - lowP) * (millivolts - lowV) / (v - lowV));
            (lowV, lowP) = (v, p);
        }
        return lowP;
    }
}

/// <summary>When an attribute of a product is reported.</summary>
/// <param name="Source">The attribute.</param>
/// <param name="MinSeconds">At least so long between two reports.</param>
/// <param name="MaxSeconds">At most so long without one.</param>
/// <param name="Change">How big a change must be; only for amounts.</param>
public sealed record ZigbeeReport(ZigbeeAttribute Source, ushort MinSeconds, ushort MaxSeconds, double Change = 0);

/// <summary>
/// What only Zigbee needs to know about a product: values in places of its own, clusters of its manufacturer, and what it does differently from the specification.
/// Everything that follows the specification works without it. A device class has a class derived from this one in <see cref="Device.Protocols"/> when it
/// needs one, and describes itself in its constructor.
/// </summary>
public class ZigbeePart : ProtocolPart
{
    private readonly List<ZclCluster> _clusters = [];
    private readonly List<object> _parts = [];
    private readonly List<ZigbeeReport> _reports = [];
    private ZigbeeLink? _link;

    /// <inheritdoc/>
    public sealed override string Protocol => ProtocolNames.Zigbee;

    /// <summary>What it does differently from the specification. It is asked all the time, so return the same object every time.</summary>
    public virtual ZigbeeQuirks Quirks { get; init; } = ZigbeeQuirks.None;

    private ZigbeeLink Link => _link ?? throw new InvalidOperationException("The device does not belong to a network yet.");

    /// <summary>The device in the network.</summary>
    protected ZigbeeNode Node => Link.Node;

    /// <summary>The driver.</summary>
    protected ZigbeeDriver Driver => Link.Driver;

    internal void Attach(ZigbeeLink link)
    {
        _link = link;
        link.Node.Part = this;
    }

    internal IReadOnlyList<ZclCluster> Clusters => _clusters;
    internal IReadOnlyList<ZigbeeReport> Reports => _reports;
    internal IEnumerable<T> Parts<T>() => _parts.OfType<T>();

    /// <summary>Adds a cluster of the manufacturer, or something to a cluster of the standard.</summary>
    protected void Add(ZclCluster cluster) => _clusters.Add(cluster);

    /// <summary>Adds something it measures.</summary>
    protected void Add(ZigbeeReading reading) => _parts.Add(reading);

    /// <summary>Adds something it detects.</summary>
    protected void Add(ZigbeeDetection detection) => _parts.Add(detection);

    /// <summary>Adds something it switches.</summary>
    protected void Add(ZigbeeSwitch part) => _parts.Add(part);

    /// <summary>Adds something it dims.</summary>
    protected void Add(ZigbeeDimmer part) => _parts.Add(part);

    /// <summary>Adds a cover.</summary>
    protected void Add(ZigbeeCover part) => _parts.Add(part);

    /// <summary>Adds a thermostat.</summary>
    protected void Add(ZigbeeThermostat part) => _parts.Add(part);

    /// <summary>Adds a lock.</summary>
    protected void Add(ZigbeeLock part) => _parts.Add(part);

    /// <summary>Adds a battery.</summary>
    protected void Add(ZigbeeBattery part) => _parts.Add(part);

    /// <summary>Adds where it tells which button was used.</summary>
    protected void Add(ZigbeeButtonSource part) => _parts.Add(part);

    /// <summary>Lets the device report an attribute by itself.</summary>
    protected void Add(ZigbeeReport report) => _reports.Add(report);

    /// <summary>Writes something once, when the device was added.</summary>
    protected void Add(ZigbeeSetup setup) => _parts.Add(setup);

    /// <summary>Called when it was set up after it joined, for what else has to be done, e.g. a value that switches it to the usual way of working.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    protected internal virtual Task ConfigureAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called for every command that the device sends.</summary>
    /// <param name="command">The command.</param>
    /// <returns>Whether it was handled, so that nobody else needs to look at it.</returns>
    protected internal virtual bool OnCommand(ZigbeeCommand command) => false;
}
