using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>
/// Something a device can do, the same for every device that can. Get one with <see cref="Device.As{T}"/>, or all of them from
/// <see cref="Device.Capabilities"/>. They work for devices that no class knows as well; a device class may implement a contract
/// itself when its device needs something special.
/// </summary>
public interface IDeviceCapability
{
    /// <summary>The endpoint, e.g. the outlet of a power strip; 0 for the device itself.</summary>
    byte Endpoint { get; }

    /// <summary>When its state was last reported or set, or null when that is not known.</summary>
    DateTimeOffset? UpdatedAt => null;
}

/// <summary>Can be on and off.</summary>
public interface ISwitch : IDeviceCapability
{
    /// <summary>Whether it is on, or null when it is not known.</summary>
    bool? IsOn { get; }

    /// <summary>Switches it on.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> TurnOnAsync(CancellationToken cancellationToken = default);

    /// <summary>Switches it off.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> TurnOffAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Keeps a yes or no for itself and shows it, e.g. whether an alarm is armed. Nothing is switched by it, so it is no <see cref="ISwitch"/>: "turn everything off"
/// leaves it alone, and it is not counted as something that is on.
/// </summary>
public interface IStatus : IDeviceCapability
{
    /// <summary>What it is, e.g. "Alarm".</summary>
    string Name { get; }

    /// <summary>What it says when it is active, e.g. "Armed".</summary>
    string ActiveText { get; }

    /// <summary>What it says when it is not, e.g. "Disarmed".</summary>
    string InactiveText { get; }

    /// <summary>Whether it is active, or null when it is not known.</summary>
    bool? IsActive { get; }

    /// <summary>Changes what the device shows. One that sleeps gets it at its next wake-up.</summary>
    /// <param name="active">Whether it is active.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> SetAsync(bool active, CancellationToken cancellationToken = default);
}

/// <summary>Can be dimmed. Switching it on gives the brightness it had before.</summary>
public interface IDimmer : ISwitch
{
    /// <summary>The brightness from 0 to 100, or null when it is not known.</summary>
    int? Level { get; }

    /// <summary>Sets the brightness.</summary>
    /// <param name="level">0 to 100.</param>
    /// <param name="duration">How long the change takes, or null for the setting of the device.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> SetLevelAsync(int level, TimeSpan? duration = null, CancellationToken cancellationToken = default);
}

/// <summary>A light with colours.</summary>
public interface IColorLight : IDeviceCapability
{
    /// <summary>The colour as six hexadecimal digits (rrggbb), or null when it is not known.</summary>
    string? Color { get; }

    /// <summary>Sets the colour.</summary>
    /// <param name="color">Six hexadecimal digits (rrggbb), with or without #.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> SetColorAsync(string color, CancellationToken cancellationToken = default);
}

/// <summary>A light whose white can be warmer or colder.</summary>
public interface IWhiteLight : IDeviceCapability
{
    /// <summary>The colour temperature in kelvin, e.g. 2700 for warm white, or null when it is not known or the light shows a colour.</summary>
    int? ColorTemperature { get; }

    /// <summary>The warmest white it can do, in kelvin, or null when it is not known.</summary>
    int? Warmest { get; }

    /// <summary>The coldest white it can do, in kelvin, or null when it is not known.</summary>
    int? Coldest { get; }

    /// <summary>Sets the colour temperature.</summary>
    /// <param name="kelvin">In kelvin: lower is warmer.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> SetColorTemperatureAsync(int kelvin, CancellationToken cancellationToken = default);
}

/// <summary>A blind, a curtain or a garage door.</summary>
public interface ICover : IDeviceCapability
{
    /// <summary>How far it is open, from 0 (closed) to 100 (open), or null when it is not known.</summary>
    int? Position { get; }

    /// <summary>Opens it.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>Closes it.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> CloseAsync(CancellationToken cancellationToken = default);

    /// <summary>Stops it where it is. Fails for a cover that cannot stop.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> StopAsync(CancellationToken cancellationToken = default);

    /// <summary>Moves it. Fails for a cover that can only be open or closed.</summary>
    /// <param name="position">0 (closed) to 100 (open).</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default);
}

/// <summary>Heats or cools to a temperature.</summary>
public interface IThermostat : IDeviceCapability
{
    /// <summary>The temperature it measures, or null when it has none.</summary>
    double? Temperature { get; }

    /// <summary>The temperature it is set to (in its current mode), or null when it is not known.</summary>
    double? TargetTemperature { get; }

    /// <summary>Unit of <see cref="TargetTemperature"/>, e.g. "°C".</summary>
    string? Unit { get; }

    /// <summary>Lowest temperature that can be set, or null when it is not known.</summary>
    double? Min { get; }

    /// <summary>Highest temperature that can be set, or null when it is not known.</summary>
    double? Max { get; }

    /// <summary>The modes it has, by number; empty when it has only one.</summary>
    IReadOnlyDictionary<long, string> Modes { get; }

    /// <summary>The number of the current mode, or null when it is not known.</summary>
    long? Mode { get; }

