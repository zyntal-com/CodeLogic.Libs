using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

/// <summary>An interviewer that only refreshes values (the common case).</summary>
/// <param name="refresh">Queries the current values.</param>
/// <param name="dependsOn">CCs to interview first.</param>
public sealed class RefreshOnlyInterviewer(Func<ICcInterviewContext, CancellationToken, Task<Result>> refresh, params CommandClasses[] dependsOn)
    : ICcInterviewer
{
    /// <inheritdoc/>
    public IReadOnlyList<CommandClasses> DependsOn => dependsOn;

    /// <inheritdoc/>
    public Task<Result> InterviewAsync(ICcInterviewContext context, CancellationToken cancellationToken) => refresh(context, cancellationToken);

    /// <inheritdoc/>
    public Task<Result> RefreshValuesAsync(ICcInterviewContext context, CancellationToken cancellationToken) => refresh(context, cancellationToken);
}

/// <summary>Small helpers for CC code.</summary>
public static class Cch
{
    /// <summary>Converts a value given to a setter to a bool, or throws <see cref="ArgumentException"/>.</summary>
    public static bool ToBool(object? value) => value switch
    {
        bool b => b,
        _ => throw new ArgumentException($"Expected a boolean, got {value?.GetType().Name ?? "null"}."),
    };

    /// <summary>Converts a value given to a setter to a number, or throws <see cref="ArgumentException"/>.</summary>
    public static double ToNumber(object? value) => value switch
    {
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"Expected a number, got {value?.GetType().Name ?? "null"}."),
    };

    /// <summary>Converts a value to an int (rounded).</summary>
    public static int ToInt(object? value) => (int)Math.Round(ToNumber(value));

    /// <summary>Parses a property key as int.</summary>
    public static int? KeyAsInt(this ValueId id) => int.TryParse(id.PropertyKey, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>Formats an int property key.</summary>
    public static string Key(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Converts a result of a Get to a plain result.</summary>
    public static Result Ok<T>(this Result<T> result) => result.IsFailure ? result.Error! : Result.Success();

    /// <summary>The version of a CC a command is sent with (unknown counts as 1).</summary>
    public static byte VersionFor(this CcContext context, CommandClass cc) => Math.Max((byte)1, context.GetSupportedVersion(cc.NodeId, cc.EndpointIndex, cc.Cc));
}
