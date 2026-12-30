using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Cc;

/// <summary>
/// An interview context for application CC group 1 tests: answers Gets with <paramref name="respond"/> (null = timeout),
/// stores report values like the driver and records everything sent.
/// </summary>
internal sealed class Group1InterviewContext(CommandClasses cc, byte version, Func<CommandClass, CommandClass?> respond, byte endpoint = 0)
    : ICcInterviewContext
{
    public Dictionary<ValueId, object?> Values { get; } = [];
    public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];
    public List<CommandClass> Sent { get; } = [];

    public ushort NodeId => 2;
    public byte EndpointIndex => endpoint;
    public CommandClasses CommandClass => cc;
    public byte Version => version;
    public CcContext CcContext { get; } = CcTest.Context(version);
    public bool Supports(CommandClasses other) => true;
    public bool Controls(CommandClasses other) => false;
    public byte VersionOf(CommandClasses other) => version;
    public bool IsListeningOrFlirs => true;
    public IReadOnlyList<byte> EndpointIndexes => [];

    public Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken)
    {
        Sent.Add(command);
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass
    {
        Sent.Add(get);
        if (respond(get) is not TReport report || !get.IsExpectedReport(report))
            return Task.FromResult<Result<TReport>>(Error.Timeout("timeout", "No response"));
        report.NodeId = NodeId;
        report.EndpointIndex = endpoint;
        foreach (var update in report.GetValues())
        {
            if (update.Metadata is not null) Metadata[update.Id] = update.Metadata;
            if (!update.IsEvent) Values[update.Id] = update.Value;
        }
        return Task.FromResult(Result<TReport>.Success(report));
    }

    public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);
    public void SetValue(ValueId id, object? value) => Values[id] = value;
    public void SetMetadata(ValueId id, ValueMetadata metadata) => Metadata[id] = metadata;
    public void SetSupported(CommandClasses other, bool supported) { }
    public void SetVersion(CommandClasses other, byte v) { }
    public void Log(string message) { }

    /// <summary>Runs the CC's interview.</summary>
    public Result Interview() => CcRegistry.Get(cc)!.Interviewer!.InterviewAsync(this, CancellationToken.None).GetAwaiter().GetResult();
}
