using CL.Zwave;
using CL.Zwave.Cc;
using CL.Zwave.Core;
using CodeLogic.Core.Results;

namespace Zwave.Tests.Cc;

/// <summary>
/// A scripted interview context for the specialized CC tests: Gets are answered by <see cref="Respond"/> (hex of the
/// report, or null for a timeout), report values are stored like the driver does, and every command is recorded.
/// </summary>
internal sealed class SpecializedGroup1InterviewContext(CommandClasses cc, byte version, Func<CL.Zwave.Cc.CommandClass, string?> respond) : ICcInterviewContext
{
    public Func<CL.Zwave.Cc.CommandClass, string?> Respond { get; } = respond;

    public IDeviceInterviewOverrides? Device { get; set; }

    public List<CL.Zwave.Cc.CommandClass> Sent { get; } = [];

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

    public Task<Result> SendAsync(CL.Zwave.Cc.CommandClass command, CancellationToken cancellationToken)
    {
        command.NodeId = NodeId;
        command.EndpointIndex = EndpointIndex;
        Sent.Add(command);
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CL.Zwave.Cc.CommandClass
    {
        get.NodeId = NodeId;
        get.EndpointIndex = EndpointIndex;
        Sent.Add(get);
        var hex = Respond(get);
        if (hex is not null && CcRegistry.Parse(Convert.FromHexString(hex), NodeId, CcContext, EndpointIndex) is TReport report && get.IsExpectedReport(report))
        {
            foreach (var update in report.GetValues())
            {
                if (update.IsEvent) continue;
                Values[update.Id] = update.Value;
                if (update.Metadata is not null) Metadata[update.Id] = update.Metadata;
            }
            return Task.FromResult<Result<TReport>>(report);
        }
        return Task.FromResult<Result<TReport>>(Error.Timeout(ZwaveErrors.ResponseTimeout, "no response"));
    }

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
