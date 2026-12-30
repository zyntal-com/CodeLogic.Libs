using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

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

/// <summary>What the first interview does with the user codes stored on a lock or keypad.</summary>
public enum UserCodeAction
{
    /// <summary>Leave the codes on the device and do not read them.</summary>
    Leave,
    /// <summary>Read every code.</summary>
    Query,
    /// <summary>Delete every code (zwave-js behaviour without <c>queryAllUserCodes</c>).</summary>
    Clear,
}

/// <summary>
/// Device knowledge an interviewer may use instead of its spec defaults, supplied by the <see cref="Devices.ZWavePart"/> of its product
/// (zwave-js uses its device config for the same purposes). Every member may answer "unknown".
/// </summary>
public interface IDeviceInterviewOverrides
{
    /// <summary>The lifeline association groups, or null when the device class does not say.</summary>
    IReadOnlyList<int>? LifelineGroups => null;

    /// <summary>What to do with user codes on the first interview, or null for the global setting.</summary>
    UserCodeAction? UserCodes => null;

    /// <summary>Whether the value was preset by the device class, so the interviewer must not probe it.</summary>
    bool IsPreset(ValueId id) => false;

    /// <summary>Whether the controller must be in a lifeline group without an endpoint, although the device takes one.</summary>
    bool UsesNodeAssociation(int group) => false;

    /// <summary>Whether the controller must be in a lifeline group with its endpoint 0, where a plain node would do.</summary>
    bool UsesEndpointAssociation(int group) => false;

    /// <summary>Whether the device class knows every configuration parameter, so that the device is not asked to list them.</summary>
    bool KnowsAllSettings => false;

    /// <summary>Whether a value can be read; false for parameters that can only be written.</summary>
    bool CanRead(ValueId id) => true;
}

/// <summary>What a CC interview can do: talk to the endpoint and read or write its values.</summary>
public interface ICcInterviewContext
{
    /// <summary>Overrides from the node's device class, or null.</summary>
    IDeviceInterviewOverrides? Device => null;

    /// <summary>
    /// The same command class on the root device, for the few things an endpoint interview must do there; null on the
    /// root device itself.
    /// </summary>
    ICcInterviewContext? Root => null;

    /// <summary>Whether the node listens in short intervals (FLiRS).</summary>
    bool IsFrequentListening => IsListeningOrFlirs;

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
    IReadOnlyCollection<CommandClasses> SupportedCommandClasses => [];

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
