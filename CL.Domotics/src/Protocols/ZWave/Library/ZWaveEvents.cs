using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Nodes;
using CL.Domotics.Protocols.ZWave.Serial.Modes;
using CodeLogic.Core.Events;

namespace CL.Domotics.Protocols.ZWave.Library;

/// <summary>A controller is connected and started (home ID and own node ID known).</summary>
/// <param name="Controller">Name of the controller (from <c>config.zwave.json</c>).</param>
/// <param name="HomeId">Home ID.</param>
/// <param name="OwnNodeId">The controller's node ID.</param>
/// <param name="NodeCount">Nodes in the network, the controller included.</param>
public sealed record ZWaveControllerReadyEvent(string Controller, uint HomeId, ushort OwnNodeId, int NodeCount) : IEvent;

/// <summary>The connection to a controller was lost (it keeps reconnecting in the background).</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Reason">Why.</param>
public sealed record ZWaveControllerLostEvent(string Controller, string Reason) : IEvent;

/// <summary>
/// The controller stick is in its bootloader, left it, runs an end device firmware or does not answer. Nodes can only be
/// reached in <see cref="SerialMode.SerialApi"/>.
/// </summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Mode">What the stick runs now.</param>
/// <param name="BootloaderVersion">The bootloader's version while it is connected in bootloader mode, or null.</param>
public sealed record ZWaveControllerModeEvent(string Controller, SerialMode Mode, string? BootloaderVersion) : IEvent;

/// <summary>A firmware update of the controller stick itself made progress.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="SentFragments">Blocks the controller accepted.</param>
/// <param name="TotalFragments">Number of blocks.</param>
/// <param name="Progress">In %, two decimals.</param>
public sealed record ZWaveControllerFirmwareProgressEvent(string Controller, int SentFragments, int TotalFragments, double Progress) : IEvent;

/// <summary>A firmware update of the controller stick itself ended (also when it was cancelled).</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Result">How it ended and what the stick runs now.</param>
public sealed record ZWaveControllerFirmwareFinishedEvent(string Controller, ControllerFirmwareUpdateResult Result) : IEvent;

/// <summary>A node finished its interview.</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
public sealed record ZWaveNodeReadyEvent(string Controller, ushort NodeId) : IEvent;

/// <summary>A node became alive, dead, asleep or awake.</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Status">New status.</param>
public sealed record ZWaveNodeStatusEvent(string Controller, ushort NodeId, NodeStatus Status) : IEvent;

/// <summary>A stored value changed.</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="PreviousValue">Before.</param>
/// <param name="Value">Now.</param>
/// <param name="Source">Where the new value came from (a report, a poll, a refresh or a command that was just sent).</param>
public sealed record ZWaveValueChangedEvent(string Controller, ushort NodeId, ValueId ValueId, object? PreviousValue, object? Value,
    ValueSource Source = ValueSource.Report) : IEvent;

/// <summary>
/// A value that was not confirmed (loaded from the cache, or set by a command the node has not reported back) was
/// reported by the node with the same value. A different value raises <see cref="ZWaveValueChangedEvent"/> instead.
/// </summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="Value">The value.</param>
/// <param name="Source">What confirmed it.</param>
public sealed record ZWaveValueConfirmedEvent(string Controller, ushort NodeId, ValueId ValueId, object? Value, ValueSource Source) : IEvent;

/// <summary>The values of a node were read again (a refresh after connect, at wake-up or on request).</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Success">False when the node could not be read completely.</param>
/// <param name="Error">Why, when it failed.</param>
public sealed record ZWaveNodeRefreshedEvent(string Controller, ushort NodeId, bool Success, string? Error) : IEvent;

/// <summary>A node's last working route changed (a different repeater or data rate).</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
public sealed record ZWaveNodeRoutesChangedEvent(string Controller, ushort NodeId) : IEvent;

/// <summary>The neighbour tables of the network were read again.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Nodes">How many tables were read.</param>
/// <param name="Moved">The nodes this read found to have moved.</param>
public sealed record ZWaveNeighborsRefreshedEvent(string Controller, int Nodes, IReadOnlyList<ushort> Moved) : IEvent;

