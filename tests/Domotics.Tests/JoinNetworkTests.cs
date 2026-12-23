using System.Security.Cryptography;
using CL.Domotics.Protocols.ZWave;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Controller;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Library;
using CL.Domotics.Protocols.ZWave.Security;
using CL.Domotics.Protocols.ZWave.Serial;
using CL.Domotics.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Events;
using CodeLogic.Core.Results;
using Domotics.Tests.Mocks;
using static Domotics.Tests.JoinNetworkRig;

namespace Domotics.Tests;

/// <summary>
/// Joining another network with S2 and S0: two complete drivers, one includes the other over a simulated radio link.
/// </summary>
internal static class JoinNetworkRig
{
    public const uint HomeA = 0xC0FFEE01, HomeB = 0xD00D0002;
    public const byte Includer = 1, Joiner = 5;

    public static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

    public static readonly Dictionary<SecurityClass, byte[]> Keys = SecurityClasses.Order.ToDictionary(c => c, _ => RandomNumberGenerator.GetBytes(16));

    public static readonly SecurityClass[] All = [.. SecurityClasses.Order];

    /// <summary>Two sticks that hear each other. The second one joins the network of the first.</summary>
    internal sealed class Air
    {
        private readonly Lock _order = new();
        private byte _learnCallback;
        private bool _learning, _leaving;

        public Air()
        {
            A.OnRequest = (m, c) => Handle(m, c, B, Includer);
            B.OnRequest = (m, c) => Handle(m, c, A, Joiner);
        }

        public FakeController A { get; } = new();
        public FakeController B { get; private set; } = new();
        public bool Joined { get; private set; }
        public bool HideHomeId { get; init; }

        /// <summary>Command frames that went over the air, by sender.</summary>
        public RecordedList<(byte From, byte[] Bytes)> Frames { get; } = [];

        /// <summary>Opens the port of the joining stick again.</summary>
        public FakeController Reconnect()
        {
            B = new FakeController { OnRequest = (m, c) => Handle(m, c, A, Joiner) };
            A.OnRequest = (m, c) => Handle(m, c, B, Includer);
            return B;
        }

        private Task Handle(SerialMessage msg, FakeController from, FakeController to, byte sender)
        {
            lock (_order) HandleInOrder(msg, from, to, sender);
            return Task.CompletedTask;
        }

