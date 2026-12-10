using CL.Zwave.Cc;
using CL.Zwave.Nodes;
using CodeLogic.Core.Events;

namespace CL.Zwave.Library;

/// <summary>The controller is connected and started (home ID and own node ID known).</summary>
/// <param name="HomeId">Home ID.</param>
/// <param name="OwnNodeId">The controller's node ID.</param>
/// <param name="NodeCount">Nodes in the network, the controller included.</param>
public sealed record ZwaveControllerReadyEvent(uint HomeId, ushort OwnNodeId, int NodeCount) : IEvent;

/// <summary>The connection to the controller was lost (it keeps reconnecting in the background).</summary>
/// <param name="Reason">Why.</param>
public sealed record ZwaveControllerLostEvent(string Reason) : IEvent;

/// <summary>A node finished its interview.</summary>
/// <param name="NodeId">The node.</param>
public sealed record ZwaveNodeReadyEvent(ushort NodeId) : IEvent;

/// <summary>A node became alive, dead, asleep or awake.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Status">New status.</param>
public sealed record ZwaveNodeStatusEvent(ushort NodeId, NodeStatus Status) : IEvent;

/// <summary>A stored value changed.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="PreviousValue">Before.</param>
/// <param name="Value">Now.</param>
public sealed record ZwaveValueChangedEvent(ushort NodeId, ValueId ValueId, object? PreviousValue, object? Value) : IEvent;

/// <summary>A node sent a stateless event (scene, notification event).</summary>
/// <param name="NodeId">The node.</param>
/// <param name="ValueId">The value.</param>
/// <param name="Value">The event value.</param>
public sealed record ZwaveValueNotificationEvent(ushort NodeId, ValueId ValueId, object? Value) : IEvent;
