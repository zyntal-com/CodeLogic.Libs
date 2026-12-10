using CL.Zwave.Core;
using CodeLogic.Core.Results;

namespace CL.Zwave.Cc;

/// <summary>Interview and refresh logic of one CC.</summary>
/// <remarks>The per-CC <c>interview</c> / <c>refreshValues</c> methods of zwave-js, without device-config overrides.</remarks>
public interface ICcInterviewer
{
    /// <summary>CCs that must be interviewed first on the same endpoint.</summary>
    IReadOnlyList<CommandClasses> DependsOn => [];

    /// <summary>Queries the static information and current values of the CC.</summary>
    Task<Result> InterviewAsync(ICcInterviewContext context, CancellationToken cancellationToken);

    /// <summary>Queries the current values only.</summary>
    Task<Result> RefreshValuesAsync(ICcInterviewContext context, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
}

/// <summary>What a CC interview can do: talk to the endpoint and read or write its values.</summary>
public interface ICcInterviewContext
{
    /// <summary>The node.</summary>
    ushort NodeId { get; }

    /// <summary>The endpoint.</summary>
    byte EndpointIndex { get; }

    /// <summary>The CC being interviewed.</summary>
    CommandClasses CommandClass { get; }

    /// <summary>The version the endpoint supports (at least 1 once Version CC was interviewed), capped to what is implemented.</summary>
    byte Version { get; }

    /// <summary>The parsing/encoding context.</summary>
    CcContext CcContext { get; }

    /// <summary>Whether the endpoint supports (or the root device, for root-only CCs) a CC.</summary>
    bool Supports(CommandClasses cc);

    /// <summary>The CCs the endpoint supports.</summary>
    IReadOnlyCollection<CommandClasses> SupportedCommandClasses { get; }

    /// <summary>Whether the endpoint controls a CC.</summary>
    bool Controls(CommandClasses cc);

    /// <summary>The supported version of another CC on this endpoint.</summary>
    byte VersionOf(CommandClasses cc);

    /// <summary>Whether the node is a listening or FLiRS node (can be queried any time).</summary>
    bool IsListeningOrFlirs { get; }

    /// <summary>Number of endpoints the node reported.</summary>
    IReadOnlyList<byte> EndpointIndexes { get; }

    /// <summary>Sends a command to the endpoint (addressing is filled in).</summary>
    Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken);

    /// <summary>Sends a Get and waits for its report; the report's values are stored before it is returned.</summary>
    Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass;

    /// <summary>Reads a stored value.</summary>
    object? GetValue(ValueId id);

    /// <summary>Stores a value (and raises a change event when it changed).</summary>
    void SetValue(ValueId id, object? value);

    /// <summary>Stores metadata for a value.</summary>
    void SetMetadata(ValueId id, ValueMetadata metadata);

    /// <summary>Marks a CC as supported/unsupported on this endpoint (e.g. after Version reports 0).</summary>
    void SetSupported(CommandClasses cc, bool supported);

    /// <summary>Records the version of a CC on this endpoint.</summary>
    void SetVersion(CommandClasses cc, byte version);

    /// <summary>Logs a line for this interview.</summary>
    void Log(string message);
}
