using CL.Zwave;
using CL.Zwave.Cc;
using CL.Zwave.Core;
using CodeLogic.Core.Results;

namespace Zwave.Tests.Cc;

/// <summary>
/// A scripted interview context for the specialized group 2 CC tests: Gets are answered by <see cref="Respond"/> (hex of
/// the report, or null for no response); reports are parsed and their values stored like the driver does.
/// </summary>
internal sealed class Sg2InterviewContext(CommandClasses cc, byte version, Func<CommandClass, string?> respond) : ICcInterviewContext
{
    public Func<CommandClass, string?> Respond { get; } = respond;
    public List<CommandClass> Sent { get; } = [];
    public Dictionary<ValueId, object?> Values { get; } = [];
    public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];
    public List<string> LogLines { get; } = [];

    public ushort NodeId => 2;
    public byte EndpointIndex => 0;
    public CommandClasses CommandClass => cc;
    public byte Version => version;
    public CcContext CcContext { get; } = CcTest.Context(version);
    public bool IsListeningOrFlirs => true;
    public IReadOnlyList<byte> EndpointIndexes => [];

    public bool Supports(CommandClasses other) => other == cc;
    public bool Controls(CommandClasses other) => false;
    public byte VersionOf(CommandClasses other) => other == cc ? version : (byte)0;

    public Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken)
    {
        Sent.Add(command);
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass
    {
        get.NodeId = NodeId;
        Sent.Add(get);
        var hex = Respond(get);
        if (hex is not null)
        {
            var parsed = CcRegistry.Parse(Convert.FromHexString(hex), NodeId, CcContext);
            if (get.IsExpectedReport(parsed))
            {
                foreach (var u in parsed.GetValues())
                {
                    if (!u.IsEvent) Values[u.Id] = u.Value;
                    if (u.Metadata is not null) Metadata.TryAdd(u.Id, u.Metadata);
                }
                return Task.FromResult(Result<TReport>.Success((TReport)parsed));
            }
        }
        Result<TReport> timeout = Error.Timeout(ZwaveErrors.ResponseTimeout, "no response");
        return Task.FromResult(timeout);
    }

    public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);
    public void SetValue(ValueId id, object? value) => Values[id] = value;
    public void SetMetadata(ValueId id, ValueMetadata metadata) => Metadata[id] = metadata;
    public void SetSupported(CommandClasses other, bool supported) { }
    public void SetVersion(CommandClasses other, byte v) { }
    public void Log(string message) => LogLines.Add(message);

    /// <summary>Hex of the commands sent, in order.</summary>
    public List<string> SentHex() => Sent.Select(c => CcTest.Hex(c, Version)).ToList();
}