        private void HandleInOrder(SerialMessage msg, FakeController from, FakeController to, byte sender)
        {
            var p = msg.Payload.Span;
            var isB = sender == Joiner;
            var home = isB && !Joined ? HomeB : HomeA;
            var id = isB && !Joined ? (byte)1 : sender;
            switch (msg.Function)
            {
                case FunctionType.SendData:
                    var bytes = p.Slice(2, p[1]).ToArray();
                    from.SendResponse(FunctionType.SendData, 0x01);
                    from.SendRequest(FunctionType.SendData, p[2 + p[1] + 1], (byte)(Joined ? 0x00 : 0x01));
                    Frames.Add((sender, bytes));
                    if (Joined) to.SendRequest(FunctionType.ApplicationCommand, [0x00, sender, (byte)bytes.Length, .. bytes]);
                    break;
                case FunctionType.SetLearnMode:
                    from.SendResponse(FunctionType.SetLearnMode, 0x01);
                    _learnCallback = p[1];
                    _learning = p[0] == 0x81;
                    _leaving = p[0] == 0x83;
                    if (p[0] == 0x00) from.SendRequest(FunctionType.SetLearnMode, p[1], 0x07, 0x00, 0x00);
                    break;
                case FunctionType.AddNodeToNetwork when (p[0] & 0x0F) == 0x05:
                    if (p[1] != 0) from.SendRequest(FunctionType.AddNodeToNetwork, p[1], 0x06, 0x00, 0x00);
                    break;
                case FunctionType.AddNodeToNetwork:
                    from.SendRequest(FunctionType.AddNodeToNetwork, p[1], 0x01, 0x00, 0x00);
                    if (!_learning) break;
                    Joined = true;
                    to.SendRequest(FunctionType.SetLearnMode, _learnCallback, 0x01, 0x00, 0x00);
                    to.SendRequest(FunctionType.SetLearnMode, _learnCallback, 0x06, Joiner, 0x00);
                    var info = new NodeUpdatePayload(Joiner, new DeviceClass(0x02, 0x02, 0x01), new CommandClassList(ZWaveDriver.ControllerNodeInformation, [])).Encode(NodeIdType.Short);
                    from.SendRequest(FunctionType.AddNodeToNetwork, p[1], 0x02, 0x00, 0x00);
                    from.SendRequest(FunctionType.AddNodeToNetwork, [p[1], 0x04, .. info]);
                    from.SendRequest(FunctionType.AddNodeToNetwork, p[1], 0x05, Joiner, 0x00);
                    break;
                case FunctionType.RemoveNodeFromNetwork when (p[0] & 0x0F) == 0x05:
                    if (p[1] != 0) from.SendRequest(FunctionType.RemoveNodeFromNetwork, p[1], 0x06, 0x00, 0x00);
                    break;
                case FunctionType.RemoveNodeFromNetwork:
                    from.SendRequest(FunctionType.RemoveNodeFromNetwork, p[1], 0x01, 0x00, 0x00);
                    if (!_leaving) break;
                    Joined = false;
                    to.SendRequest(FunctionType.SetLearnMode, _learnCallback, 0x01, 0x00, 0x00);
                    to.SendRequest(FunctionType.SetLearnMode, _learnCallback, 0x06, 0x00, 0x00);
                    from.SendRequest(FunctionType.RemoveNodeFromNetwork, p[1], 0x02, 0x00, 0x00);
                    from.SendRequest(FunctionType.RemoveNodeFromNetwork, p[1], 0x04, Joiner, 0x00);
                    from.SendRequest(FunctionType.RemoveNodeFromNetwork, p[1], 0x06, Joiner, 0x00);
                    break;
                case FunctionType.GetSerialApiCapabilities:
                    from.SendResponse(msg.Function, [1, 0, 0, 1, 0, 2, 0, 3, .. Mask(32, 0x02, 0x04, 0x05, 0x07, 0x13, 0x15, 0x20, 0x50, 0x4A, 0x4B)]);
                    break;
                case FunctionType.GetControllerVersion:
                    from.SendResponse(msg.Function, [.. "Z-Wave 7.19"u8, 0, 1]);
                    break;
                case FunctionType.GetControllerId when !HideHomeId || !Joined:
                    from.SendResponse(msg.Function, (byte)(home >> 24), (byte)(home >> 16), (byte)(home >> 8), (byte)home, id);
                    break;
                case FunctionType.GetControllerCapabilities:
                    from.SendResponse(msg.Function, (byte)(isB && !Joined ? 0x28 : isB ? 0x01 : 0x08));
                    break;
                case FunctionType.GetSerialApiInitData:
                    from.SendResponse(msg.Function, [10, 0x08, 29, .. Joined ? Mask(29, Includer, Joiner) : Mask(29, 1), 7, 0]);
                    break;
            }
        }

        private static byte[] Mask(int length, params int[] values)
        {
            var mask = new byte[length];
            foreach (var v in values) mask[(v - 1) / 8] |= (byte)(1 << ((v - 1) % 8));
            return mask;
        }
    }

    internal sealed class Rig : IAsyncDisposable
    {
        private readonly List<IAsyncDisposable> _parts = [];
        public Air Air { get; }
        public ZWaveDriver A { get; private set; } = null!;
        public ZWaveDriver B { get; private set; } = null!;
        public TestLogger Log { get; } = new();
        public Task<JoinNetworkResult> Finished => _finished.Task;
        private readonly TaskCompletionSource<JoinNetworkResult> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private Rig(Air air) => Air = air;

        public static async Task<Rig> StartAsync(Air? air = null, TimeSpan? userTimeout = null, TimeSpan? nonceTimeout = null)
        {
            var rig = new Rig(air ?? new Air());
            // The joining controller has keys of its own network, which must not survive.
            var drivers = await Task.WhenAll(rig.DriverAsync(rig.Air.A, Keys, userTimeout, nonceTimeout),
                rig.DriverAsync(rig.Air.B, All.ToDictionary(c => c, _ => new byte[16]), userTimeout, nonceTimeout));
            (rig.A, rig.B) = (drivers[0], drivers[1]);
            rig.B.JoinNetworkFinished += r => rig._finished.TrySetResult(r);
            return rig;
        }