/// <summary>A node is thought to have moved since the controller last knew its surroundings: its routes should be rebuilt.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Reasons">What changed.</param>
public sealed record ZWaveNodeMovedEvent(string Controller, ushort NodeId, IReadOnlyList<string> Reasons) : IEvent;

/// <summary>A heal run made progress (see <c>ZWaveDriver.HealNetworkAsync</c>).</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Done">Nodes finished.</param>
/// <param name="Total">Nodes in the run.</param>
/// <param name="NodeId">The node concerned, or null.</param>
/// <param name="Status">How that node ended, or null while it is working or waiting.</param>
/// <param name="Message">What is happening.</param>
public sealed record ZWaveHealProgressEvent(string Controller, int Done, int Total, ushort? NodeId, string? Status, string Message) : IEvent;

/// <summary>A node sent a stateless event (scene, notification event).</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="Value">The event value.</param>
public sealed record ZWaveValueNotificationEvent(string Controller, ushort NodeId, ValueId ValueId, object? Value) : IEvent;

/// <summary>A node reported something that is not a value: a low battery, dimming by a button, a changed user or credential.</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">The endpoint it is about.</param>
/// <param name="Name">What happened, one of <see cref="CL.Domotics.Protocols.ZWave.Driver.NodeNotifications"/>.</param>
/// <param name="Command">The command that said so, with the details. It may hold a credential: do not log its data.</param>
public sealed record ZWaveNodeNotificationEvent(string Controller, ushort NodeId, byte Endpoint, string Name, CommandClass Command) : IEvent;

/// <summary>
/// A user or credential of a lock was added, changed or deleted, or learning a credential went on: through
/// <see cref="CL.Domotics.Protocols.ZWave.AccessControl.AccessControlApi"/> or at the lock itself.
/// </summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">The endpoint it is about.</param>
/// <param name="Change">What changed. It may hold a credential, which its <c>ToString</c> masks: do not log its data.</param>
public sealed record ZWaveAccessControlEvent(string Controller, ushort NodeId, byte Endpoint, CL.Domotics.Protocols.ZWave.AccessControl.AccessControlChange Change) : IEvent;

/// <summary>A node asks the controller to identify itself, for example by blinking a light.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="NodeId">The node that asks.</param>
public sealed record ZWaveIdentifyRequestedEvent(string Controller, ushort NodeId) : IEvent;

/// <summary>Joining another network ended (see <see cref="ZWaveController.JoinNetworkAsync"/>).</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Result">How it ended, and which keys the controller got.</param>
public sealed record ZWaveNetworkJoinedEvent(string Controller, CL.Domotics.Protocols.ZWave.Controller.JoinNetworkResult Result) : IEvent;

/// <summary>Leaving a network ended (see <see cref="ZWaveController.LeaveNetworkAsync"/>).</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Left">Whether it left. It then has a network of its own again, with a new home ID and no nodes.</param>
public sealed record ZWaveNetworkLeftEvent(string Controller, bool Left) : IEvent;

/// <summary>A node was added to a controller's network.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="NodeId">The new node.</param>
/// <param name="LowSecurity">True when it should have been secured but bootstrapping failed.</param>
public sealed record ZWaveNodeAddedEvent(string Controller, ushort NodeId, bool LowSecurity) : IEvent;

/// <summary>A node was removed from a controller's network.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="NodeId">The removed node.</param>
public sealed record ZWaveNodeRemovedEvent(string Controller, ushort NodeId) : IEvent;

/// <summary>A device reported something of its own (e.g. <c>credentialRead</c> when a keypad read a tag).</summary>
/// <param name="Controller">The controller's name.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Name">The event name, defined by the device.</param>
/// <param name="Data">Event data, or null.</param>
/// <param name="Source">The part of the device it comes from, or null.</param>
public sealed record ZWaveDeviceEvent(string Controller, ushort NodeId, string Name, object? Data, string? Source) : IEvent;

