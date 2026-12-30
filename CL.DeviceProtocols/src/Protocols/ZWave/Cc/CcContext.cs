using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

/// <summary>What parsing and encoding CCs needs to know about the network: our IDs and the security state.</summary>
/// <remarks>Mirrors zwave-js <c>CCParsingContext</c> / <c>CCEncodingContext</c> (cc/src/lib/traits.ts), without device config.</remarks>
public sealed class CcContext
{
    /// <summary>Our home ID.</summary>
    public uint HomeId { get; set; }

    /// <summary>Our node ID.</summary>
    public ushort OwnNodeId { get; set; }

    /// <summary>Node ID width on the Serial API.</summary>
    public NodeIdType NodeIdType { get; set; }

    /// <summary>S2 state for classic nodes.</summary>
    public SecurityManager2? SecurityManager2 { get; set; }

    /// <summary>S2 state for Long Range nodes.</summary>
    public SecurityManager2? SecurityManagerLongRange { get; set; }

    /// <summary>S0 state.</summary>
    public SecurityManagerS0? SecurityManagerS0 { get; set; }

    /// <summary>The supported version of a CC on a node's endpoint (0 = unknown). Set by the driver.</summary>
    public Func<ushort, byte, CommandClasses, byte> GetSupportedVersion { get; set; } = (_, _, _) => 0;

    /// <summary>The highest security class granted to a node (null = unknown). Set by the driver.</summary>
    public Func<ushort, SecurityClass?> GetHighestSecurityClass { get; set; } = _ => null;

    /// <summary>Whether a node has been granted a class (null = unknown). Set by the driver.</summary>
    public Func<ushort, SecurityClass, bool?> HasSecurityClass { get; set; } = (_, _) => null;

    /// <summary>Marks a class as granted or not for a node. Set by the driver.</summary>
    public Action<ushort, SecurityClass, bool> SetSecurityClass { get; set; } = (_, _, _) => { };

    /// <summary>
    /// A node's own definition of a CC, from its device handler; null for the standard one. Set by the driver. Use
    /// <see cref="CcRegistry.Get(CommandClasses, ushort, CcContext)"/> to look one up.
    /// </summary>
    public Func<ushort, CommandClasses, CcDefinition?> GetDefinition { get; set; } = (_, _) => null;

    /// <summary>How a node differs from the specification, from its device handler. Set by the driver.</summary>
    public Func<ushort, Devices.DeviceQuirks> GetQuirks { get; set; } = _ => Devices.DeviceQuirks.None;

    /// <summary>
    /// Whether a field that came with <paramref name="version"/> of a command class must be left out of a command. Normally it is sent to
    /// every node, as the specification asks for: nodes ignore what they do not know.
    /// </summary>
    internal bool LeavesOut(CommandClass command, byte version) =>
        GetQuirks(command.NodeId).NeedsItsOwnVersion && this.VersionFor(command) < version;

    /// <summary>The S2 manager for a node: the Long Range one when the node or the controller itself has an ID above 255.</summary>
    public SecurityManager2? SecurityManager2For(ushort nodeId) =>
        NodeIds.IsLongRange(nodeId) || NodeIds.IsLongRange(OwnNodeId) ? SecurityManagerLongRange : SecurityManager2;
}