        private async Task<ZWaveDriver> DriverAsync(FakeController stick, Dictionary<SecurityClass, byte[]> keys, TimeSpan? userTimeout, TimeSpan? nonceTimeout)
        {
            var host = new SerialApiHost(stick, Fast);
            (await host.StartAsync()).ThrowIfFailure();
            var driver = new ZWaveDriver(host, new ZWaveDriverOptions
            {
                NetworkKeys = keys,
                ReportTimeout = TimeSpan.FromMilliseconds(1000),
                NonceTimeout = nonceTimeout ?? TimeSpan.FromMilliseconds(1000),
                KexTimeout = TimeSpan.FromSeconds(3),
                KexUserTimeout = userTimeout ?? TimeSpan.FromSeconds(6),
                S0BootstrapTimeout = TimeSpan.FromSeconds(3),
                JoinBootstrapTimeout = TimeSpan.FromSeconds(2),
            }, Log);
            (await driver.StartAsync()).ThrowIfFailure();
            var name = stick == Air.A ? "A" : "B";
            driver.CommandTraced += e => Log.Add($"{DateTime.Now:ss.fff} {name} {e}");
            lock (_parts) _parts.InsertRange(0, [driver, host]);
            return driver;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var p in _parts) await p.DisposeAsync();
        }
    }

    public static InclusionOptions Include(IReadOnlyList<SecurityClass>? grant, Func<string, CancellationToken, Task<string?>>? pin = null) => new()
    {
        Strategy = InclusionStrategy.SecurityS2,
        Interview = false,
        Timeout = TimeSpan.FromSeconds(3),
        UserCallbacks = new InclusionUserCallbacks
        {
            GrantSecurityClassesAsync = (r, _) => Task.FromResult(grant is null ? null : r with { SecurityClasses = grant }),
            ValidateDskAndEnterPinAsync = pin ?? ((_, _) => Task.FromResult<string?>(null)),
        },
    };

    public static void AssertWithoutKeys(Rig rig, JoinNetworkResult joined)
    {
        Assert.True(joined.Joined);
        Assert.Equal(HomeA, joined.HomeId);
        Assert.Empty(joined.GrantedClasses);
        Assert.Empty(rig.B.NetworkKeys);
        Assert.False(rig.B.IsNetworkBusy);
    }
}

/// <summary>Keys that are granted, and used afterwards.</summary>
public class JoinNetworkTests
{
    public static TheoryData<string> Grants => ["S2Unauthenticated", "S2Authenticated", "S2AccessControl,S2Authenticated,S2Unauthenticated,S0Legacy", "S2Unauthenticated,S0Legacy"];

