using CL.Zwave.Cc;
using CL.Zwave.Nodes;
using CodeLogic.Core.Events;

namespace CL.Zwave.Library;

/// <summary>A controller is connected and started (home ID and own node ID known).</summary>
/// <param name="Controller">Name of the controller (from <c>config.zwave.json</c>).</param>
/// <param name="HomeId">Home ID.</param>
/// <param name="OwnNodeId">The controller's node ID.</param>
/// <param name="NodeCount">Nodes in the network, the controller included.</param>
public sealed record ZwaveControllerReadyEvent(string Controller, uint HomeId, ushort OwnNodeId, int NodeCount) : IEvent;

/// <summary>The connection to a controller was lost (it keeps reconnecting in the background).</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="Reason">Why.</param>
public sealed record ZwaveControllerLostEvent(string Controller, string Reason) : IEvent;

/// <summary>A node finished its interview.</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
public sealed record ZwaveNodeReadyEvent(string Controller, ushort NodeId) : IEvent;

/// <summary>A node became alive, dead, asleep or awake.</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Status">New status.</param>
public sealed record ZwaveNodeStatusEvent(string Controller, ushort NodeId, NodeStatus Status) : IEvent;

/// <summary>A stored value changed.</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="PreviousValue">Before.</param>
/// <param name="Value">Now.</param>
public sealed record ZwaveValueChangedEvent(string Controller, ushort NodeId, ValueId ValueId, object? PreviousValue, object? Value) : IEvent;

/// <summary>A node sent a stateless event (scene, notification event).</summary>
/// <param name="Controller">Name of the controller whose network the node is in.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="Value">The event value.</param>
public sealed record ZwaveValueNotificationEvent(string Controller, ushort NodeId, ValueId ValueId, object? Value) : IEvent;

/// <summary>A node was added to a controller's network.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="NodeId">The new node.</param>
/// <param name="LowSecurity">True when it should have been secured but bootstrapping failed.</param>
public sealed record ZwaveNodeAddedEvent(string Controller, ushort NodeId, bool LowSecurity) : IEvent;

/// <summary>A node was removed from a controller's network.</summary>
/// <param name="Controller">Name of the controller.</param>
/// <param name="NodeId">The removed node.</param>
public sealed record ZwaveNodeRemovedEvent(string Controller, ushort NodeId) : IEvent;

/// <summary>A device-file feature of a node reported something (e.g. <c>credentialRead</c> when a keypad read a tag).</summary>
/// <param name="Controller">The controller's name.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Feature">The feature ID from the device file.</param>
/// <param name="Name">The event name, defined by the feature type.</param>
/// <param name="Data">Event data, or null.</param>
public sealed record ZwaveFeatureEvent(string Controller, ushort NodeId, string Feature, string Name, object? Data) : IEvent;