    /// <summary>Sets the temperature. A device that sleeps gets it at its next wake-up.</summary>
    /// <param name="temperature">In <see cref="Unit"/>.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> SetTemperatureAsync(double temperature, CancellationToken cancellationToken = default);

    /// <summary>Sets the mode.</summary>
    /// <param name="mode">One of <see cref="Modes"/>.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> SetModeAsync(long mode, CancellationToken cancellationToken = default);
}

/// <summary>A lock.</summary>
public interface ILock : IDeviceCapability
{
    /// <summary>Whether it is locked, or null when it is not known.</summary>
    bool? IsLocked { get; }

    /// <summary>Locks it.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> LockAsync(CancellationToken cancellationToken = default);

    /// <summary>Unlocks it.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> UnlockAsync(CancellationToken cancellationToken = default);
}

/// <summary>Something that was measured.</summary>
/// <param name="State">The name of the state, the same for every device (<see cref="StateNames"/>).</param>
/// <param name="Name">What it is, e.g. "Air temperature".</param>
/// <param name="Value">The number, or null when it is not known yet.</param>
/// <param name="Unit">Unit.</param>
/// <param name="UpdatedAt">When it was last reported, or null when that is not known.</param>
public sealed record Reading(string State, string Name, double? Value, string? Unit, DateTimeOffset? UpdatedAt = null)
{
    /// <summary>The names of its values, when there are only some, e.g. what a machine is doing; else empty.</summary>
    public IReadOnlyDictionary<long, string> Options { get; init; } = new Dictionary<long, string>();
}

/// <summary>Measures things such as temperature, humidity or light.</summary>
public interface ISensor : IDeviceCapability
{
    /// <summary>What it measures.</summary>
    IReadOnlyList<Reading> Readings { get; }
}

/// <summary>Measures consumption.</summary>
public interface IMeter : IDeviceCapability
{
    /// <summary>What it measures.</summary>
    IReadOnlyList<Reading> Readings { get; }

    /// <summary>Power in watts, or null.</summary>
    double? Power { get; }

    /// <summary>Energy in kWh, or null.</summary>
    double? Energy { get; }

    /// <summary>Starts counting from zero. Fails for a meter that cannot.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> ResetAsync(CancellationToken cancellationToken = default);
}

/// <summary>Something that is detected or not.</summary>
/// <param name="State">The name of the state, the same for every device (<see cref="StateNames"/>).</param>
/// <param name="Name">What it is, e.g. "Motion" or "Door state".</param>
/// <param name="IsActive">Whether it is detected; for a door, whether it is open. Null when it is not known.</param>
/// <param name="Text">The state in words, or null.</param>
/// <param name="UpdatedAt">When it was last reported, or null when that is not known.</param>
public sealed record Detection(string State, string Name, bool? IsActive, string? Text = null, DateTimeOffset? UpdatedAt = null);

/// <summary>Detects things such as motion, an open door, water or smoke.</summary>
public interface IDetector : IDeviceCapability
{
    /// <summary>What it detects.</summary>
    IReadOnlyList<Detection> Detections { get; }
}

/// <summary>Runs on a battery.</summary>
public interface IBattery : IDeviceCapability
{
    /// <summary>What is left, from 0 to 100, or null when it is not known.</summary>
    int? Level { get; }

    /// <summary>Whether it must be replaced or charged, or null when it is not known.</summary>
    bool? IsLow { get; }
}

/// <summary>A siren or a doorbell.</summary>
public interface ISiren : IDeviceCapability
{
    /// <summary>The names of its tones, by number.</summary>
    IReadOnlyDictionary<long, string> Tones { get; }

    /// <summary>Whether it is playing, or null when it is not known.</summary>
    bool? IsPlaying { get; }

    /// <summary>Plays a tone.</summary>
    /// <param name="tone">One of <see cref="Tones"/>, or null for its default one.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> PlayAsync(int? tone = null, CancellationToken cancellationToken = default);

    /// <summary>Stops the tone.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>A button of a remote or a wall switch.</summary>
/// <param name="Number">Its number: the one in its events.</param>
/// <param name="Label">Its name.</param>
/// <param name="Description">What it is for, or null.</param>
public sealed record DeviceButton(int Number, string Label, string? Description = null);

/// <summary>
/// Has buttons that applications can react to. Pressing one is a <see cref="ButtonEvent"/>. The keys of a keypad that need a tag or a code, e.g. Away and Home, are
/// buttons too; the event then has the slot of the tag or code.
/// </summary>
public interface IButtons : IDeviceCapability
{
    /// <summary>The buttons.</summary>
    IReadOnlyList<DeviceButton> Buttons { get; }