    [Theory]
    [MemberData(nameof(Grants))]
    public async Task S2_gives_the_joining_controller_the_granted_keys_and_both_can_talk(string classes)
    {
        var grant = classes.Split(',').Select(Enum.Parse<SecurityClass>).ToList();
        await using var rig = await Rig.StartAsync();
        string? shown = null, offered = null;
        var hidden = 0;
        (await rig.B.BeginJoiningNetworkAsync(new JoinNetworkOptions { ShowDsk = d => shown = d, HideDsk = () => hidden++ })).ThrowIfFailure();

        var included = (await rig.A.IncludeNodeAsync(Include(grant, (dsk, _) =>
        {
            offered = dsk;
            return Task.FromResult<string?>(shown![..5]);
        }))).ValueOrThrow();
        var joined = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(included.Failure is null && joined.Failure is null, $"{included.Failure} / {joined.Failure}\n{rig.Log.All}");
        Assert.Equal((true, (ushort)Joiner, HomeA), (joined.Joined, joined.NodeId, joined.HomeId));
        Assert.Equal(All.Where(grant.Contains), joined.GrantedClasses);
        Assert.Equal(grant.Count, rig.B.NetworkKeys.Count);
        foreach (var c in grant) Assert.Equal(Keys[c], rig.B.NetworkKeys[c]);
        Assert.Equal(All.First(grant.Contains), rig.B.Nodes[Includer].HighestSecurityClass);
        Assert.Equal(new ushort[] { Includer, Joiner }, rig.B.Nodes.Keys.Order());
        Assert.False(rig.B.IsNetworkBusy);

        // The DSK is only shown when the other user needs it, and hidden again.
        if (grant.Any(c => c is SecurityClass.S2Authenticated or SecurityClass.S2AccessControl))
        {
            Assert.Equal(rig.B.LearnModeDsk, shown);
            Assert.Equal(shown![5..], offered);
            Assert.Equal(1, hidden);
        }
        else
        {
            Assert.Null(shown);
            Assert.Equal(0, hidden);
        }

        // Network keys never go over the air in the clear.
        foreach (var (_, bytes) in rig.Air.Frames)
            foreach (var key in Keys.Values) Assert.Equal(-1, bytes.AsSpan().IndexOf(key));

        // Both directions, encrypted.
        var before = rig.Air.Frames.Count;
        var asked = await rig.B.GetAsync(new VersionGet { NodeId = Includer });
        Assert.True(asked.IsSuccess, $"{asked.Error?.Message}\n{rig.Log.All}");
        asked = await rig.A.GetAsync(new VersionGet { NodeId = Joiner });
        Assert.True(asked.IsSuccess, $"{asked.Error?.Message}\n{rig.Log.All}");
        Assert.All(rig.Air.Frames.Skip(before), f => Assert.Equal(0x9F, f.Bytes[0]));
    }

