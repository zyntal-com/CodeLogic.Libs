using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;
using CodeLogic.Core.Events;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

// What only Z-Wave has to tell. Everything about devices is in the common events (CL.DeviceProtocols).

/// <summary>
/// The controller stick is in its bootloader, left it, runs an end device firmware or does not answer. Nodes can only be
/// reached in <see cref="SerialMode.SerialApi"/>.
/// </summary>
/// <param name="Network">Name of the network.</param>
/// <param name="Mode">What the stick runs now.</param>
/// <param name="BootloaderVersion">The bootloader's version while it is connected in bootloader mode, or null.</param>
public sealed record ZWaveControllerModeEvent(string Network, SerialMode Mode, string? BootloaderVersion) : IEvent;

/// <summary>A firmware update of the controller stick itself made progress.</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="SentFragments">Blocks the controller accepted.</param>
/// <param name="TotalFragments">Number of blocks.</param>
/// <param name="Progress">In %, two decimals.</param>
public sealed record ZWaveControllerFirmwareProgressEvent(string Network, int SentFragments, int TotalFragments, double Progress) : IEvent;

/// <summary>A firmware update of the controller stick itself ended (also when it was cancelled).</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="Result">How it ended and what the stick runs now.</param>
public sealed record ZWaveControllerFirmwareFinishedEvent(string Network, ControllerFirmwareUpdateResult Result) : IEvent;

/// <summary>A stored value changed.</summary>
/// <param name="Network">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="PreviousValue">Before.</param>
/// <param name="Value">Now.</param>
/// <param name="Source">Where the new value came from (a report, a poll, a refresh or a command that was just sent).</param>
public sealed record ZWaveValueChangedEvent(string Network, ushort NodeId, ValueId ValueId, object? PreviousValue, object? Value,
    ValueSource Source = ValueSource.Report) : IEvent;

/// <summary>
/// A value that was not confirmed (loaded from the cache, or set by a command the node has not reported back) was
/// reported by the node with the same value. A different value raises <see cref="ZWaveValueChangedEvent"/> instead.
/// </summary>
/// <param name="Network">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="Value">The value.</param>
/// <param name="Source">What confirmed it.</param>
public sealed record ZWaveValueConfirmedEvent(string Network, ushort NodeId, ValueId ValueId, object? Value, ValueSource Source) : IEvent;

/// <summary>The values of a node were read again (a refresh after connect, at wake-up or on request).</summary>
/// <param name="Network">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Success">False when the node could not be read completely.</param>
/// <param name="Error">Why, when it failed.</param>
public sealed record ZWaveNodeRefreshedEvent(string Network, ushort NodeId, bool Success, string? Error) : IEvent;

/// <summary>A node's last working route changed (a different repeater or data rate).</summary>
/// <param name="Network">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
public sealed record ZWaveNodeRoutesChangedEvent(string Network, ushort NodeId) : IEvent;

/// <summary>The neighbour tables of the network were read again.</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="Nodes">How many tables were read.</param>
/// <param name="Moved">The nodes this read found to have moved.</param>
public sealed record ZWaveNeighborsRefreshedEvent(string Network, int Nodes, IReadOnlyList<ushort> Moved) : IEvent;

/// <summary>A node is thought to have moved since the controller last knew its surroundings: its routes should be rebuilt.</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Reasons">What changed.</param>
public sealed record ZWaveNodeMovedEvent(string Network, ushort NodeId, IReadOnlyList<string> Reasons) : IEvent;

/// <summary>A heal run made progress (see <c>ZWaveDriver.HealNetworkAsync</c>).</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="Done">Nodes finished.</param>
/// <param name="Total">Nodes in the run.</param>
/// <param name="NodeId">The node concerned, or null.</param>
/// <param name="Status">How that node ended, or null while it is working or waiting.</param>
/// <param name="Message">What is happening.</param>
public sealed record ZWaveHealProgressEvent(string Network, int Done, int Total, ushort? NodeId, string? Status, string Message) : IEvent;

/// <summary>A node sent a stateless event (scene, notification event).</summary>
/// <param name="Network">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="Value">The event value.</param>
public sealed record ZWaveValueNotificationEvent(string Network, ushort NodeId, ValueId ValueId, object? Value) : IEvent;

/// <summary>A node reported something that is not a value: a low battery, dimming by a button, a changed user or credential.</summary>
/// <param name="Network">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">The endpoint it is about.</param>
/// <param name="Name">What happened, one of <see cref="CL.DeviceProtocols.Protocols.ZWave.Driver.NodeNotifications"/>.</param>
/// <param name="Command">The command that said so, with the details. It may hold a credential: do not log its data.</param>
public sealed record ZWaveNodeNotificationEvent(string Network, ushort NodeId, byte Endpoint, string Name, CommandClass Command) : IEvent;

/// <summary>
/// A user or credential of a lock was added, changed or deleted, or learning a credential went on: through
/// <see cref="CL.DeviceProtocols.Protocols.ZWave.AccessControl.AccessControlApi"/> or at the lock itself.
/// </summary>
/// <param name="Network">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">The endpoint it is about.</param>
/// <param name="Change">What changed. It may hold a credential, which its <c>ToString</c> masks: do not log its data.</param>
public sealed record ZWaveAccessControlEvent(string Network, ushort NodeId, byte Endpoint, CL.DeviceProtocols.Protocols.ZWave.AccessControl.AccessControlChange Change) : IEvent;

/// <summary>A node asks the controller to identify itself, for example by blinking a light.</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="NodeId">The node that asks.</param>
public sealed record ZWaveIdentifyRequestedEvent(string Network, ushort NodeId) : IEvent;

/// <summary>Joining another network ended (see <see cref="ZWaveNetwork.JoinNetworkAsync"/>).</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="Result">How it ended, and which keys the controller got.</param>
public sealed record ZWaveNetworkJoinedEvent(string Network, CL.DeviceProtocols.Protocols.ZWave.Controller.JoinNetworkResult Result) : IEvent;

/// <summary>Leaving a network ended (see <see cref="ZWaveNetwork.LeaveNetworkAsync"/>).</summary>
/// <param name="Network">Name of the network.</param>
/// <param name="Left">Whether it left. It then has a network of its own again, with a new home ID and no nodes.</param>
public sealed record ZWaveNetworkLeftEvent(string Network, bool Left) : IEvent;
