using System.Text.Json;
using CL.Domotics.Protocols.ZWave.Cc;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Devices.Views;

/// <summary>What a widget asks for.</summary>
public enum WidgetActionKind
{
    /// <summary>Write <see cref="WidgetAction.Argument"/> to <see cref="WidgetAction.Value"/>.</summary>
    Set,
    /// <summary>Read <see cref="WidgetAction.Value"/> from the device.</summary>
    Refresh,
    /// <summary>Run <see cref="WidgetAction.Function"/> of the device with <see cref="WidgetAction.Argument"/>.</summary>
    Function,
    /// <summary>Write every recommended setting that is not in place yet ("load optimized settings").</summary>
    Recommended,
}

/// <summary>A write or function call from an application widget. It can come from a web page as JSON.</summary>
/// <param name="Kind">What to do.</param>
/// <param name="Value">The value (<see cref="WidgetActionKind.Set"/>, <see cref="WidgetActionKind.Refresh"/>).</param>
/// <param name="Argument">The new value, or the arguments of the function (an object).</param>
/// <param name="Function">The name of the function.</param>
public sealed record WidgetAction(WidgetActionKind Kind, ValueId? Value = null, JsonElement? Argument = null, string? Function = null);

/// <summary>Runs widget actions.</summary>
public static class WidgetActions
{
    /// <summary>Runs an action on a device.</summary>
    /// <returns>
    /// For reads the value, for functions their <see cref="DeviceFunctionResult"/>, for recommended settings the
    /// <see cref="RecommendedResult"/> list, else null.
    /// </returns>
    public static async Task<Result<object?>> InvokeAsync(Device device, WidgetAction action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(action);
        var (driver, nodeId) = (device.DriverOfNode, device.Node.Id);
        switch (action.Kind)
        {
            case WidgetActionKind.Set when action.Value is { } id:
                var value = action.Argument is { } a ? JsonValue.Read(a) : null;
                var set = await driver.SetValueAsync(nodeId, id, value, null, cancellationToken).ConfigureAwait(false);
                return set.IsFailure ? set.Error! : Result<object?>.Success(null);
            case WidgetActionKind.Refresh when action.Value is { } id:
                return await driver.PollValueAsync(nodeId, id, cancellationToken).ConfigureAwait(false);
            case WidgetActionKind.Function when action.Function is { } name:
                if (device.Functions.Find(name) is not { } function)
                    return Error.NotFound(ZWaveErrors.PayloadInvalid, $"{device.Info.FullName} has no function '{name}'.");
                var r = await function.InvokeAsync(DeviceArguments.FromJson(action.Argument), cancellationToken).ConfigureAwait(false);
                return r.IsFailure ? r.Error! : Result<object?>.Success(r.Value);
            case WidgetActionKind.Recommended:
                var results = await device.ApplyRecommendedAsync(cancellationToken).ConfigureAwait(false);
                return results.Any(x => !x.Success)
                    ? Error.Conflict(ZWaveErrors.PayloadInvalid, "Not every setting was taken: " + string.Join("; ", results.Where(x => !x.Success).Select(x => $"{x.Label}: {x.Error}")))
                    : Result<object?>.Success(results);
            default:
                return Error.Validation(ZWaveErrors.PayloadInvalid, "The action needs a value (set, refresh) or a function.");
        }
    }
}