    [Fact]
    public async Task The_library_keeps_the_joined_keys_apart_and_uses_them_after_a_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"zwave-join-{Guid.NewGuid():N}");
        try
        {
            await using var rig = await Rig.StartAsync();
            await rig.B.DisposeAsync();
            var keysFile = Path.Combine(root, ZWaveKeyStore.FileName);
            var own = ZWaveKeyStore.LoadOrCreate(keysFile).ValueOrThrow();
            var ownText = await File.ReadAllTextAsync(keysFile);
            var events = new TaskCompletionSource<ZWaveNetworkJoinedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bus = new EventBus();
            bus.Subscribe<ZWaveNetworkJoinedEvent>(e => events.TrySetResult(e));
            var config = new ZWaveControllerConfig
            {
                Name = "Test", Port = "mock", InterviewOnStart = false, RefreshOnConnect = false, HealthMinutes = 0,
                RefreshStaleValues = false, AdvertiseNodeInformation = false,
            };
            ZWaveController Create() => new(config, ZWaveKeyStore.LoadOrCreate(keysFile).ValueOrThrow(), root, events: bus)
            {
                TransportFactory = () => rig.Air.Reconnect(), HostTimeouts = Fast,
            };

            string dsk;
            await using (var controller = Create())
            {
                Assert.Equal(ZWaveErrors.NotConnected, (await controller.JoinNetworkAsync()).Error!.Code);
                (await controller.StartAsync()).ThrowIfFailure();
                Assert.Equal(own.NetworkKeys[SecurityClass.S0Legacy], controller.Driver!.NetworkKeys[SecurityClass.S0Legacy]);
                dsk = controller.Dsk!;
                (await controller.JoinNetworkAsync()).ThrowIfFailure();
                _ = await rig.A.IncludeNodeAsync(Include([SecurityClass.S2Authenticated], (_, _) => Task.FromResult<string?>(dsk[..5])));
                Assert.Equal([SecurityClass.S2Authenticated], (await events.Task.WaitAsync(TimeSpan.FromSeconds(10))).Result.GrantedClasses);
            }
            Assert.Equal(ownText, await File.ReadAllTextAsync(keysFile));
            Assert.True(File.Exists(Path.Combine(root, "keys-c0ffee01.json")));

            await using var again = Create();
            (await again.StartAsync()).ThrowIfFailure();
            Assert.Equal(dsk, again.Dsk);
            Assert.Equal(Keys[SecurityClass.S2Authenticated], Assert.Single(again.Driver!.NetworkKeys).Value);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

/// <summary>Other ways joining can go.</summary>
public class JoinNetworkVariantTests
{
    [Fact]
    public async Task S0_gives_the_joining_controller_the_key()
    {
        await using var rig = await Rig.StartAsync();
        (await rig.B.BeginJoiningNetworkAsync()).ThrowIfFailure();

        var included = (await rig.A.IncludeNodeAsync(new InclusionOptions { Strategy = InclusionStrategy.SecurityS0, Interview = false, Timeout = TimeSpan.FromSeconds(3) })).ValueOrThrow();
        var joined = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(included.Failure is null && joined.Failure is null, $"{included.Failure} / {joined.Failure}\n{rig.Log.All}");
        Assert.Equal([SecurityClass.S0Legacy], joined.GrantedClasses);
        Assert.Equal(Keys[SecurityClass.S0Legacy], Assert.Single(rig.B.NetworkKeys).Value);
        Assert.Equal(SecurityClass.S0Legacy, rig.B.Nodes[Includer].HighestSecurityClass);
        foreach (var (_, bytes) in rig.Air.Frames) Assert.Equal(-1, bytes.AsSpan().IndexOf(Keys[SecurityClass.S0Legacy]));
    }

    [Fact]
    public async Task A_PIN_that_takes_long_does_not_break_the_key_exchange()
    {
        await using var rig = await Rig.StartAsync(userTimeout: TimeSpan.FromSeconds(12), nonceTimeout: TimeSpan.FromMilliseconds(400));
        string? shown = null;
        (await rig.B.BeginJoiningNetworkAsync(new JoinNetworkOptions { ShowDsk = d => shown = d })).ThrowIfFailure();

        var included = (await rig.A.IncludeNodeAsync(Include([SecurityClass.S2Authenticated], async (_, ct) =>
        {
            await Task.Delay(4500, ct); // longer than the nonce timeout and one try
            return shown![..5];
        }))).ValueOrThrow();
        var joined = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(included.Failure is null && joined.Failure is null, $"{included.Failure} / {joined.Failure}\n{rig.Log.All}");
        Assert.Equal([SecurityClass.S2Authenticated], joined.GrantedClasses);
    }

    [Fact]
    public async Task A_wrong_PIN_leaves_the_controller_without_keys()
    {
        await using var rig = await Rig.StartAsync();
        string? shown = null;
        var hidden = 0;
        (await rig.B.BeginJoiningNetworkAsync(new JoinNetworkOptions { ShowDsk = d => shown = d, HideDsk = () => hidden++ })).ThrowIfFailure();

        var included = (await rig.A.IncludeNodeAsync(Include([SecurityClass.S2Authenticated],
            (_, _) => Task.FromResult<string?>(shown![..5] == "00001" ? "00002" : "00001")))).ValueOrThrow();
        var joined = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(included.Failure);
        Assert.NotNull(joined.Failure);
        AssertWithoutKeys(rig, joined);
        Assert.Equal(1, hidden);
    }

    [Fact]
    public async Task The_other_user_cancels()
    {
        await using var rig = await Rig.StartAsync();
        (await rig.B.BeginJoiningNetworkAsync()).ThrowIfFailure();
        _ = await rig.A.IncludeNodeAsync(Include(null));
        var joined = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SecurityBootstrapFailure.NodeCanceled, joined.Failure);
        AssertWithoutKeys(rig, joined);
    }

    [Fact]
    public async Task Only_the_requested_classes_are_asked_for()
    {
        await using var rig = await Rig.StartAsync();
        Assert.Equal(ZWaveErrors.ArgumentInvalid, (await rig.B.BeginJoiningNetworkAsync(new JoinNetworkOptions { RequestedClasses = [] })).Error!.Code);
        (await rig.B.BeginJoiningNetworkAsync(new JoinNetworkOptions { RequestedClasses = [SecurityClass.S2Unauthenticated] })).ThrowIfFailure();
        _ = await rig.A.IncludeNodeAsync(Include(All));
        Assert.Equal([SecurityClass.S2Unauthenticated], (await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10))).GrantedClasses);
    }

    [Fact]
    public async Task Joining_without_security_ends_without_keys_and_without_a_failure()
    {
        await using var rig = await Rig.StartAsync();
        (await rig.B.BeginJoiningNetworkAsync()).ThrowIfFailure();
        _ = await rig.A.IncludeNodeAsync(new InclusionOptions { Strategy = InclusionStrategy.Insecure, Interview = false, Timeout = TimeSpan.FromSeconds(3) });
        var joined = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(joined.Failure);
        AssertWithoutKeys(rig, joined);
    }

    [Fact]
    public async Task Without_the_home_ID_nothing_is_reported_as_secure()
    {
        await using var rig = await Rig.StartAsync(new Air { HideHomeId = true });
        (await rig.B.BeginJoiningNetworkAsync()).ThrowIfFailure();
        _ = await rig.A.IncludeNodeAsync(Include(All));
        var joined = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0u, joined.HomeId); // not the one of the old network
        Assert.Equal(SecurityBootstrapFailure.Unknown, joined.Failure);
        Assert.Empty(rig.B.NetworkKeys);
    }

    [Fact]
    public async Task A_joined_controller_leaves_the_network_and_uses_its_own_keys_again()
    {
        await using var rig = await Rig.StartAsync();
        (await rig.B.BeginJoiningNetworkAsync()).ThrowIfFailure();
        _ = await rig.A.IncludeNodeAsync(Include([SecurityClass.S2Unauthenticated]));
        _ = await rig.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = false;
        rig.B.NetworkLeft += () => left.TrySetResult();
        rig.B.LeavingNetworkFailed += () => failed = true;

        // Waiting can be stopped; the stick then says "failed", which is not a failure.
        Assert.Equal(ZWaveErrors.LeaveNetworkFailed, (await rig.B.StopLeavingNetworkAsync()).Error!.Code);
        (await rig.B.BeginLeavingNetworkAsync()).ThrowIfFailure();
        Assert.True(rig.B is { IsLeavingNetwork: true, IsJoiningNetwork: false });
        Assert.Equal(ZWaveErrors.JoinNetworkFailed, (await rig.B.StopJoiningNetworkAsync()).Error!.Code);
        (await rig.B.StopLeavingNetworkAsync()).ThrowIfFailure();
        Assert.False(rig.B.IsLeavingNetwork);
        Assert.Contains(Includer, rig.B.Nodes.Keys);

        (await rig.B.BeginLeavingNetworkAsync()).ThrowIfFailure();
        Assert.Equal(Joiner, (await rig.A.ExcludeNodeAsync(TimeSpan.FromSeconds(3))).ValueOrThrow());
        await left.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(failed);
        Assert.Equal((HomeB, (ushort)1), (rig.B.Context.HomeId, rig.B.Context.OwnNodeId));
        Assert.Equal(new ushort[] { 1 }, rig.B.Nodes.Keys);
        Assert.Equal(new byte[16], rig.B.NetworkKeys[SecurityClass.S0Legacy]);
        Assert.False(rig.B.IsNetworkBusy);
        Assert.DoesNotContain((ushort)Joiner, rig.A.Nodes.Keys);
        // An untouched controller with nodes of its own must not enter learn mode.
        Assert.Equal(ZWaveErrors.LeaveNetworkFailed, (await rig.A.BeginLeavingNetworkAsync()).Error!.Code);
    }

    [Fact]
    public void A_public_key_with_a_predictable_secret_is_refused() =>
        Assert.Throws<ArgumentException>(() => X25519.SharedSecret(X25519.GenerateKeyPair().PrivateKey, new byte[32]));
}