/// <summary>
/// Something about a device changed, in terms that are the same for every device: a lamp went on, a door opened, the temperature
/// changed. For applications this is easier than <see cref="ZWaveValueChangedEvent"/>.
/// </summary>
/// <param name="Device">The device: its name, where it is, and what it can do.</param>
/// <param name="State">What it is now, e.g. <c>on</c> with the value true.</param>
/// <param name="Previous">The value before, or null when it was not known.</param>
public sealed record ZWaveStateChangedEvent(CL.Domotics.Protocols.ZWave.Devices.Device Device, CL.Domotics.Protocols.ZWave.Devices.DeviceState State, object? Previous) : IEvent
{
    /// <summary>Whether it is this state with this value, e.g. <c>Is(StateNames.Motion, true)</c>.</summary>
    /// <param name="name">The name of the state.</param>
    /// <param name="value">The value.</param>
    public bool Is(string name, object value) => State.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
        && (Equals(State.Value, value) || (State.Number is { } n && value is not (bool or string) && value is IConvertible c && n.Equals(c.ToDouble(System.Globalization.CultureInfo.InvariantCulture))));
}

/// <summary>What happened to a button.</summary>
public enum ButtonAction
{
    /// <summary>Pressed, once or more (<see cref="ZWaveButtonEvent.Presses"/>).</summary>
    Pressed,
    /// <summary>Held down.</summary>
    Held,
    /// <summary>Released after it was held.</summary>
    Released,
    /// <summary>A remote without scenes sent "on".</summary>
    On,
    /// <summary>A remote without scenes sent "off".</summary>
    Off,
}

/// <summary>A button of a remote, a wall switch or a scene controller was used.</summary>
/// <param name="Device">The device.</param>
/// <param name="Button">The button, with its number and name.</param>
/// <param name="Action">What happened.</param>
/// <param name="Presses">How often it was pressed quickly after another, 1 to 5; 0 for other actions.</param>
public sealed record ZWaveButtonEvent(CL.Domotics.Protocols.ZWave.Devices.Device Device, CL.Domotics.Protocols.ZWave.Devices.DeviceButton Button, ButtonAction Action, int Presses) : IEvent;

/// <summary>A function that waited for a sleeping device (<see cref="CL.Domotics.Protocols.ZWave.Devices.Device.RunAsync"/>) was done, or failed.</summary>
/// <param name="Device">The device.</param>
/// <param name="Function">The name of the function.</param>
/// <param name="Success">Whether it worked.</param>
/// <param name="Message">What it did, or what went wrong.</param>
public sealed record ZWaveQueuedFunctionEvent(CL.Domotics.Protocols.ZWave.Devices.Device Device, string Function, bool Success, string Message) : IEvent;

/// <summary>How far adding a device is.</summary>
public enum AddDeviceStage
{
    /// <summary>The controller waits for a device: press its button.</summary>
    Waiting,
    /// <summary>It joined, and is asked what it is and can do.</summary>
    Reading,
    /// <summary>It can be used.</summary>
    Ready,
    /// <summary>It did not work, or was stopped.</summary>
    Failed,
}

/// <summary>Adding a device went on (<see cref="ZWaveController.AddDeviceAsync"/>), for a page that shows it.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Stage">How far it is.</param>
/// <param name="NodeId">The new device, once it joined.</param>
/// <param name="Message">What to tell the user.</param>
public sealed record ZWaveAddDeviceEvent(string Controller, AddDeviceStage Stage, ushort? NodeId, string Message) : IEvent;

/// <summary>An object of the home was added, changed, moved or removed (<see cref="ZWaveLibrary.Objects"/>).</summary>
public sealed record ZWaveObjectsChangedEvent : IEvent;

/// <summary>A device got another name, or was put in another object of the home.</summary>
/// <param name="Device">The device.</param>
public sealed record ZWaveDeviceRenamedEvent(CL.Domotics.Protocols.ZWave.Devices.Device Device) : IEvent;

/// <summary>There is a newer version of a package with devices (<see cref="ZWaveConfig.CheckForNewDevices"/>).</summary>
/// <param name="Package">The package.</param>
/// <param name="Current">The version in use.</param>
/// <param name="Latest">The newest version.</param>
public sealed record ZWaveNewDevicesEvent(string Package, string Current, string Latest) : IEvent;