    /// <summary>Whether they only do something together with a tag or a code, as on a keypad.</summary>
    bool NeedsCode => false;
}

/// <summary>One slot for a tag or a code.</summary>
/// <param name="Number">Its number.</param>
/// <param name="IsUsed">Whether something is stored, or null when that is not known.</param>
/// <param name="Text">What is stored, as text, or null.</param>
public sealed record CodeSlot(int Number, bool? IsUsed, string? Text);

/// <summary>A tag or code that was shown to a device. <see cref="Text"/> is a secret: whoever has it can copy the tag.</summary>
/// <param name="At">When.</param>
/// <param name="Slot">The slot that holds it, or null when the device does not know it.</param>
/// <param name="Text">The tag or code as text, for <see cref="ICodeSlots.StoreAsync"/>, or null when only the slot is known.</param>
public sealed record CodeUse(DateTimeOffset At, int? Slot, string? Text)
{
    /// <summary>The key it was used with, e.g. Away, or null when the device does not tell.</summary>
    public string? Button { get; init; }

    /// <summary>The digits, when it was typed and is no tag; else null.</summary>
    public string? Typed { get; init; }
}

/// <summary>Holds tags or codes that it accepts, e.g. a keypad with a tag reader.</summary>
public interface ICodeSlots : IDeviceCapability
{
    /// <summary>The slots as last known.</summary>
    IReadOnlyList<CodeSlot> Slots { get; }

    /// <summary>Whether the device tells which tag or code it reads, so that it can be learned.</summary>
    bool CanLearn { get; }

    /// <summary>What to do so that the device reads a tag or code, for people; null for the usual way.</summary>
    string? LearnHint { get; }

    /// <summary>The last tag or code that was shown to it in this run, or null.</summary>
    CodeUse? LastUse => null;

    /// <summary>Waits for the next tag or code that the device reads and does not know.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The tag or code as text, for <see cref="StoreAsync"/>.</returns>
    Task<Result<string>> ReadNextAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores a tag or code. A device that sleeps gets it at its next wake-up.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="code">The tag or code as text.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> StoreAsync(int slot, string code, CancellationToken cancellationToken = default);

    /// <summary>Empties a slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> ClearAsync(int slot, CancellationToken cancellationToken = default);
}

/// <summary>A device that another one controls by itself.</summary>
/// <param name="Address">Its address in the network of the protocol.</param>
/// <param name="Device">The device, or null when it is the controller or is not known.</param>
/// <param name="Endpoint">The endpoint, or null for the device itself.</param>
/// <param name="Name">What to call it.</param>
public sealed record LinkTarget(string Address, Device? Device, byte? Endpoint, string Name);

/// <summary>Something a device tells others, e.g. "On/Off": who is told can be chosen.</summary>
/// <param name="Id">The number of the group.</param>
/// <param name="Label">What it is for.</param>
/// <param name="MaxTargets">How many fit, or 0 when not known.</param>
/// <param name="IsLifeline">Whether it reports to the controller.</param>
/// <param name="Targets">Who is told now.</param>
public sealed record LinkGroup(int Id, string Label, int MaxTargets, bool IsLifeline, IReadOnlyList<LinkTarget> Targets);

/// <summary>
/// Controls other devices directly, without the application in between: a wall switch that dims a lamp also while the application is stopped.
/// In Z-Wave these are association groups. What it controls on one that sleeps reaches it when it wakes up.
/// </summary>
public interface ILinks : IDeviceCapability
{
    /// <summary>The groups, with who is in each.</summary>
    IReadOnlyList<LinkGroup> Groups { get; }

    /// <summary>Whether a device can be added to a group; the error says why not.</summary>
    /// <param name="group">The group.</param>
    /// <param name="target">The device to control.</param>
    /// <param name="targetEndpoint">Its endpoint, or null for the device itself.</param>
    Result CanLink(int group, Device target, byte? targetEndpoint = null);

    /// <summary>Lets this device control another. When this one sleeps, it is waited for.</summary>
    /// <param name="group">The group.</param>
    /// <param name="target">The device to control.</param>
    /// <param name="targetEndpoint">Its endpoint, or null for the device itself.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> LinkAsync(int group, Device target, byte? targetEndpoint = null, CancellationToken cancellationToken = default);

    /// <summary>Takes a target out of a group.</summary>
    /// <param name="group">The group.</param>
    /// <param name="target">One of the <see cref="LinkGroup.Targets"/>.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> UnlinkAsync(int group, LinkTarget target, CancellationToken cancellationToken = default);
}

/// <summary>A device whose firmware can be replaced over the radio.</summary>
public interface IFirmwareUpdate : IDeviceCapability
{
    /// <summary>
    /// Sends a firmware file of the manufacturer to the device and returns once the device has taken it. This takes many
    /// minutes. <b>A file that is not made for exactly this device can leave it unusable.</b>
    /// </summary>
    /// <param name="fileName">The name of the file: it says which format it has.</param>
    /// <param name="content">Its content.</param>
    /// <param name="target">Which of the chips of the device, when it has several (0 is the main one); null takes what the file says.</param>
    /// <param name="progress">How far it is, from 0 to 1.</param>
    /// <param name="cancellationToken">Stops the update.</param>
    Task<Result> UpdateAsync(string fileName, byte[] content, byte? target = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>Can show which one it is, by blinking or beeping.</summary>
public interface IIdentify : IDeviceCapability
{
    /// <summary>Makes it show itself for a few seconds.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    Task<Result> IdentifyAsync(CancellationToken cancellationToken = default);
}