/// <summary>Long Range channel, watchdog, shutdown and the width of node IDs.</summary>
public class JoinNetworkCommandTests
{
    private sealed class Stick : IAsyncDisposable
    {
        public FakeController Fake { get; } = new();
        public SerialApiHost Host { get; }
        public ZWaveDriver Driver { get; }
        public bool Auto { get; set; }
        public byte Answer { get; set; } = 1;

        public Stick(params FunctionType[] functions)
        {
            Fake.OnRequest = (m, c) =>
            {
                if (m.Function == FunctionType.GetLongRangeChannel) c.SendResponse(m.Function, 0x02, (byte)(Auto ? 0x10 : 0x00));
                else if (m.Function == FunctionType.SerialApiSetup) c.SendResponse(m.Function, m.Payload.Span[0], 0x01);
                else if (m.Function is FunctionType.SetLongRangeChannel or FunctionType.Shutdown) c.SendResponse(m.Function, Answer);
                return Task.CompletedTask;
            };
            Host = new SerialApiHost(Fake, Fast);
            Host.Context.SdkVersion = new Version(7, 21, 0);
            Host.Context.SupportedFunctions = functions.ToHashSet();
            Driver = new ZWaveDriver(Host);
        }

        public async Task<Stick> StartAsync()
        {
            (await Host.StartAsync()).ThrowIfFailure();
            Driver.Start(HomeA, 1);
            return this;
        }

