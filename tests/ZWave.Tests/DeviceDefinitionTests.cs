using System.Text.Json;
using CL.ZWave;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Cc.Encapsulation;
using CL.ZWave.Cc.Management;
using CL.ZWave.Cc.Specialized;
using CL.ZWave.Core;
using CL.ZWave.Devices;
using CL.ZWave.Devices.Features;
using CL.ZWave.Devices.Files;
using CL.ZWave.Driver;
using ZWave.TestDevice;
using ZWave.Tests.Mocks;
using static ZWave.Tests.DeviceHandlerTests;

namespace ZWave.Tests;

/// <summary>
/// Definitions that a device has of its own (<see cref="DeviceHandler.GetDefinition"/>), with the made-up device lib in
/// ZWave.TestDevice, which only sees the public API.
/// </summary>
public class DeviceDefinitionTests
{
    /// <summary>A blind that keeps what it is told; with another product ID it is an ordinary switch to the driver.</summary>
    private static MockNode Blind(ushort id, ushort product = 1)
    {
        byte tilt = 20, mode = 2, lamp = 0;
        return new MockNode(id)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Version, CommandClasses.BinarySwitch, CommandClasses.ManufacturerProprietary, AcmeBlind.LampCc],
            Handler = cc =>
            {
                var raw = cc.ReceivedBytes.ToArray();
                switch (raw)
                {
                    case [0x25, 0x10, var t]: tilt = t; return [];
                    case [0x25, 0x11]: return [new TiltReport(tilt)];
                    case [0x91, 0x7F, 0xF0, 1, var m]: mode = m; return [];
                    case [0x91, 0x7F, 0xF0, 2]: return [new ManufacturerProprietaryCommand(AcmeBlind.Manufacturer, new byte[] { 3, mode })];
                    case [0xE5, 0x01, var l]: lamp = l; return [];
                    case [0xE5, 0x02]: return [new LampReport(lamp != 0)];
                }
                return cc switch
                {
                    VersionCommandClassGet v => [new VersionCommandClassReport(v.RequestedCc, v.RequestedCc == AcmeBlind.LampCc ? (byte)3 : (byte)1)],
                    ManufacturerSpecificGet => [new ManufacturerSpecificReport(AcmeBlind.Manufacturer, 1, product)],
                    BinarySwitchGet => [new BinarySwitchReport(false)],
                    _ => [],
                };
            },
        };
    }

    private static byte[] LastFrame(MockNode mock, byte cc)
    {
        lock (mock.Frames) return mock.Frames.Last(f => f[0] == cc);
    }

    [Fact]
    public async Task A_device_lib_adds_values_that_work_like_any_other()
    {
        await using var rig = await StartAsync([AcmeBlind.Device]);
        var mock = rig.Network.Add(Blind(5));
        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
        var node = rig.Driver.Nodes[5];

        // The interview read all three kinds, next to the standard values.
        Assert.Equal(20, node.GetValue(AcmeBlind.Tilt));
        Assert.Equal(2, node.GetValue(AcmeBlind.Mode));
        Assert.Equal(false, node.GetValue(AcmeBlind.Lamp));
        Assert.Equal(false, node.GetValue(BinarySwitchCc.CurrentValue()));
        Assert.True(node.GetMetadata(AcmeBlind.Tilt)!.Writeable);
        Assert.Equal(3, node.GetVersion(AcmeBlind.LampCc));

        (await rig.Driver.SetValueAsync(5, AcmeBlind.Tilt, 45)).ThrowIfFailure();
        Assert.Equal([0x25, 0x10, 45], LastFrame(mock, 0x25));
        Assert.Equal(45, (await rig.Driver.PollValueAsync(5, AcmeBlind.Tilt)).ValueOrThrow());

        (await rig.Driver.SetValueAsync(5, AcmeBlind.Mode, 3)).ThrowIfFailure();
        Assert.Equal(3, (await rig.Driver.PollValueAsync(5, AcmeBlind.Mode)).ValueOrThrow());

        (await rig.Driver.SetValueAsync(5, AcmeBlind.Lamp, true)).ThrowIfFailure();
        Assert.Equal(true, (await rig.Driver.PollValueAsync(5, AcmeBlind.Lamp)).ValueOrThrow());

        // Another way to do a standard thing.
        (await rig.Driver.SetValueAsync(5, BinarySwitchCc.TargetValue(), true)).ThrowIfFailure();
        Assert.Equal([0x25, 0x01, 0x63], LastFrame(mock, 0x25));
    }

    [Fact]
    public async Task Other_devices_keep_the_standard_definition()
    {
        await using var rig = await StartAsync([AcmeBlind.Device]);
        rig.Network.Add(Blind(5));
        var other = rig.Network.Add(Blind(6, product: 2));
        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
        (await rig.Driver.InterviewNodeAsync(6)).ThrowIfFailure();
        var node = rig.Driver.Nodes[6];

        Assert.Null(node.Device);
        Assert.Null(node.GetValue(AcmeBlind.Tilt));
        Assert.Same(BinarySwitchCc.Definition, node.DefinitionOf(CommandClasses.BinarySwitch));
        Assert.True((await rig.Driver.SetValueAsync(6, AcmeBlind.Lamp, true)).IsFailure);
        (await rig.Driver.SetValueAsync(6, BinarySwitchCc.TargetValue(), true)).ThrowIfFailure();
        Assert.Equal(0xFF, LastFrame(other, 0x25)[2]);

        // In a group each node gets its own bytes.
        var sent = (await rig.Driver.SetGroupValueAsync(rig.Driver.GetMulticastGroup([5, 6]).ValueOrThrow(), BinarySwitchCc.TargetValue(), true)).ValueOrThrow();
        Assert.Equal(2, sent.Nodes.Count);
        Assert.Equal(0xFF, LastFrame(other, 0x25)[2]);
    }

    [Fact]
    public async Task Raw_commands_can_be_sent_to_any_device_and_wait_for_an_answer()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(Blind(5));
        var answer = (await rig.Driver.SendCommandAsync(new RawCommand(CommandClasses.BinarySwitch, 0x11, reportCommand: 0x12) { NodeId = 5 })).ValueOrThrow();
        Assert.Equal([0x25, 0x12, 20], answer!.ReceivedBytes.ToArray());
        Assert.IsType<UnknownCommand>(answer);
    }

    [Fact]
    public async Task A_supervised_command_that_only_the_device_lib_knows_is_confirmed()
    {
        await using var rig = await StartAsync([AcmeBlind.Device]);
        var mock = rig.Network.Add(Blind(5));
        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();

        mock.Send(new SupervisionGet(7, new RawCommand(AcmeBlind.LampCc, 0x03, new byte[] { 1 })));
        await WaitUntilAsync(() => { lock (mock.Received) return mock.Received.OfType<SupervisionReport>().Any(); });
        lock (mock.Received) Assert.Equal(SupervisionStatus.Success, mock.Received.OfType<SupervisionReport>().Single().Status);
        Assert.Equal(true, rig.Driver.Nodes[5].GetValue(AcmeBlind.Lamp));
    }

    private sealed class Faulty : DeviceHandler
    {
        public int Asked;

        public override CcDefinition? GetDefinition(CommandClasses cc)
        {
            if (cc == CommandClasses.Supervision) Assert.Fail("must not be asked");
            if (cc == CommandClasses.ManufacturerProprietary) return BinarySwitchCc.Definition; // the wrong class
            if (cc == AcmeBlind.LampCc)
            {
                Interlocked.Increment(ref Asked);
                throw new InvalidOperationException("broken");
            }
            return cc != CommandClasses.BinarySwitch ? null : BinarySwitchCc.Definition.WithCommands(new Dictionary<byte, CcParser>
            {
                [0x12] = (_, _) => throw new NullReferenceException(),
            }) with
            {
                NeverSecure = true,
                SetValue = (_, _, _) => throw new NullReferenceException("oops"),
                PollValue = _ => throw new NullReferenceException(),
                CurrentValueFor = _ => throw new NullReferenceException(),
            };
        }
    }

    [Fact]
    public async Task A_faulty_device_lib_does_not_break_the_driver()
    {
        await using var rig = await StartAsync([new("Faulty", [new DeviceMatch(AcmeBlind.Manufacturer)], () => new Faulty())]);
        var mock = rig.Network.Add(Blind(5));
        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
        var node = rig.Driver.Nodes[5];

        Assert.Equal(false, node.GetValue(BinarySwitchCc.CurrentValue()));
        Assert.Same(ManufacturerProprietaryCc.Definition, node.DefinitionOf(CommandClasses.ManufacturerProprietary));
        Assert.Null(node.DefinitionOf(AcmeBlind.LampCc));
        Assert.Null(node.DefinitionOf(AcmeBlind.LampCc));
        Assert.Equal(1, node.GetDevice<Faulty>()!.Asked);
        Assert.NotNull(node.DefinitionOf(CommandClasses.Supervision));

        var set = await rig.Driver.SetValueAsync(5, BinarySwitchCc.TargetValue(), true);
        Assert.Contains("oops", set.Error!.Message);
        Assert.True((await rig.Driver.PollValueAsync(5, BinarySwitchCc.TargetValue())).IsFailure);

        // The bad parser drops its command; the next one is read.
        mock.Send(new TiltReport(1));
        mock.Send(new BinarySwitchReport(true));
        await WaitUntilAsync(() => node.GetValue(BinarySwitchCc.CurrentValue()) is true);
    }

    [Theory]
    [InlineData(CommandClasses.Security)]
    [InlineData(CommandClasses.Security2)]
    [InlineData(CommandClasses.Supervision)]
    [InlineData(CommandClasses.MultiChannel)]
    [InlineData(CommandClasses.MultiCommand)]
    [InlineData(CommandClasses.TransportService)]
    [InlineData(CommandClasses.CRC16Encapsulation)]
    public void Security_and_wrappers_cannot_be_overridden(CommandClasses cc)
    {
        Assert.False(CcRegistry.CanBeOverridden(cc));
        var context = new CcContext { GetDefinition = (_, c) => BinarySwitchCc.Definition with { CommandClass = c } };
        Assert.Same(CcRegistry.Get(cc), CcRegistry.Get(cc, 5, context));
    }

    [Fact]
    public async Task A_device_cannot_turn_encryption_off()
    {
        var key = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        await using var rig = await StartAsync([new("Plain", [new DeviceMatch(AcmeBlind.Manufacturer)], () => new PlainSwitch())]);
        rig.Driver.UseNetworkKeys(new Dictionary<SecurityClass, byte[]> { [SecurityClass.S2Unauthenticated] = key }, new Dictionary<SecurityClass, byte[]>());
        var mock = rig.Network.Add(new MockNode(5, new Dictionary<SecurityClass, byte[]> { [SecurityClass.S2Unauthenticated] = key }, SecurityClass.S2Unauthenticated));
        var node = rig.Driver.GetOrAddNode(5);
        node.SetSecurityClass(SecurityClass.S2Unauthenticated, true);
        foreach (var (id, value) in new (ValueId, int)[] { (ManufacturerSpecificCc.ManufacturerId, AcmeBlind.Manufacturer), (ManufacturerSpecificCc.ProductType, 1), (ManufacturerSpecificCc.ProductId, 1) })
            node.SetValue(id, value);
        rig.Driver.AttachDevice(node);
        Assert.True(node.DefinitionOf(CommandClasses.BinarySwitch)!.NeverSecure);

        (await rig.Driver.SendCommandAsync(new BinarySwitchSet(true) { NodeId = 5 })).ThrowIfFailure();
        lock (mock.Frames) Assert.DoesNotContain(mock.Frames, f => f[0] == 0x25);
        lock (mock.Received) Assert.Contains(mock.Received, c => c is BinarySwitchSet);
    }

    private sealed class PlainSwitch : DeviceHandler
    {
        public override CcDefinition? GetDefinition(CommandClasses cc) =>
            cc == CommandClasses.BinarySwitch ? BinarySwitchCc.Definition with { NeverSecure = true } : null;
    }

    private sealed class LampFeature(DeviceFeatureConfig config) : DeviceFeature(config)
    {
        public override CcDefinition? GetDefinition(CommandClasses cc) => cc == AcmeBlind.LampCc ? new AcmeBlind().GetDefinition(cc) : null;

        public sealed class Type : IDeviceFeatureType
        {
            public string Name => "acmeLamp";
            public IEnumerable<FeatureMessage> Validate(JsonElement settings) => [];
            public DeviceFeature Create(DeviceFeatureConfig config) => new LampFeature(config);
        }
    }

    [Fact]
    public async Task A_device_file_gets_a_definition_through_a_feature()
    {
        FeatureRegistry.Register(new LampFeature.Type());
        var root = Directory.CreateTempSubdirectory("clzwave-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "acme"));
            File.WriteAllText(Path.Combine(root, "acme", "blind.json"), """
                { "id": "acme/blind", "manufacturer": "Acme", "name": "Blind",
                  "match": [ { "manufacturerId": 32752, "productType": 1, "productId": 1 } ],
                  "features": [ { "type": "acmeLamp", "id": "lamp" } ] }
                """);
            var repository = DeviceRepository.Load(root);
            Assert.True(repository.Errors.Count == 0, string.Join("\n", repository.Errors));
            await using var rig = await StartAsync(repository: repository);
            rig.Network.Add(Blind(5));
            (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
            Assert.IsType<DeviceFileHandler>(rig.Driver.Nodes[5].Device);
            Assert.Equal(false, rig.Driver.Nodes[5].GetValue(AcmeBlind.Lamp));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
