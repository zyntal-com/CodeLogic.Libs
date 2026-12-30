using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api;

/// <summary>
/// Parses the requests the controller sends on its own (received commands, network updates, restarts).
/// An explicit table instead of reflection, so the library stays trimming- and AOT-friendly.
/// </summary>
public static class MessageRegistry
{
    /// <summary>
    /// Parses an unsolicited request into its typed form. Function types without a typed form come back as
    /// <see cref="RawSerialApiMessage"/>; only a malformed payload of a known type is an error.
    /// </summary>
    public static Result<ISerialApiMessage> ParseUnsolicited(SerialMessage message, SerialApiContext context)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        if (message.Type != MessageType.Request) return new RawSerialApiMessage(message);
        try
        {
            return message.Function switch
            {
                FunctionType.ApplicationCommand => ApplicationCommandRequest.Parse(message, context),
                FunctionType.BridgeApplicationCommand => BridgeApplicationCommandRequest.Parse(message, context),
                FunctionType.ApplicationUpdateRequest => ApplicationUpdateRequest.Parse(message, context),
                FunctionType.SerialApiStarted => SerialApiStartedRequest.Parse(message),
                // Status reports of network management commands. Most arrive after the command finished (inclusion,
                // exclusion, learn mode, replace failed node); the rest only when they come too late for their command.
                FunctionType.AddNodeToNetwork => AddNodeStatusReport.Parse(message, context),
                FunctionType.RemoveNodeFromNetwork => RemoveNodeStatusReport.Parse(message, context),
                FunctionType.SetLearnMode => SetLearnModeCallback.Parse(message, context),
                FunctionType.ReplaceFailedNode => ReplaceFailedNodeStatusReport.Parse(message),
                FunctionType.RemoveFailedNode => RemoveFailedNodeStatusReport.Parse(message),
                FunctionType.RequestNodeNeighborUpdate => NodeNeighborUpdateReport.Parse(message),
                FunctionType.SetSucNodeId => SetSucNodeIdStatusReport.Parse(message),
                FunctionType.HardReset => HardResetCallback.Parse(message),
                FunctionType.AssignReturnRoute or FunctionType.DeleteReturnRoute or FunctionType.AssignSucReturnRoute
                    or FunctionType.DeleteSucReturnRoute or FunctionType.AssignPriorityReturnRoute
                    or FunctionType.AssignPrioritySucReturnRoute => RouteTransmitReport.Parse(message),
                _ => new RawSerialApiMessage(message),
            };
        }
        catch (PayloadTooShortException ex)
        {
            return Error.Validation(DeviceProtocolsErrors.Invalid, $"Could not parse {message.Function}: {ex.Message}");
        }
    }
}
