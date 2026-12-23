using CL.ZWave.Cc;
using CL.ZWave.Driver;
using CL.ZWave.Nodes;
using CL.ZWave.Serial.Modes;
using CodeLogic.Core.Events;

namespace CL.ZWave.Library;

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
/// <param name="Name">What happened, one of <see cref="CL.ZWave.Driver.NodeNotifications"/>.</param>
/// <param name="Command">The command that said so, with the details. It may hold a credential: do not log its data.</param>
public sealed record ZWaveNodeNotificationEvent(string Controller, ushort NodeId, byte Endpoint, string Name, CommandClass Command) : IEvent;

/// <summary>
/// A user or credential of a lock was added, changed or deleted, or learning a credential went on: through
/// <see cref="CL.ZWave.AccessControl.AccessControlApi"/> or at the lock itself.
/// </summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">The endpoint it is about.</param>
/// <param name="Change">What changed. It may hold a credential, which its <c>ToString</c> masks: do not log its data.</param>
public sealed record ZWaveAccessControlEvent(string Controller, ushort NodeId, byte Endpoint, CL.ZWave.AccessControl.AccessControlChange Change) : IEvent;

/// <summary>A node asks the controller to identify itself, for example by blinking a light.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="NodeId">The node that asks.</param>
public sealed record ZWaveIdentifyRequestedEvent(string Controller, ushort NodeId) : IEvent;

/// <summary>Joining another network ended (see <see cref="ZWaveController.JoinNetworkAsync"/>).</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Result">How it ended, and which keys the controller got.</param>
public sealed record ZWaveNetworkJoinedEvent(string Controller, CL.ZWave.Controller.JoinNetworkResult Result) : IEvent;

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

/// <summary>A device-file feature of a node reported something (e.g. <c>credentialRead</c> when a keypad read a tag).</summary>
/// <param name="Controller">The controller's name.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Feature">The feature ID from the device file.</param>
/// <param name="Name">The event name, defined by the feature type.</param>
/// <param name="Data">Event data, or null.</param>
public sealed record ZWaveFeatureEvent(string Controller, ushort NodeId, string Feature, string Name, object? Data) : IEvent;
