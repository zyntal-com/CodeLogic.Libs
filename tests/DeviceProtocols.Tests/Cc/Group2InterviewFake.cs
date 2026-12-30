using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Cc;

/// <summary>
/// An in-memory interview context for the application group 2 CC tests: answers Gets with a responder, records
/// sent commands, stores values and metadata like the driver would.
/// </summary>
internal sealed class Group2InterviewFake(CommandClasses cc, byte version, Func<CommandClass, CommandClass?>? responder = null) : ICcInterviewContext
{
    public List<CommandClass> Sent { get; } = [];
    public Dictionary<ValueId, object?> Values { get; } = [];
    public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];
    public HashSet<CommandClasses> Supported { get; } = [];
    public HashSet<CommandClasses> Controlled { get; } = [];
    public Dictionary<CommandClasses, byte> Versions { get; } = [];
    public List<string> LogLines { get; } = [];

    public ushort NodeId => 2;
    public byte EndpointIndex { get; init; }
    public CommandClasses CommandClass => cc;
    public byte Version => version;
    public CcContext CcContext { get; } = CcTest.Context(version);
    public bool IsListeningOrFlirs => true;
    public IReadOnlyList<byte> EndpointIndexes => [];

    public bool Supports(CommandClasses other) => Supported.Contains(other);
    public bool Controls(CommandClasses other) => Controlled.Contains(other);
    public byte VersionOf(CommandClasses other) => Versions.GetValueOrDefault(other);

    public Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken)
    {
        Address(command);
        Sent.Add(command);
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass
    {
        Address(get);
        Sent.Add(get);
        if (responder?.Invoke(get) is TReport report && get.IsExpectedReport(report))
        {
            Address(report);
            foreach (var v in report.GetValues())
            {
                if (v.Metadata is not null) Metadata[v.Id] = v.Metadata;
                if (!v.IsEvent) Values[v.Id] = v.Value;
            }
            return Task.FromResult(Result<TReport>.Success(report));
        }
        return Task.FromResult(Result<TReport>.Failure(Error.Timeout("test.timeout", "no response")));
    }

    public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);
    public void SetValue(ValueId id, object? value) => Values[id] = value;
    public void SetMetadata(ValueId id, ValueMetadata metadata) => Metadata[id] = metadata;
    public void SetSupported(CommandClasses other, bool supported)
    {
        if (supported) Supported.Add(other);
        else Supported.Remove(other);
    }
    public void SetVersion(CommandClasses other, byte v) => Versions[other] = v;
    public void Log(string message) => LogLines.Add(message);

    private void Address(CommandClass c)
    {
        c.NodeId = NodeId;
        c.EndpointIndex = EndpointIndex;
    }
}