        public int Count(FunctionType f) => Fake.Requests.Count(m => m.Function == f);

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_long_range_channel_is_set_and_automatic_only_when_supported()
    {
        await using var s = await new Stick(FunctionType.GetLongRangeChannel, FunctionType.SetLongRangeChannel).StartAsync();
        Assert.Equal(new LongRangeChannelInfo(CL.Domotics.Protocols.ZWave.Serial.Api.Capability.LongRangeChannel.B, false), (await s.Driver.GetLongRangeChannelAsync()).ValueOrThrow());
        (await s.Driver.SetLongRangeChannelAsync(CL.Domotics.Protocols.ZWave.Serial.Api.Capability.LongRangeChannel.A)).ThrowIfFailure();
        Assert.Equal(0x01, s.Fake.Requests.Last().Payload.Span[0]);
        Assert.Equal(ZWaveErrors.NotSupported, (await s.Driver.SetLongRangeChannelAsync(CL.Domotics.Protocols.ZWave.Serial.Api.Capability.LongRangeChannel.Auto)).Error!.Code);
        Assert.Equal(ZWaveErrors.ArgumentInvalid, (await s.Driver.SetLongRangeChannelAsync(CL.Domotics.Protocols.ZWave.Serial.Api.Capability.LongRangeChannel.Unsupported)).Error!.Code);
        Assert.Equal(1, s.Count(FunctionType.SetLongRangeChannel));
        s.Auto = true;
        (await s.Driver.SetLongRangeChannelAsync(CL.Domotics.Protocols.ZWave.Serial.Api.Capability.LongRangeChannel.Auto)).ThrowIfFailure();
        Assert.Equal(0xFF, s.Fake.Requests.Last().Payload.Span[0]);
        s.Answer = 0;
        Assert.True((await s.Driver.SetLongRangeChannelAsync(CL.Domotics.Protocols.ZWave.Serial.Api.Capability.LongRangeChannel.A)).IsFailure);
    }

    [Fact]
    public async Task Shutdown_reports_what_the_controller_says()
    {
        await using var s = await new Stick(FunctionType.Shutdown).StartAsync();
        s.Answer = 0;
        Assert.True((await s.Driver.ShutdownAsync()).IsFailure);
        s.Answer = 1;
        (await s.Driver.ShutdownAsync()).ThrowIfFailure();
        await using var old = await new Stick().StartAsync();
        Assert.Equal(ZWaveErrors.NotSupported, (await old.Driver.ShutdownAsync()).Error!.Code);
        Assert.Empty(old.Fake.Requests);
    }

    [Fact]
    public async Task A_restart_of_the_stick_brings_back_the_watchdog_and_16_bit_node_IDs()
    {
        await using var s = await new Stick(FunctionType.StartWatchdog, FunctionType.StopWatchdog, FunctionType.SerialApiSetup).StartAsync();
        s.Host.Context.NodeIdType = NodeIdType.Long;
        s.Driver.Context.NodeIdType = NodeIdType.Long;
        (await s.Driver.StartWatchdogAsync()).ThrowIfFailure();
        byte[] started = [0x03, 0x00, 0x01, 0x02, 0x07, 0x00];

        s.Fake.SendRequest(FunctionType.SerialApiStarted, started);
        for (var i = 0; i < 100 && s.Count(FunctionType.StartWatchdog) < 2; i++) await Task.Delay(20);
        Assert.Equal(2, s.Count(FunctionType.StartWatchdog));
        Assert.Equal([0x80, 0x02], Assert.Single(s.Fake.Requests, m => m.Function == FunctionType.SerialApiSetup).Payload.ToArray());
        Assert.Equal(NodeIdType.Long, s.Host.Context.NodeIdType);

        (await s.Driver.StopWatchdogAsync()).ThrowIfFailure();
        s.Fake.SendRequest(FunctionType.SerialApiStarted, started);
        for (var i = 0; i < 100 && s.Count(FunctionType.SerialApiSetup) < 2; i++) await Task.Delay(20);
        await Task.Delay(100);
        Assert.Equal(2, s.Count(FunctionType.StartWatchdog));
    }

