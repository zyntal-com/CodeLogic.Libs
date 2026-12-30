using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Cc;

/// <summary>
/// An in-memory interview context for the management CC interviews (Association, AGI, Version, Battery, Wake Up):
/// Gets are answered by <see cref="Responder"/> (null = timeout), commands without a report go to <see cref="OnSend"/>,
/// report values are stored like the driver does, and supported CCs / versions can be changed by the interview.
/// </summary>
internal sealed class ManagementInterviewFake : ICcInterviewContext
{
    private readonly CommandClasses cc;
    private readonly byte version;

    public Func<CommandClass, CommandClass?>? Responder { get; set; }
    public Action<CommandClass>? OnSend { get; set; }
    public List<CommandClass> Sent { get; } = [];
    public Dictionary<ValueId, object?> Values { get; } = [];
    public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];
    public List<CommandClasses> Supported { get; } = [];
    public HashSet<CommandClasses> Controlled { get; } = [];
    public Dictionary<CommandClasses, byte> Versions { get; } = [];
    public Dictionary<CommandClasses, bool> SupportChanges { get; } = [];
    public HashSet<SecurityClass> GrantedClasses { get; } = [];
    public List<string> LogLines { get; } = [];

    public ushort NodeId { get; init; } = 2;
    public byte EndpointIndex { get; init; }
    public CommandClasses CommandClass => cc;
    public byte Version => version;
    public bool IsListeningOrFlirs { get; init; }
    public IReadOnlyList<byte> EndpointIndexes { get; init; } = [];

    /// <summary>Root versions per CC, as the driver would answer <see cref="CcContext.GetSupportedVersion"/> for endpoint 0.</summary>
    public Dictionary<CommandClasses, byte> RootVersions { get; } = [];

    public CcContext CcContext { get; }

    public ManagementInterviewFake(CommandClasses cc, byte version, params CommandClasses[] supported)
    {
        this.cc = cc;
        this.version = version;
        Supported.AddRange(supported);
        CcContext = new CcContext
        {
            OwnNodeId = 1,
            HomeId = 0xC0FFEE01,
            GetSupportedVersion = (_, ep, c) => ep == 0 ? RootVersions.GetValueOrDefault(c) : (byte)0,
            HasSecurityClass = (_, sc) => GrantedClasses.Contains(sc),
        };
    }

    public IReadOnlyCollection<CommandClasses> SupportedCommandClasses => Supported;
    public bool Supports(CommandClasses other) => Supported.Contains(other);
    public bool Controls(CommandClasses other) => Controlled.Contains(other);
    public byte VersionOf(CommandClasses other) => Versions.GetValueOrDefault(other);

    public Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken)
    {
        Address(command);
        Sent.Add(command);
        OnSend?.Invoke(command);
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass
    {
        Address(get);
        Sent.Add(get);
        if (Responder?.Invoke(get) is TReport report && get.IsExpectedReport(report))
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
        SupportChanges[other] = supported;
        if (supported && !Supported.Contains(other)) Supported.Add(other);
        if (!supported) Supported.Remove(other);
    }

    public void SetVersion(CommandClasses other, byte v) => Versions[other] = v;
    public void Log(string message) => LogLines.Add(message);

    /// <summary>Runs the CC's interview and asserts success, or a failure when that is expected.</summary>
    public void Interview(bool fails = false)
    {
        var result = CcRegistry.Get(cc)!.Interviewer!.InterviewAsync(this, CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(result.IsFailure == fails, string.Join("\n", LogLines));
    }

    /// <summary>The commands of a type that were sent.</summary>
    public List<T> SentOf<T>() where T : CommandClass => [.. Sent.OfType<T>()];

    private void Address(CommandClass c)
    {
        c.NodeId = NodeId;
        c.EndpointIndex = EndpointIndex;
    }
}
