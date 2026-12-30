namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Queue priority of a transaction; lower values go first.</summary>
/// <remarks>Ported from zwave-js <c>core/src/definitions/MessagePriority.ts</c>.</remarks>
public enum MessagePriority
{
    /// <summary>Controller commands that must run before anything else (soft reset).</summary>
    ControllerImmediate = 0,
    /// <summary>Controller commands (start-up, network management).</summary>
    Controller,
    /// <summary>Node traffic that must not wait (nonces, Supervision reports, Transport Service control).</summary>
    Immediate,
    /// <summary>Like <see cref="Immediate"/>, but behind it.</summary>
    ImmediateLow,
    /// <summary>Pings.</summary>
    Ping,
    /// <summary>Messages for a sleeping node, sent when it wakes up.</summary>
    WakeUp,
    /// <summary>Ordinary node traffic.</summary>
    Normal,
    /// <summary>Interview queries.</summary>
    NodeQuery,
    /// <summary>Background polling.</summary>
    Poll,
}
