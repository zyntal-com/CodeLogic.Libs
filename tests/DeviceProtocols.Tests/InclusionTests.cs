using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Tier E: inclusion, exclusion, S2/S0 bootstrapping, SmartStart and failed nodes against the mock network.</summary>
public class InclusionTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

    private static readonly Dictionary<SecurityClass, byte[]> Keys = new()
    {
        [SecurityClass.S2Unauthenticated] = RandomNumberGenerator.GetBytes(16),
        [SecurityClass.S2Authenticated] = RandomNumberGenerator.GetBytes(16),
        [SecurityClass.S2AccessControl] = RandomNumberGenerator.GetBytes(16),
        [SecurityClass.S0Legacy] = RandomNumberGenerator.GetBytes(16),
    };

    private static readonly InclusionOptions NoInterview = new() { Interview = false, Timeout = TimeSpan.FromSeconds(3) };

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }
        public required TestLogger Log { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    private static async Task<Rig> StartAsync()
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var log = new TestLogger();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions
        {
            NetworkKeys = Keys,
            ReportTimeout = TimeSpan.FromMilliseconds(500),
            NonceTimeout = TimeSpan.FromMilliseconds(500),
            KexTimeout = TimeSpan.FromSeconds(2),
            KexUserTimeout = TimeSpan.FromSeconds(3),
            S0BootstrapTimeout = TimeSpan.FromSeconds(1),
        }, log);
        driver.CommandReceived += r => log.Add($"RX node {r.NodeId}: {r.Command.GetType().Name} ({r.Command.SecurityClass})");
        driver.CommandDropped += (n, u) => log.Add($"DROP node {n}: {u.Error?.Message}");
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver, Log = log };
    }

    private static InclusionUserCallbacks Callbacks(Func<IReadOnlyList<SecurityClass>, IReadOnlyList<SecurityClass>?>? grant = null,
        Func<string, string?>? pin = null, Action? abort = null) => new()
    {
        GrantSecurityClassesAsync = (r, _) => Task.FromResult(grant is null ? r : grant(r.SecurityClasses) is { } g ? r with { SecurityClasses = g } : null),
        ValidateDskAndEnterPinAsync = (dsk, _) => Task.FromResult(pin?.Invoke(dsk)),
        Abort = abort,
    };

    private static MockNode SwitchNode(ushort id, params CommandClasses[] extra) => new(id)
    {
        Nif = [CommandClasses.BinarySwitch, .. extra],
    };

    [Fact]
    public async Task An_insecure_node_is_added_and_reported()
    {
        await using var rig = await StartAsync();
        var added = new TaskCompletionSource<InclusionResult>();
        rig.Driver.NodeAdded += r => added.TrySetResult(r);
        rig.Network.Joining = SwitchNode(7);

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview)).ValueOrThrow();

        Assert.Equal(7, result.Node.Id);
        Assert.False(result.LowSecurity);
        Assert.Equal(SecurityClass.None, result.Node.HighestSecurityClass);
        Assert.True(result.Node.Supports(CommandClasses.BinarySwitch));
        Assert.Same(result, await added.Task.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.Contains(rig.Fake.Requests, m => m.Function == FunctionType.AddNodeToNetwork && (m.Payload.Span[0] & 0x0F) == 0x05);
        // Without a route to the controller the new node is only heard in direct range.
        Assert.Contains(rig.Fake.Requests, m => m.Function == FunctionType.AssignSucReturnRoute && m.Payload.Span[0] == 7);
    }

    [Theory]
    [InlineData(false, false, true, 0, true)]   // a new network without a SUC
    [InlineData(false, false, false, 0, false)] // nodes there already: left as it is
    [InlineData(false, false, false, 9, true)]  // the SUC it names is not part of the network
    [InlineData(false, false, false, 5, false)] // another node has the role
    [InlineData(true, false, true, 0, false)]   // a secondary controller never takes it
    [InlineData(false, true, true, 0, false)]   // it has it already
    public void The_controller_takes_the_SUC_role_only_when_the_network_has_none(bool secondary, bool isSuc, bool noNodes, int suc, bool expected)
    {
        var capabilities = new CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability.GetControllerCapabilitiesResponse(
            null!, secondary, false, false, false, isSuc, noNodes);
        Assert.Equal(expected, ZWaveDriver.ShouldBecomeSuc(capabilities, (ushort)suc, 1, [1, 5]));
    }

    [Fact]
    public async Task S2_unauthenticated_inclusion_grants_the_class_and_secure_commands_work()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(8);
        var joiner = new S2Joiner(node, [SecurityClass.S2Unauthenticated], cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : []);
        rig.Network.Joining = node;

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview with { UserCallbacks = Callbacks() })).ValueOrThrow();

        Assert.True(result.Failure is null, $"{result.Failure}\n{rig.Log.All}");
        Assert.Equal(SecurityClass.S2Unauthenticated, result.Node.HighestSecurityClass);
        Assert.Equal([SecurityClass.S2Unauthenticated], joiner.ReceivedKeys);
        Assert.Equal(Keys[SecurityClass.S2Unauthenticated], joiner.KeyFor(SecurityClass.S2Unauthenticated));

        joiner.Finish();
        result.Node.SetCc(CommandClasses.BinarySwitch, new CL.DeviceProtocols.Protocols.ZWave.Nodes.CcSupport(true, false, true, 1));
        var report = (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 8 })).ValueOrThrow();
        Assert.True(report.CurrentValue);
        Assert.True(report.Encapsulation.HasFlag(EncapsulationFlags.Security));
        Assert.Equal(SecurityClass.S2Unauthenticated, report.SecurityClass);
    }

    [Fact]
    public async Task S2_authenticated_inclusion_uses_the_PIN_and_grants_all_requested_classes()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(9);
        var joiner = new S2Joiner(node, [SecurityClass.S2Authenticated, SecurityClass.S2Unauthenticated, SecurityClass.S0Legacy]);
        rig.Network.Joining = node;
        string? shownDsk = null;

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview with
        {
            UserCallbacks = Callbacks(pin: dsk =>
            {
                shownDsk = dsk;
                return joiner.Pin;
            }),
        })).ValueOrThrow();

        Assert.True(result.Failure is null, $"{result.Failure}\n{rig.Log.All}\nnode got: {string.Join(", ", node.Received.Select(c => c.GetType().Name))}");
        Assert.Equal(joiner.Dsk[5..], shownDsk);
        Assert.Equal(SecurityClass.S2Authenticated, result.Node.HighestSecurityClass);
        Assert.True(result.Node.HasSecurityClass(SecurityClass.S2Unauthenticated));
        Assert.True(result.Node.HasSecurityClass(SecurityClass.S0Legacy));
        Assert.False(result.Node.HasSecurityClass(SecurityClass.S2AccessControl));
        Assert.Equal(3, joiner.ReceivedKeys.Count);
        Assert.Equal(Keys[SecurityClass.S0Legacy], joiner.KeyFor(SecurityClass.S0Legacy));
    }

    [Fact]
    public async Task A_known_DSK_skips_the_PIN_prompt()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(10);
        var joiner = new S2Joiner(node, [SecurityClass.S2AccessControl]);
        rig.Network.Joining = node;

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview with
        {
            Dsk = joiner.Dsk,
            UserCallbacks = Callbacks(pin: _ => throw new InvalidOperationException("must not ask")),
        })).ValueOrThrow();

        Assert.True(result.Node.HighestSecurityClass == SecurityClass.S2AccessControl, $"{result.Failure}\n{rig.Log.All}");
    }

    [Fact]
    public async Task A_wrong_PIN_fails_bootstrapping_but_keeps_the_node()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(11);
        var joiner = new S2Joiner(node, [SecurityClass.S2Authenticated]);
        rig.Network.Joining = node;
        var wrong = Dsk.FormatPin((ushort)(ushort.Parse(joiner.Pin) + 1));

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview with { UserCallbacks = Callbacks(pin: _ => wrong) })).ValueOrThrow();

        Assert.Equal(SecurityBootstrapFailure.S2IncorrectPin, result.Failure);
        Assert.True(result.LowSecurity);
        Assert.Equal(SecurityClass.None, result.Node.HighestSecurityClass);
        Assert.Contains(node.Received, cc => cc is Security2KexFail { FailType: KexFailType.BootstrappingCanceled });
        Assert.Empty(joiner.ReceivedKeys);
    }

    [Fact]
    public async Task Refusing_to_grant_cancels_with_KEX_Fail()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(12);
        _ = new S2Joiner(node, [SecurityClass.S2Unauthenticated]);
        rig.Network.Joining = node;
        var aborted = false;

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview with { UserCallbacks = Callbacks(grant: _ => null, abort: () => aborted = true) }))
            .ValueOrThrow();

        Assert.Equal(SecurityBootstrapFailure.UserCanceled, result.Failure);
        Assert.True(aborted);
        Assert.Contains(node.Received, cc => cc is Security2KexFail { FailType: KexFailType.BootstrappingCanceled });
    }

    [Fact]
    public async Task S2_without_callbacks_is_reported_and_the_node_stays_insecure()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(13);
        _ = new S2Joiner(node, [SecurityClass.S2Unauthenticated]);
        rig.Network.Joining = node;

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview)).ValueOrThrow();

        Assert.Equal(SecurityBootstrapFailure.S2NoUserCallbacks, result.Failure);
        Assert.Equal(SecurityClass.None, result.Node.HighestSecurityClass);
    }

    [Fact]
    public async Task S0_inclusion_sends_the_key_under_the_temporary_key()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(14, CommandClasses.Security);
        node.PrepareForBootstrapping();
        node.Handler = cc => cc switch
        {
            SecuritySchemeGet => [new SecuritySchemeReport()],
            SecurityNetworkKeySet set => SetS0Key(node, set),
            BinarySwitchGet => [new BinarySwitchReport(false)],
            _ => [],
        };
        rig.Network.Joining = node;

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview with { Strategy = InclusionStrategy.SecurityS0 })).ValueOrThrow();

        Assert.True(result.Failure is null, $"{result.Failure}\n{rig.Log.All}");
        Assert.Equal(SecurityClass.S0Legacy, result.Node.HighestSecurityClass);
        Assert.Equal(Keys[SecurityClass.S0Legacy], node.Context.SecurityManagerS0!.NetworkKey);

        node.Granted = SecurityClass.S0Legacy;
        result.Node.SetCc(CommandClasses.BinarySwitch, new CL.DeviceProtocols.Protocols.ZWave.Nodes.CcSupport(true, false, true, 1));
        var report = (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 14 })).ValueOrThrow();
        Assert.Equal(SecurityClass.S0Legacy, report.SecurityClass);
    }

    private static IEnumerable<CommandClass> SetS0Key(MockNode node, SecurityNetworkKeySet set)
    {
        node.Context.SecurityManagerS0!.NetworkKey = set.NetworkKey;
        return [new SecurityNetworkKeyVerify()];
    }

    [Fact]
    public async Task Default_strategy_does_not_use_S0_for_a_plain_switch()
    {
        await using var rig = await StartAsync();
        rig.Network.Joining = SwitchNode(15, CommandClasses.Security);

        var result = (await rig.Driver.IncludeNodeAsync(NoInterview)).ValueOrThrow();

        Assert.Equal(SecurityClass.None, result.Node.HighestSecurityClass);
        Assert.True(result.Failure is null, $"{result.Failure}\n{rig.Log.All}");
    }

    [Fact]
    public async Task Inclusion_times_out_and_stops_when_nobody_joins()
    {
        await using var rig = await StartAsync();

        var r = await rig.Driver.IncludeNodeAsync(NoInterview with { Timeout = TimeSpan.FromMilliseconds(300) });

        Assert.Equal(DeviceProtocolsErrors.AddFailed, r.Error!.Code);
        Assert.Contains(rig.Fake.Requests, m => m.Function == FunctionType.AddNodeToNetwork && (m.Payload.Span[0] & 0x0F) == 0x05);
        Assert.False(rig.Driver.IsNetworkBusy);
    }

    [Fact]
    public async Task Only_one_network_operation_runs_at_a_time()
    {
        await using var rig = await StartAsync();
        var first = rig.Driver.IncludeNodeAsync(NoInterview with { Timeout = TimeSpan.FromMilliseconds(500) });
        await Task.Delay(100);

        var second = await rig.Driver.ExcludeNodeAsync(TimeSpan.FromMilliseconds(100));

        Assert.Equal(DeviceProtocolsErrors.Busy, second.Error!.Code);
        await first;
    }

    [Fact]
    public async Task Exclusion_removes_the_node()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(SwitchNode(16));
        rig.Driver.GetOrAddNode(16);
        var removed = new TaskCompletionSource<ushort>();
        rig.Driver.NodeRemoved += id => removed.TrySetResult(id);
        rig.Network.Leaving = node;

        var id = (await rig.Driver.ExcludeNodeAsync()).ValueOrThrow();

        Assert.Equal(16, id);
        Assert.False(rig.Driver.Nodes.ContainsKey(16));
        Assert.Equal(16, await removed.Task.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task A_failed_node_is_removed_only_when_the_controller_agrees()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(SwitchNode(17));
        rig.Network.Add(SwitchNode(18));
        rig.Driver.GetOrAddNode(17);
        rig.Driver.GetOrAddNode(18);
        rig.Network.FailedNodes.Add(17);

        (await rig.Driver.RemoveFailedNodeAsync(17)).ThrowIfFailure();
        Assert.False(rig.Driver.Nodes.ContainsKey(17));

        var refused = await rig.Driver.RemoveFailedNodeAsync(18);
        Assert.Equal(DeviceProtocolsErrors.RemoveFailed, refused.Error!.Code);
        Assert.True(rig.Driver.Nodes.ContainsKey(18));
    }

    [Fact]
    public async Task A_provisioned_SmartStart_node_is_included_with_its_listed_classes()
    {
        await using var rig = await StartAsync();
        var node = SwitchNode(19);
        var joiner = new S2Joiner(node, [SecurityClass.S2Authenticated, SecurityClass.S2Unauthenticated]);
        rig.Driver.Provision(new ProvisioningEntry { Dsk = joiner.Dsk, SecurityClasses = [SecurityClass.S2Authenticated] }).ThrowIfFailure();
        (await rig.Driver.EnableSmartStartAsync()).ThrowIfFailure();
        var added = new TaskCompletionSource<InclusionResult>();
        rig.Driver.NodeAdded += r => added.TrySetResult(r);

        // The node announces itself with its NWI home ID (derived from the DSK).
        rig.Network.Joining = node;
        var nwi = Dsk.NwiHomeId(Dsk.Parse(joiner.Dsk).ValueOrThrow());
        rig.Fake.SendRequest(FunctionType.ApplicationUpdateRequest, [0x85, 0x00, 0x80, .. nwi, 0x04, 0x04, 0x10, 0x01, 0x9F]);

        var result = await added.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.Failure is null, $"{result.Failure}\n{rig.Log.All}");
        Assert.Equal(SecurityClass.S2Authenticated, result.Node.HighestSecurityClass);
        Assert.False(result.Node.HasSecurityClass(SecurityClass.S2Unauthenticated));
        Assert.Equal([SecurityClass.S2Authenticated], joiner.ReceivedKeys);
        Assert.Equal((ushort)19, rig.Driver.ProvisioningEntries.Single().NodeId);
    }

    [Fact]
    public async Task An_unknown_SmartStart_node_is_ignored()
    {
        await using var rig = await StartAsync();
        (await rig.Driver.EnableSmartStartAsync()).ThrowIfFailure();
        var before = rig.Fake.Requests.Count(m => m.Function == FunctionType.AddNodeToNetwork);

        rig.Fake.SendRequest(FunctionType.ApplicationUpdateRequest, [0x85, 0x00, 0x80, 0xFA, 0x5B, 0x82, 0x9A, 0x04, 0x04, 0x10, 0x01, 0x9F]);
        await Task.Delay(200);

        Assert.Equal(before, rig.Fake.Requests.Count(m => m.Function == FunctionType.AddNodeToNetwork));
    }
}

