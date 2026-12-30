using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>
/// The connection between a <see cref="Device"/> and its network: a protocol implements it once, and every device class works with
/// it. Applications use <see cref="Device"/>.
/// </summary>
public abstract class DeviceLink
{
    /// <summary>The network it is in.</summary>
    public abstract Network Network { get; }

    /// <summary>Its number or address in the network.</summary>
    public abstract string Address { get; }

    /// <summary>The device.</summary>
    public Device Device { get => field ?? throw new InvalidOperationException("There is no device yet."); private set; }

    /// <summary>What the user called it, and where it is.</summary>
    public DeviceNames Names { get; internal set; } = DeviceNames.None;

    /// <summary>The firmware version, or null when it is not known.</summary>
    public virtual Version? Firmware => null;

    /// <summary>Whether it was read completely.</summary>
    public abstract bool IsReady { get; }

    /// <summary>How far reading it is.</summary>
    public virtual DeviceReading Reading => new(IsReady ? ReadingState.Read : ReadingState.NotRead, IsReady ? 1 : 0);

    /// <summary>What feeds it, as the protocol knows it, or null when that is not known.</summary>
    public virtual PowerSource? Power => null;

    /// <summary>Whether it answers.</summary>
    public abstract bool IsOnline { get; }

    /// <summary>Whether it is asleep most of the time.</summary>
    public virtual bool IsSleeping => false;

    /// <summary>Whether a command gets there now, without waiting for the device to wake up.</summary>
    public virtual bool IsAwake => !IsSleeping;

    /// <summary>When it was last heard, or null.</summary>
    public virtual DateTimeOffset? LastSeen => null;

    /// <summary>What it can do, by what it told about itself.</summary>
    public abstract IEnumerable<IDeviceCapability> Capabilities { get; }

    /// <summary>Whether the device itself does something else than its endpoints, so that both are shown.</summary>
    public virtual bool KeepsRoot => false;

    /// <summary>Functions that the protocol part of the product adds.</summary>
    public virtual IEnumerable<DeviceFunction> Functions => [];

    /// <summary>What it is, for a device that is in no catalogue.</summary>
    public virtual DeviceInfo DescribeUnknown() => new() { Name = $"Device {Address}" };

    /// <summary>Whether this version of the device has a setting at an address.</summary>
    public abstract bool Has(SettingAddress address);

    /// <summary>The value of a setting as it was last reported or set, or null.</summary>
    public abstract object? Read(SettingAddress address);

    /// <summary>Sets a setting. A sleeping device gets it when it wakes up.</summary>
    /// <param name="setting">The setting.</param>
    /// <param name="address">Its address.</param>
    /// <param name="value">A checked value.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public abstract Task<Result> WriteAsync(DeviceSetting setting, SettingAddress address, object value, CancellationToken cancellationToken);

    /// <summary>Reads a setting from the device; <see cref="Read"/> has it afterwards.</summary>
    public abstract Task<Result> RefreshAsync(SettingAddress address, CancellationToken cancellationToken);

    /// <summary>Settings that the device told about and that its class does not have.</summary>
    /// <param name="known">Those of its class.</param>
    public virtual IEnumerable<DeviceSetting> Discover(IReadOnlyList<DeviceSetting> known) => [];

    /// <summary>Waits until the device can be reached. Returns at once when it does not sleep.</summary>
    public virtual Task<Result> WaitUntilAwakeAsync(CancellationToken cancellationToken) => Task.FromResult(Result.Success());

    /// <summary>Asks the device whether it is there.</summary>
    public abstract Task<Result> PingAsync(CancellationToken cancellationToken);

    /// <summary>Makes a device belong to this link.</summary>
    /// <param name="device">A new device, from a catalogue or an <see cref="UnknownDevice"/>.</param>
    protected void Attach(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        Device = device;
        device.Attach(this);
    }
}

/// <summary>What the user called a device, and where it is.</summary>
public sealed record DeviceNames
{
    /// <summary>Nothing.</summary>
    public static DeviceNames None { get; } = new();

    /// <summary>The name of the device, or null.</summary>
    public string? Name { get; init; }

    /// <summary>The number of the object of the home it is in, or null.</summary>
    public int? ObjectId { get; init; }

    /// <summary>Names of its endpoints.</summary>
    public IReadOnlyDictionary<byte, string> Endpoints { get; init; } = new Dictionary<byte, string>();
}
