namespace CL.DeviceProtocols;

/// <summary>A part of a device class: its info, settings, functions, setup or guides.</summary>
public abstract class DeviceSection
{
    private Device? _device;

    /// <summary>The device it belongs to.</summary>
    /// <exception cref="InvalidOperationException">It does not belong to a device yet, e.g. in its constructor.</exception>
    public Device Device => _device ?? throw new InvalidOperationException($"{GetType().Name} does not belong to a device yet.");

    /// <summary>Whether it belongs to a device already.</summary>
    protected internal bool IsAttached => _device is not null;

    /// <summary>Called once it belongs to its device.</summary>
    protected virtual void OnAttached() { }

    internal void Attach(Device device)
    {
        if (ReferenceEquals(_device, device)) return;
        _device = device;
        OnAttached();
    }
}

/// <summary>
/// What a device is: who makes it, what it is called, where to read more, and where all this comes from. A device class has a class
/// derived from this one and sets the properties in its constructor. A property that depends on the version of the device is
/// overridden instead.
/// </summary>
public class DeviceInfo : DeviceSection
{
    /// <summary>A unique ID, e.g. <c>danfoss/lc-13</c>; null for a device that is not known.</summary>
    public virtual string? Id { get; init; }

    /// <summary>Who makes it, or null when that is not known.</summary>
    public virtual Vendor? Vendor { get; init; }

    /// <summary>The name of the manufacturer, or null when it is not known.</summary>
    public string? Manufacturer => Vendor?.Name;

    /// <summary>The product name.</summary>
    public virtual string Name { get; init; } = "Device";

    /// <summary>A short description.</summary>
    public virtual string? Description { get; init; }

    /// <summary>An icon name for applications, e.g. "radiator".</summary>
    public virtual string? Icon { get; init; }

    /// <summary>What kind of device it is, one of <see cref="DeviceCategory"/>, or null.</summary>
    public virtual string? Category { get; init; }

    /// <summary>Other names it is sold under.</summary>
    public virtual IReadOnlyList<string> AlsoSoldAs { get; init; } = [];

    /// <summary>Where to read more.</summary>
    public virtual DeviceLinks Links { get; init; } = DeviceLinks.None;

    /// <summary>Good to know: what it does differently.</summary>
    public virtual IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>How to add, remove, reset and wake it by hand.</summary>
    public virtual DeviceInstructions Instructions { get; init; } = DeviceInstructions.None;

    /// <summary>What it runs on, or null when that is not known.</summary>
    public virtual PowerSource? Power { get; init; }

    /// <summary>Names of its endpoints, e.g. of the outlets of a power strip.</summary>
    public virtual IReadOnlyDictionary<int, string> Endpoints { get; init; } = new Dictionary<int, string>();

    /// <summary>Endpoints that belong to the same part of the device.</summary>
    public virtual IReadOnlyList<DevicePart> Parts { get; init; } = [];

    /// <summary>Names of its buttons.</summary>
    public virtual IReadOnlyList<DeviceButton> Buttons { get; init; } = [];

    /// <summary>Where the data of the class comes from, or null.</summary>
    public virtual DeviceSource? Source { get; init; }

    /// <summary>Who wrote the class, or null.</summary>
    public virtual string? Creator { get; init; }

    /// <summary>How well the class is known to work.</summary>
    public virtual DeviceClassStatus Status { get; init; }

    /// <summary>Manufacturer and name.</summary>
    public string FullName => Manufacturer is null ? Name : $"{Manufacturer} {Name}";
}

/// <summary>Who makes a device.</summary>
/// <param name="Name">The name.</param>
public sealed record Vendor(string Name)
{
    /// <summary>The address of its website, or null.</summary>
    public string? Homepage { get; init; }

    /// <summary>Where to get help, or null.</summary>
    public string? Support { get; init; }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>Where to read more about a device.</summary>
public sealed record DeviceLinks
{
    /// <summary>No links.</summary>
    public static DeviceLinks None { get; } = new();

    /// <summary>The page of the product at its manufacturer, or null.</summary>
    public string? ProductPage { get; init; }

    /// <summary>The manual, or null.</summary>
    public string? Manual { get; init; }
}

/// <summary>What to do with a device by hand, as its manufacturer says it.</summary>
public sealed record DeviceInstructions
{
    /// <summary>No instructions.</summary>
    public static DeviceInstructions None { get; } = new();

    /// <summary>How to add it to a network.</summary>
    public string? Add { get; init; }

    /// <summary>How to remove it from a network.</summary>
    public string? Remove { get; init; }

    /// <summary>How to set it back to its factory settings.</summary>
    public string? Reset { get; init; }

    /// <summary>How to wake it.</summary>
    public string? WakeUp { get; init; }
}

/// <summary>Where the data of a device class comes from.</summary>
/// <param name="Name">The source, e.g. "zwave-js device database".</param>
public sealed record DeviceSource(string Name)
{
    /// <summary>Its version, or null.</summary>
    public string? Version { get; init; }

    /// <summary>The file or page in it, or null.</summary>
    public string? File { get; init; }

    /// <summary>Its address, or null.</summary>
    public string? Url { get; init; }

    /// <summary>Its license, or null.</summary>
    public string? License { get; init; }

    /// <inheritdoc/>
    public override string ToString() => string.Join(", ", new[] { Version is null ? Name : $"{Name} {Version}", File, License }.Where(s => s is not null));
}

/// <summary>How well a device class is known to work.</summary>
public enum DeviceClassStatus
{
    /// <summary>Not known, e.g. for a device without a class.</summary>
    Unknown,
    /// <summary>Written by a tool from a database, not tested with the device.</summary>
    Generated,
    /// <summary>Written by hand, not tested with the device.</summary>
    Written,
    /// <summary>Tested with a real device.</summary>
    Tested,
}

/// <summary>What a device runs on.</summary>
public enum PowerSource
{
    /// <summary>The mains.</summary>
    Mains,
    /// <summary>A battery.</summary>
    Battery,
    /// <summary>The mains or a battery.</summary>
    Either,
}

/// <summary>The kinds of devices, for <see cref="DeviceInfo.Category"/>.</summary>
public static class DeviceCategory
{
    /// <summary>Lamps, dimmers and light switches.</summary>
    public const string Lighting = "lighting";
    /// <summary>Thermostats and valves.</summary>
    public const string Climate = "climate";
    /// <summary>Sensors.</summary>
    public const string Sensors = "sensors";
    /// <summary>Locks, keypads, sirens and alarms.</summary>
    public const string Security = "security";
    /// <summary>Plugs and meters.</summary>
    public const string Energy = "energy";
    /// <summary>Blinds, curtains and garage doors.</summary>
    public const string Covers = "covers";
    /// <summary>Remotes and buttons.</summary>
    public const string Remotes = "remotes";
    /// <summary>Everything else.</summary>
    public const string Other = "other";
}

/// <summary>A part of a device with several endpoints, e.g. a clamp of an energy meter.</summary>
/// <param name="Label">Its name.</param>
/// <param name="Endpoints">Its endpoints.</param>
/// <param name="IsMain">Whether it stands for the device as a whole.</param>
public sealed record DevicePart(string Label, IReadOnlyList<int> Endpoints, bool IsMain = false);