/// <summary>The joining side of S2 bootstrapping on a <see cref="MockNode"/> (spec KEX, as a real S2 device does it).</summary>
internal sealed class S2Joiner
{
    private readonly MockNode _node;
    private readonly IReadOnlyList<SecurityClass> _requested;
    private readonly Func<CommandClass, IEnumerable<CommandClass>> _fallback;
    private readonly (byte[] Private, byte[] Public) _keyPair = X25519.GenerateKeyPair();
    private readonly Dictionary<SecurityClass, byte[]> _keys = [];
    private readonly List<SecurityClass> _toRequest = [];
    private Security2KexSet? _set;

    public S2Joiner(MockNode node, IReadOnlyList<SecurityClass> requested, Func<CommandClass, IEnumerable<CommandClass>>? fallback = null)
    {
        _node = node;
        _requested = requested;
        _fallback = fallback ?? (_ => []);
        node.Nif = [CommandClasses.Security2, .. node.Nif];
        node.PrepareForBootstrapping();
        node.Handler = Handle;
    }

    public string Dsk => CL.DeviceProtocols.Protocols.ZWave.Security.Dsk.Format(_keyPair.Public.AsSpan(0, 16));

    public string Pin => Dsk[..5];

    public List<SecurityClass> ReceivedKeys { get; } = [];

