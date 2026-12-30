using CL.DeviceProtocols;

namespace DeviceProtocols.Tests.Common;

/// <summary>Devices, settings, functions, names and states, without any real protocol.</summary>
public sealed class DeviceModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "deviceprotocols-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private MadeUpNetwork Network() => new(new NetworkSetup("Home", _folder));

    [Fact]
    public void A_product_in_a_catalogue_tells_about_itself()
    {
        var lamp = MadeUpLamp.Entry.Create();
        Assert.False(lamp.IsLinked);
        Assert.Equal(("acme/lamp", "Acme Lamp", "https://example.com"), (lamp.Info.Id, lamp.Name, lamp.Info.Vendor!.Homepage));
        Assert.Equal(3, lamp.Settings.Count());
        Assert.Equal(["blink"], lamp.Functions.Select(f => f.Name));
        Assert.Throws<InvalidOperationException>(() => lamp.Link);
        Assert.True(MadeUpLamp.Entry.Speaks("madeup"));
    }

    [Fact]
    public async Task Settings_are_checked_the_same_way_for_every_protocol()
    {
        var lamp = new MadeUpLamp();
        var link = Network().Add("1", lamp);
        Assert.True((await lamp.Settings.PowerCut.SetAsync("on")).IsSuccess);
        Assert.Equal((1, "On"), (lamp.Settings.PowerCut.Value, lamp.Settings.PowerCut.Text));
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await lamp.Settings.PowerCut.SetAsync(2)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await lamp.Settings["speed"].SetAsync(11)).Error!.Code);
        Assert.Single(link.Written);
        Assert.False(lamp.Settings.Speed.IsAsRecommended);
        Assert.True(Assert.Single(await lamp.ApplyRecommendedAsync()).Result.IsSuccess);
        Assert.True(lamp.Settings.Speed.IsAsRecommended);
        Assert.Empty(await lamp.ApplyRecommendedAsync());
    }

    [Fact]
    public async Task Settings_and_texts_follow_the_version()
    {
        var lamp = new MadeUpLamp();
        var link = Network().Add("1", lamp);
        Assert.Equal("The old lamp", lamp.Info.Description);
        Assert.Null(lamp.Settings.Find("Fancy"));
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await lamp.Settings.Fancy.SetAsync(1)).Error!.Code);
        link.Version = new Version(2, 1);
        Assert.Equal("The new lamp", lamp.Info.Description);
        Assert.True((await lamp.Settings["fancy"].SetAsync(1)).IsSuccess);
    }

    [Fact]
    public async Task Functions_check_their_arguments()
    {
        var lamp = new MadeUpLamp();
        Network().Add("1", lamp);
        Assert.Equal(DeviceProtocolsErrors.FunctionNotFound, (await lamp.RunAsync("fly")).Error!.Code);
        Assert.Equal(("times", DeviceProtocolsErrors.Invalid), ((await lamp.RunAsync("blink")).Error!.Details, (await lamp.RunAsync("blink", new() { ["times"] = 6 })).Error!.Code));
        Assert.Equal("It blinked 2 times.", (await lamp.RunAsync("Blink", new() { ["times"] = "2" })).Value!.Message);
    }

    [Fact]
    public async Task Outputs_are_switched_one_by_one_and_tell_their_state()
    {
        var device = new UnknownDevice();
        var network = Network();
        var link = network.Add("1", device);
        link.Can.AddRange([new MadeUpSwitch(link), new MadeUpSwitch(link, 1), new MadeUpSwitch(link, 2)]);
        List<(byte, object?)> changes = [];
        device.StateChanged += e => changes.Add((e.State.Endpoint, e.State.Value));
        Assert.Equal([1, 2], device.Capabilities.Select(c => (int)c.Endpoint)); // the device itself does the same as its outputs
        Assert.Equal(2, (await network.RunForAllAsync(null, "turnOn")).Count);
        Assert.Equal([(1, true), (2, true)], changes);
        Assert.Equal(2, network.Summary().Single().Active);
    }

    [Fact]
    public async Task Names_and_places_survive_and_are_unique_to_find()
    {
        var network = Network();
        var (a, b) = (new MadeUpLamp(), new MadeUpLamp());
        network.Add("1", a);
        network.Add("2", b);
        var kitchen = (await network.Objects.AddAsync("Kitchen")).Value!;
        Assert.True((await a.RenameAsync("Lamp")).IsSuccess);
        Assert.True((await b.RenameAsync("Lamp")).IsSuccess);
        Assert.True((await b.MoveAsync(kitchen)).IsSuccess);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await a.RenameAsync("a/b")).Error!.Code);
        Assert.Same(b, network.Find("kitchen/lamp").Value);
        Assert.Same(a, network.Find("Home/1").Value);
        Assert.Same(b, network.Find("2").Value);
        Assert.Equal(DeviceProtocolsErrors.DeviceNotFound, network.Find("Radio").Error!.Code);
        Assert.Equal([b], network.DevicesIn(kitchen));

        var again = Network();
        var c = new MadeUpLamp();
        again.Add("2", c);
        again.Reload();
        Assert.Equal("Lamp", c.Name);
    }
}
