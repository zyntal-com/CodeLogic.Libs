using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Which received commands are accepted (zwave-js Driver.ts isSecurityLevelTooLow, shouldDiscardCC,
// mustReplyWithSecurityS2MOS).
public sealed partial class ZWaveDriver
{
    /// <summary>
    /// Whether a command came with less security than the node was granted, so it could be forged and is dropped: a node
    /// with S2 must use its highest class for everything, a node with S0 for the command classes it lists as secure.
    /// </summary>
    private static bool IsSecurityLevelTooLow(ZWaveNode node, CommandClass received)
    {
        // CRC-16 goes outside of the security layer.
        while (received is Crc16Encapsulation { Encapsulated: { } inner }) received = inner;
        if (node.HighestSecurityClass is not { } granted || granted is SecurityClass.None or SecurityClass.Temporary) return false;

        var required = granted.IsS2();
        var secure = IsConsideredSecure(received, granted);
        var current = received;
        while (current is IEncapsulatingCc { Encapsulated: { } inner }) current = inner;
        if (current is IMultiEncapsulatingCc multi) required |= multi.EncapsulatedCommands.Any(c => node.IsSecure(c.Cc));
        else required |= node.IsSecure(current.Cc) && current.Cc is not (CommandClasses.Security or CommandClasses.Security2);
        return required && !secure;
    }

    private static bool IsConsideredSecure(CommandClass cc, SecurityClass granted) => cc switch
    {
        // These cannot be sent encrypted.
        SecurityNonceGet or SecurityNonceReport or SecuritySchemeGet or SecuritySchemeReport => true,
        // Asking for and learning the secure command classes works with every class.
        SecurityCommandEncapsulation { Encapsulated: SecurityCommandsSupportedGet or SecurityCommandsSupportedReport } => true,
        SecurityCommandEncapsulation => granted == SecurityClass.S0Legacy,
        Security2MessageEncapsulation { Encapsulated: Security2CommandsSupportedGet or Security2CommandsSupportedReport } => true,
        // Multicast frames are encrypted with the key of the group; the class is not known here.
        Security2MessageEncapsulation { MulticastGroupId: not null } => true,
        Security2MessageEncapsulation s2 => s2.SecurityClass == granted,
        _ => cc.Cc == (granted.IsS2() ? CommandClasses.Security2 : CommandClasses.Security),
    };

    /// <summary>
    /// Whether an unwrapped command is ignored: a Get sent to more than one node, or Meter and Multilevel Sensor reports from an
    /// endpoint that does not have that command class (corrupted frames without a checksum show up as such reports).
    /// </summary>
    private static bool ShouldDiscard(ZWaveNode node, CommandClass command)
    {
        if (command.ExpectsReport && command.FrameType != FrameType.Singlecast) return true;
        return command.Cc is CommandClasses.Meter or CommandClasses.MultilevelSensor
            && node.InterviewStage >= InterviewStage.NodeInfo
            && node.GetCc(command.Cc, command.EndpointIndex) is not ({ IsSupported: true } or { IsControlled: true });
    }

    /// <summary>
    /// Whether a singlecast S2 command follows up a multicast of a group whose state we do not have; the node then needs
    /// a Nonce Report with the MOS flag to send it to us.
    /// </summary>
    private bool NeedsMulticastSync(ZWaveNode node, CommandClass received) =>
        received is Security2MessageEncapsulation { MulticastGroupId: { } group, FrameType: FrameType.Singlecast }
        && Context.SecurityManager2For(node.Id) is { } m && m.GetPeerMpanState(node.Id, group) != MpanState.Mpan;
}