    [Fact]
    public async Task The_watchdog_needs_a_700_series_stick()
    {
        await using var s = await new Stick(FunctionType.StartWatchdog).StartAsync();
        s.Host.Context.SdkVersion = new Version(6, 81, 0);
        Assert.Equal(ZWaveErrors.NotSupported, (await s.Driver.StartWatchdogAsync()).Error!.Code);
        Assert.Empty(s.Fake.Requests);
    }

    [Theory]
    [InlineData(0x09, true)]
    [InlineData(0x0B, true)]
    [InlineData(0x00, false)]
    public async Task Node_IDs_are_16_bits_wide_in_a_long_range_region(byte region, bool wide)
    {
        // As another program may have left it: the stick starts with 16 bits.
        var is16 = true;
        var fake = new FakeController();
        fake.OnRequest = (m, c) =>
        {
            var p = m.Payload.Span;
            byte[] Bits(int length, params int[] v)
            {
                var mask = new byte[length];
                foreach (var x in v) mask[(x - 1) / 8] |= (byte)(1 << ((x - 1) % 8));
                return mask;
            }
            byte[]? r = m.Function switch
            {
                FunctionType.GetSerialApiCapabilities => [1, 0, 0, 1, 0, 2, 0, 3, .. Bits(32, 0x02, 0x05, 0x07, 0x0B, 0x13, 0x15, 0x20, 0xDA)],
                FunctionType.GetControllerVersion => [.. "Z-Wave 7.21"u8, 0, 1],
                FunctionType.SerialApiSetup when p[0] == 0x01 => [0x01, 0xA2, .. Bits(32, 0x02, 0x20, 0x80)],
                FunctionType.SerialApiSetup when p[0] == 0x20 => [0x20, region],
                FunctionType.SerialApiSetup when p[0] is 0x80 or 0x02 => [p[0], 0x01],
                FunctionType.GetControllerCapabilities => [0x08],
                FunctionType.GetSerialApiInitData => [10, 0x08, 29, .. Bits(29, 1), 7, 0],
                FunctionType.GetLongRangeNodes => [0, 0, 1, 0x01],
                _ => null,
            };
            if (m.Function == FunctionType.SerialApiSetup && p[0] == 0x80) is16 = p[1] == 0x02;
            if (m.Function == FunctionType.GetControllerId) r = is16 ? [0xC0, 0xFF, 0xEE, 0x01, 0, 1] : [0xC0, 0xFF, 0xEE, 0x01, 1];
            if (r is not null) c.SendResponse(m.Function, r);
            if (m.Function == FunctionType.SendData)
            {
                c.SendResponse(m.Function, 0x01);
                c.SendRequest(m.Function, p[^1], 0x00);
            }
            return Task.CompletedTask;
        };
        await using var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        await using var driver = new ZWaveDriver(host);
        (await driver.StartAsync()).ThrowIfFailure();

        Assert.Equal(1, driver.Identity!.OwnNodeId);
        Assert.Equal(wide, is16);
        Assert.Single(fake.Requests, m => m.Function == FunctionType.SerialApiSetup && m.Payload.Span is [0x02, 0xFF]); // transmit reports on
        Assert.Equal(wide ? NodeIdType.Long : NodeIdType.Short, driver.Context.NodeIdType);
        if (!wide) return;
        Assert.Contains((ushort)256, driver.Nodes.Keys);
        (await driver.SendCommandAsync(new CL.Domotics.Protocols.ZWave.Cc.Management.NoOperation { NodeId = 256 })).ThrowIfFailure();
        Assert.Equal([0x01, 0x00], fake.Requests.Last(m => m.Function == FunctionType.SendData).Payload[..2].ToArray());
    }
}
