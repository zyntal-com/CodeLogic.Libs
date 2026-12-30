using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Cc;

/// <summary>
/// A scripted interview context for the specialized CC tests: Gets are answered by <see cref="Respond"/> (hex of the
/// report, or null for a timeout), report values are stored like the driver does, and every command is recorded.
/// </summary>
internal sealed class SpecializedGroup1InterviewContext(CommandClasses cc, byte version, Func<CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass, string?> respond) : ICcInterviewContext
{
    public Func<CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass, string?> Respond { get; } = respond;

    public IDeviceInterviewOverrides? Device { get; set; }

    public List<CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass> Sent { get; } = [];

    public Dictionary<ValueId, object?> Values { get; } = [];

    public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];

    public HashSet<CommandClasses> SupportedCcs { get; } = [];

    public List<string> Logs { get; } = [];

    public ushort NodeId => 2;

    public byte EndpointIndex { get; init; }

    public CommandClasses CommandClass => cc;

    public byte Version => version;

    public CcContext CcContext { get; } = CcTest.Context(version);

    public bool IsListeningOrFlirs => true;

    public IReadOnlyList<byte> EndpointIndexes => [];

    public bool Supports(CommandClasses other) => other == cc || SupportedCcs.Contains(other);

    public bool Controls(CommandClasses other) => false;

    public byte VersionOf(CommandClasses other) => other == cc ? version : (byte)1;

    public Task<Result> SendAsync(CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass command, CancellationToken cancellationToken)
    {
        command.NodeId = NodeId;
        command.EndpointIndex = EndpointIndex;
        Sent.Add(command);
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass
    {
        get.NodeId = NodeId;
        get.EndpointIndex = EndpointIndex;
        Sent.Add(get);
        var hex = Respond(get);
        if (hex is not null && CcRegistry.Parse(Convert.FromHexString(hex), NodeId, CcContext, EndpointIndex) is TReport report && get.IsExpectedReport(report))
        {
            foreach (var update in Persist(report, GetValue).ToList())
            {
                if (update.IsEvent) continue;
                Values[update.Id] = update.Value;
                if (update.Metadata is not null) Metadata[update.Id] = update.Metadata;
            }
            return Task.FromResult<Result<TReport>>(report);
        }
        return Task.FromResult<Result<TReport>>(Error.Timeout(ZWaveErrors.ResponseTimeout, "no response"));
    }

    /// <summary>
    /// The values the driver stores for a report: from <c>GetValues(Func&lt;ValueId, object?&gt;)</c> where the report has it,
    /// else from <c>GetValues()</c>.
    /// </summary>
    public static IEnumerable<ValueUpdate> Persist(CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass report, Func<ValueId, object?> storedValue) =>
        report.GetType().GetMethod("GetValues", [typeof(Func<ValueId, object?>)]) is { } method
            ? (IEnumerable<ValueUpdate>)method.Invoke(report, [storedValue])!
            : report.GetValues();

    public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);

    public void SetValue(ValueId id, object? value) => Values[id] = value;

    public void SetMetadata(ValueId id, ValueMetadata metadata) => Metadata[id] = metadata;

    public void SetSupported(CommandClasses other, bool supported)
    {
        if (supported) SupportedCcs.Add(other);
        else SupportedCcs.Remove(other);
    }

    public void SetVersion(CommandClasses other, byte otherVersion) { }

    public void Log(string message) => Logs.Add(message);
}
