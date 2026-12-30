using CL.DeviceProtocols.Catalog.Fibaro;
using CL.DeviceProtocols.Catalog.Wintop;
using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>The format of products, with one of each kind: written by hand, generated, and not in the catalogue. All in a simulated Z-Wave network.</summary>
public sealed class ThreeProductsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"deviceprotocols-three-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static async Task<GuideStep> Until(GuideRun run, Func<GuideStep, bool> when)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var step = run.Step;
        while (!when(step))
        {
            Assert.False(run.IsFinished, $"It ended with: {step.Outcome} {step.Text} {step.Error}");
            step = await run.WaitForChangeAsync(step.Revision, limit.Token);
        }
        return step;
    }

    [Fact]
    public async Task Wintop_keypad_learns_a_tag_step_by_step()
    {
        await using var network = NetworkFactory.Create(_root);
        await using var rig = await StartAsync(owner: network);
        var memory = new Dictionary<int, (UserIdStatus Status, byte[] Code)>();
        var mock = rig.Network.Add(Keypad(7, memory)); // slot 2 is in use
        await InterviewSleepingAsync(rig, mock);
        var keypad = Assert.IsType<MiniKeypadRfid>(rig.Driver.Nodes[7].Device);
        Assert.Equal(("Wintop", DeviceCategory.Security, PowerSource.Battery), (keypad.Info.Manufacturer, keypad.Info.Category, keypad.Info.Power));

        var run = keypad.Guides.Start("learn").ValueOrThrow();
        var step = await Until(run, s => s.Text.Key == "wintop.learn.slot");
        Assert.Equal("2 (in use)", step.Fields[0].Options[2]);
        Assert.Equal(1, step.Fields[0].Default);
        run.Answer(new() { ["slot"] = 3 }).ThrowIfFailure();

        step = await Until(run, s => s.Text.Key == "wintop.learn.read");
        Assert.Equal((GuideStepKind.Wait, true), (step.Kind, step.Until is not null));
        mock.Send(new UserCodeReport(0, UserIdStatus.Enabled, (byte[])[0x31, 0, 0, 0, 0, 0, 0, 0, 0, 0])); // Home, 1, Enter only wakes it: that is no code to learn
        await Task.Delay(200);
        Assert.Equal("wintop.learn.read", run.Step.Text.Key);
        mock.Send(new UserCodeReport(0, UserIdStatus.Enabled, Tag)); // Home and the tag
        await Until(run, s => s.Text.Key == "wintop.learn.store");
        Assert.Equal((null, Convert.ToHexString(Tag)), (keypad.Slots.LastUse!.Slot, keypad.Slots.LastUse.Text)); // the wake-up code did not count
        mock.WakeUp(); // Home, 1, Enter

        var end = await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((GuideOutcome.Done, 3), (end.Outcome, end.Data));
        Assert.Equal(Tag, memory[3].Code);
        Assert.True(keypad.Slots.Slots[2].IsUsed);
        Assert.Equal(3, keypad.Slots.LastUse!.Slot); // now it is known

        mock.Send(new CL.DeviceProtocols.Protocols.ZWave.Cc.Application.NotificationReport(0, 0, 6, 5, 0xFF, [2])); // Away and the tag in slot 2
        for (var i = 0; i < 100 && keypad.Slots.LastUse!.Slot != 2; i++) await Task.Delay(20);
        Assert.Equal((2, "Away", Convert.ToHexString(StoredTag)), (keypad.Slots.LastUse!.Slot, keypad.Slots.LastUse.Button, keypad.Slots.LastUse.Text));
        mock.Send(new UserCodeReport(0, UserIdStatus.Enabled, (byte[])[0x34, 0x37, 0x31, 0x31, 0, 0, 0, 0, 0, 0])); // typed: 4711
        for (var i = 0; i < 100 && keypad.Slots.LastUse!.Slot is not null; i++) await Task.Delay(20);
        Assert.Equal("4711", keypad.Slots.LastUse!.Typed);
        Assert.DoesNotContain(Convert.ToHexString(StoredTag), DeviceJson.Snapshot(keypad).ToJsonString(), StringComparison.Ordinal); // a secret stays out of what is written for others
    }

    [Fact]
    public async Task Fibaro_switch_comes_from_the_database_and_is_set_up_by_what_it_can_do()
    {
        await using var network = NetworkFactory.Create(_root);
        await using var rig = await StartAsync(owner: network);
        var on = false;
        var written = new Dictionary<int, long?>();
        var mock = rig.Network.Add(new MockNode(8)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch, CommandClasses.Configuration],
            Handler = cc =>
            {
                if (cc is BinarySwitchSet s) on = s.TargetValue;
                if (cc is ConfigurationSet c) written[c.Parameter] = c.Value;
                return cc switch
                {
                    ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x010F, 0x0203, 0x1000)],
                    BinarySwitchGet => [new BinarySwitchReport(on)],
                    ConfigurationGet g => [new ConfigurationReport(g.Parameter, 1, 1)],
                    _ => [],
                };
            },
        });
        mock.Context.GetSupportedVersion = (_, _, _) => 1;
        (await rig.Driver.InterviewNodeAsync(8)).ThrowIfFailure();
        var device = Assert.IsType<FGS223>(rig.Driver.Nodes[8].Device);
        Assert.Equal(("Fibaro", "https://www.fibaro.com", DeviceClassStatus.Generated), (device.Info.Manufacturer, device.Info.Vendor!.Homepage, device.Info.Status));

        var run = device.Guides.Start("setup").ValueOrThrow();
        await Until(run, s => s.Text.Key == "setup.name");
        run.Skip().ThrowIfFailure();
        var step = await Until(run, s => s.Text.Key == "setting.state_after_power_failure");
        Assert.Equal("What should it do when the power comes back after a power cut?", step.Text.Text);
        Assert.Equal(["Always off", "Previous state"], step.Fields[0].Options.Values);
        run.Answer(new() { ["value"] = 0 }).ThrowIfFailure();
        await Until(run, s => s.Text.Key == "try.switch");
        Assert.Equal(0, written[9]);
        run.Next().ThrowIfFailure();
        await Until(run, s => s.Text.Key == "try.switch.ask");
        Assert.False(on); // switched on, and back again
        lock (mock.Received) Assert.Equal([true, false], mock.Received.OfType<BinarySwitchSet>().Select(s => s.TargetValue));
        run.Answer(new() { ["choice"] = 0 }).ThrowIfFailure();
        Assert.Equal(GuideOutcome.Done, (await run.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
    }

    [Fact]
    public async Task A_product_that_nobody_knows_gets_the_same()
    {
        await using var network = NetworkFactory.Create(_root);
        await using var rig = await StartAsync(owner: network);
        rig.Network.Add(new MockNode(9)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x7777, 1, 1)],
                BinarySwitchGet => [new BinarySwitchReport(true)],
                _ => [],
            },
        });
        (await rig.Driver.InterviewNodeAsync(9)).ThrowIfFailure();
        var device = Assert.IsType<UnknownDevice>(rig.Driver.GetDevice(9).ValueOrThrow());
        Assert.Equal("Unknown device 0x7777:0x0001:0x0001", device.Info.Description);
        Assert.Equal(["setup", "read", "check", "turnOn", "turnOff"], device.Guides.Select(g => g.Name));

        var run = device.Guides.Start("setup").ValueOrThrow();
        await Until(run, s => s.Text.Key == "setup.name");
        run.Skip().ThrowIfFailure();
        await Until(run, s => s.Text.Key == "try.switch");
        run.Skip().ThrowIfFailure();
        Assert.Equal("Node 9 is ready.", (await run.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Text.Text);
    }
}
