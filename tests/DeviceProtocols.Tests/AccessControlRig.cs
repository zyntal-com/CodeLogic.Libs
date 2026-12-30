using CL.DeviceProtocols.Protocols.ZWave.AccessControl;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>A driver with one mock lock (node 2) for the access control tests.</summary>
internal sealed class AccessControlRig : IAsyncDisposable
{
    public required FakeController Fake { get; init; }
    public required MockNetwork Network { get; init; }
    public required SerialApiHost Host { get; init; }
    public required ZWaveDriver Driver { get; init; }
    public required MockNode Mock { get; init; }
    public required TestLogger Log { get; init; }

    /// <summary>The log without the serial monitor, which shows the frames as they are (Trace level only).</summary>
    public string LogWithoutTrace => string.Join('\n', Log.All.Split('\n').Where(l => !l.StartsWith("TRACE", StringComparison.Ordinal)));

    /// <summary>What <see cref="ZWaveDriver.AccessControlChanged"/> reported.</summary>
    public RecordedList<AccessControlChange> Changes { get; } = [];

    public ZWaveNode Node => Driver.Nodes[2];
    public AccessControlApi Api => Driver.GetAccessControl(2).ValueOrThrow();

    public async ValueTask DisposeAsync()
    {
        await Driver.DisposeAsync();
        await Host.DisposeAsync();
        await Fake.DisposeAsync();
    }

    public static async Task<AccessControlRig> StartAsync(bool lookup = false)
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var log = new TestLogger();
        var host = new SerialApiHost(fake, new ZWaveTimeouts
        {
            Ack = TimeSpan.FromMilliseconds(300),
            Response = TimeSpan.FromMilliseconds(500),
            SendDataCallback = TimeSpan.FromSeconds(1),
            SendDataAbort = TimeSpan.FromMilliseconds(800),
        });
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromMilliseconds(300),
            VerifyDelay = TimeSpan.FromMilliseconds(100),
            VerifyDelayFast = TimeSpan.FromMilliseconds(100),
            LookupUserIdInNotificationEvents = lookup,
        }, log);
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        var rig = new AccessControlRig { Fake = fake, Network = network, Host = host, Driver = driver, Mock = network.Add(new MockNode(2)), Log = log };
        driver.AccessControlChanged += e =>
        {
            Assert.Equal(2, e.Node.Id);
            rig.Changes.Add(e.Change);
        };
        return rig;
    }

    /// <summary>Makes the node support a command class and reads its capabilities.</summary>
    public async Task<AccessControlApi> UseAsync(CommandClasses cc, byte version, bool supervision = false)
    {
        var node = Driver.GetOrAddNode(2);
        node.SetCc(cc, new CcSupport(true, Version: version));
        if (supervision) node.SetCc(CommandClasses.Supervision, new CcSupport(true, Version: 1));
        (await Api.GetUserCapabilitiesAsync()).ThrowIfFailure();
        (await Api.GetCredentialCapabilitiesAsync()).ThrowIfFailure();
        lock (Mock.Received) Mock.Received.Clear();
        return Api;
    }

    /// <summary>The commands of a type the mock got.</summary>
    public List<T> Got<T>() where T : CommandClass => [.. Mock.Received.OfType<T>()];

    public static async Task WaitUntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "Timed out.");
    }
}

internal static class AccessControlResultExtensions
{
    public static void ThrowIfFailure<T>(this CodeLogic.Core.Results.Result<T> result) => result.ToResult().ThrowIfFailure();
}