    public byte[] KeyFor(SecurityClass c) => _keys[c];

    /// <summary>Ends bootstrapping on the node side: it talks with its highest granted key from now on.</summary>
    public void Finish()
    {
        _node.Context.SecurityManager2!.TempKeys.TryRemove(MockNetwork.ControllerId, out _);
        _node.Context.SecurityManager2.DeleteNonce(MockNetwork.ControllerId);
        _node.Granted = SecurityClasses.Order.First(ReceivedKeys.Contains);
    }

    private IEnumerable<CommandClass> Handle(CommandClass cc)
    {
        var m = _node.Context.SecurityManager2!;
        switch (cc)
        {
            case Security2KexGet:
                return [new Security2KexReport(false, false, [1], [0], _requested)];
            case Security2KexSet { Echo: false } set:
                _set = set;
                var key = _keyPair.Public.ToArray();
                if (set.GrantedKeys.Any(k => k is SecurityClass.S2Authenticated or SecurityClass.S2AccessControl)) key[0] = key[1] = 0;
                return [new Security2PublicKeyReport(false, key)];
            case Security2PublicKeyReport { IncludingNode: true } controller:
                var shared = X25519.SharedSecret(_keyPair.Private, controller.PublicKey);
                m.TempKeys[MockNetwork.ControllerId] = S2Kdf.DeriveTempKeys(S2Kdf.ComputePrk(shared, controller.PublicKey, _keyPair.Public));
                _node.SendS2(new Security2KexSet(_set!.PermitCsa, true, _set.SelectedKexScheme, _set.SelectedEcdhProfile, _set.GrantedKeys));
                return [];
            case Security2KexReport { Echo: true }:
                _toRequest.AddRange(SecurityClasses.Order.Where(_set!.GrantedKeys.Contains));
                RequestNextKey();
                return [];
            case Security2NetworkKeyReport report:
                ReceivedKeys.Add(report.GrantedKey);
                _keys[report.GrantedKey] = report.NetworkKey;
                m.SetKey(report.GrantedKey, report.NetworkKey);
                if (report.GrantedKey == SecurityClass.S0Legacy) _node.Context.SecurityManagerS0!.NetworkKey = report.NetworkKey;
                _node.SendS2(new Security2NetworkKeyVerify(), report.GrantedKey);
                return [];
            case Security2TransferEnd { KeyVerified: true }:
                if (_toRequest.Count > 0) RequestNextKey();
                else _node.SendS2(new Security2TransferEnd(false, true));
                return [];
            case Security2KexFail:
                return [];
            default:
                return _fallback(cc);
        }
    }

    private void RequestNextKey()
    {
        var next = _toRequest[0];
        _toRequest.RemoveAt(0);
        _node.SendS2(new Security2NetworkKeyGet(next));
    }
}
