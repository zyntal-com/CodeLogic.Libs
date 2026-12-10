using System.Text.Json;
using CL.Zwave.Cc;
using CL.Zwave.Devices.Features;
using CL.Zwave.Driver;
using CodeLogic.Core.Results;

namespace CL.Zwave.Devices.Views;

/// <summary>What a widget asks for.</summary>
public enum WidgetActionKind
{
    /// <summary>Write <see cref="WidgetAction.Argument"/> to <see cref="WidgetAction.Value"/>.</summary>
    Set,
    /// <summary>Read <see cref="WidgetAction.Value"/> from the device.</summary>
    Refresh,
    /// <summary>Run <see cref="WidgetAction.Action"/> of <see cref="WidgetAction.Feature"/> with <see cref="WidgetAction.Argument"/>.</summary>
    Feature,
    /// <summary>Write every setting the device file recommends that is not in place yet ("load optimized settings").</summary>
    Recommended,
}

/// <summary>A write or action from an application widget.</summary>
/// <param name="Kind">What to do.</param>
/// <param name="Value">The value (<see cref="WidgetActionKind.Set"/>, <see cref="WidgetActionKind.Refresh"/>).</param>
/// <param name="Argument">The new value, or the feature action's arguments (an object).</param>
/// <param name="Feature">The feature ID.</param>
/// <param name="Action">The feature action.</param>
public sealed record WidgetAction(WidgetActionKind Kind, ValueId? Value = null, JsonElement? Argument = null, string? Feature = null, string? Action = null);

/// <summary>Routes widget actions to the driver: value writes and reads, or feature actions.</summary>
public static class WidgetActions
{
    /// <summary>Runs an action on a node.</summary>
    /// <returns>
    /// For reads the value, for feature actions their <see cref="FeatureActionResult"/>, for recommended settings the
    /// <see cref="RecommendedResult"/> list, else null.
    /// </returns>
    public static async Task<Result<object?>> InvokeAsync(ZwaveDriver driver, ushort nodeId, WidgetAction action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(action);
        if (!driver.Nodes.TryGetValue(nodeId, out var node))
            return Error.NotFound(ZwaveErrors.PayloadInvalid, $"Node {nodeId} is not in the network.");
        switch (action.Kind)
        {
            case WidgetActionKind.Set when action.Value is { } id:
                var value = action.Argument is { } a ? DeviceFileHandler.ToValue(a) : null;
                var set = await driver.SetValueAsync(nodeId, id, value, null, cancellationToken).ConfigureAwait(false);
                return set.IsFailure ? set.Error! : Result<object?>.Success(null);
            case WidgetActionKind.Refresh when action.Value is { } id:
                return await driver.PollValueAsync(nodeId, id, cancellationToken).ConfigureAwait(false);
            case WidgetActionKind.Feature when action.Feature is { } featureId && action.Action is { } name:
                if ((node.Device as DeviceFileHandler)?.Features.GetValueOrDefault(featureId) is not { } feature)
                    return Error.NotFound(ZwaveErrors.PayloadInvalid, $"Node {nodeId} has no feature '{featureId}'.");
                var r = await feature.InvokeAsync(name, action.Argument, cancellationToken).ConfigureAwait(false);
                return r.IsFailure ? r.Error! : Result<object?>.Success(r.Value);
            case WidgetActionKind.Recommended:
                if (node.Device is not DeviceFileHandler handler)
                    return Error.NotFound(ZwaveErrors.PayloadInvalid, $"Node {nodeId} has no device file.");
                var results = await handler.ApplyRecommendedAsync(cancellationToken).ConfigureAwait(false);
                return results.Any(x => !x.Success)
                    ? Error.Conflict(ZwaveErrors.PayloadInvalid, "Not every setting was taken: " + string.Join("; ", results.Where(x => !x.Success).Select(x => $"{x.Label}: {x.Error}")))
                    : Result<object?>.Success(results);
            default:
                return Error.Validation(ZwaveErrors.PayloadInvalid, "The action needs a value (set, refresh) or a feature and an action.");
        }
    }
}
