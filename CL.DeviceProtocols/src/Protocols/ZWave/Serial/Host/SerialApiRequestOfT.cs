using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

/// <summary>A command whose final answer (callback, or response when there is no callback) parses to <typeparamref name="TResult"/>.</summary>
/// <typeparam name="TResult">The typed answer.</typeparam>
public abstract class SerialApiRequest<TResult> : SerialApiRequest where TResult : class, ISerialApiMessage;

/// <summary>Typed sending on top of <see cref="SerialApiHost.ExecuteAsync"/>.</summary>
public static class SerialApiHostExtensions
{
    /// <summary>
    /// Sends a command and returns its typed final answer. A response or callback that reports failure becomes
    /// <c>zwave.response_failed</c> / <c>zwave.callback_failed</c>; use <see cref="SerialApiHost.ExecuteAsync"/>
    /// when you need the failed answer itself (SendData).
    /// </summary>
    public static async Task<Result<TResult>> SendAsync<TResult>(this SerialApiHost host, SerialApiRequest<TResult> request,
        CancellationToken cancellationToken = default) where TResult : class, ISerialApiMessage
    {
        var executed = await host.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        if (executed.IsFailure) return executed.Error!;
        var result = executed.Value!;
        return result.Status switch
        {
            SerialCommandStatus.ResponseNok => Error.Conflict(DeviceProtocolsErrors.Refused, $"The controller reported that {request} failed."),
            SerialCommandStatus.CallbackNok => Error.Unavailable(DeviceProtocolsErrors.Unreachable, $"{request} failed (callback reported failure)."),
            _ => result.Final as TResult is { } typed
                ? typed
                : Error.Validation(DeviceProtocolsErrors.Invalid, $"{request} returned no {typeof(TResult).Name}."),
        };
    }
}
