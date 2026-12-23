using CL.Domotics.Protocols.ZWave;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CL.Domotics.Protocols.ZWave.Nodes;
using static Domotics.Tests.DeviceHandlerTests;

namespace Domotics.Tests;

/// <summary>Every product of CL.Domotics.Devices: over two thousand, most of them made from the zwave-js database.</summary>
public class DeviceCatalogTests
{
    private static readonly Lazy<IReadOnlyList<Device>> All = new(() => [.. ZWaveDevices.All.Select(d => (Device)d.Create())]);

    /// <summary>One of each, without a node.</summary>
    public static IReadOnlyList<Device> Devices => All.Value;

    [Fact]
    public void Every_product_says_what_it_is()
    {
        Assert.True(Devices.Count > 2300, $"{Devices.Count}");
        Assert.All(Devices, d =>
        {
            Assert.StartsWith("CL.Domotics.Devices.", d.GetType().Namespace);
            Assert.False(string.IsNullOrWhiteSpace(d.Info.Manufacturer));
            Assert.False(string.IsNullOrWhiteSpace(d.Info.Name));
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*/[a-z0-9]+(-[a-z0-9]+)*$", d.Info.Id);
        });
        Assert.Equal(Devices.Count, Devices.Select(d => d.Info.Id).Distinct().Count());
        Assert.Equal(Devices.Count, Devices.Select(d => d.GetType()).Distinct().Count());
    }

    [Fact]
    public void Settings_fit_their_parameters()
    {
        foreach (var d in Devices)
        {
            foreach (var s in d.Settings.Defined)
            {
                Assert.False(string.IsNullOrWhiteSpace(s.Label), $"{d.Info.Id} {s.Name}");
                Assert.True(!s.OnlyOptions || s.Options.Count > 0, $"{d.Info.Id} {s} has no options");
                if (s.Parameter is null) continue;
                Assert.InRange(s.Size, 1, 4);
                // Some manuals mix up signed and unsigned, so either will do.
                var (lo, hi) = (DeviceSetting.RangeOf(s.Size, false).Min, DeviceSetting.RangeOf(s.Size, true).Max);
                foreach (var n in new[] { s.Min, s.Max, s.Default }.OfType<long>().Concat(s.Options.Keys))
                    Assert.True(n >= lo && n <= hi, $"{d.Info.Id} {s}: {n} does not fit in {s.Size} byte(s)");
            }
        }
    }

    /// <summary>A product with several classes: which one it is must follow from the firmware.</summary>
    [Fact]
    public void Only_one_class_goes_with_a_product_and_its_firmware()
    {
        foreach (var product in ZWaveDevices.All.SelectMany(d => d.Devices.Select(m => (Match: m, Definition: d))).GroupBy(x => x.Match).Where(g => g.Count() > 1))
        {
            var all = product.Select(p => p.Definition).ToList();
            foreach (var firmware in all.SelectMany(d => new[] { d.FirmwareMin ?? new Version(0, 0), d.FirmwareMax ?? new Version(255, 255) }).Distinct())
            {
                var fitting = all.Where(d => d.MatchesFirmware(firmware)).ToList();
                Assert.True(fitting.Count <= 1 || fitting.Count(d => d.IsPreferred) == 1, $"{product.Key} {firmware}: {string.Join(", ", fitting.Select(d => d.Name))}");
            }
        }
    }

    /// <summary>Every class on a node of its own: attaching, settings, contracts, functions, views and the JSON must work.</summary>
    [Fact]
    public async Task Every_product_works_on_a_node()
    {
        await using var rig = await StartAsync();
        ushort id = 1;
        var problems = new List<string>();
        foreach (var definition in ZWaveDevices.All)
        {
            id = id >= 230 ? (ushort)2 : (ushort)(id + 1);
            var node = new ZWaveNode(id) { DeviceClass = new DeviceClass(0x04, 0x11, 0x01) };
            foreach (var cc in new[] { CommandClasses.MultilevelSwitch, CommandClasses.Configuration, CommandClasses.CentralScene, CommandClasses.Battery })
                node.SetCc(cc, new CcSupport(true, Version: 1));
            var m = definition.Devices[0];
            node.SetValue(ManufacturerSpecificCc.ManufacturerId, (int)m.ManufacturerId);
            node.SetValue(ManufacturerSpecificCc.ProductType, (int)(m.ProductType ?? 0));
            node.SetValue(ManufacturerSpecificCc.ProductId, (int)(m.ProductId ?? 0));
            var firmware = definition.FirmwareMin ?? definition.FirmwareMax ?? new Version(1, 5);
            // As a device tells it: two numbers in the Version report, and the patch number only in its application version.
            node.SetValue(new ValueId(CommandClasses.Version, 0, "firmwareVersions"), new[] { firmware.ToString(2) });
            if (firmware.Build >= 0) node.SetValue(new ValueId(CommandClasses.Version, 0, "applicationVersion"), firmware.ToString(3));
            node.InterviewStage = InterviewStage.Complete;
            try
            {
                rig.Driver.AttachDevice(node);
                if (node.Device is not Device device) { problems.Add($"{definition.Name}: not attached"); continue; }
                if (device.Definition != definition && !device.Definition.IsPreferred) problems.Add($"{definition.Name}: is {device.Definition.Name}");
                var view = ViewBuilder.Build(device);
                var shown = view.Views.SelectMany(v => v.Widgets).Count(w => w.Type == WidgetType.Parameter);
                if (shown == 0 && device.Settings.Any(s => s.Parameter is not null && !s.IsHidden) && device.Views.Count == 0) problems.Add($"{definition.Name}: no settings in the view");
                if (!device.Quirks.Removes(CommandClasses.MultilevelSwitch, 0) && device.Functions.Find("setLevel") is null) problems.Add($"{definition.Name}: no setLevel");
                if (new DevicesDescription(default, "x", [DeviceDescription.Of(device)]).ToJson().Length < 100) problems.Add($"{definition.Name}: no JSON");
            }
            catch (Exception ex) { problems.Add($"{definition.Name}: {ex.Message}"); }
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void Manuals_and_instructions_are_there()
    {
        var zen72 = Devices.Single(d => d.Info.Id == "zooz/zen72").Info;
        Assert.StartsWith("https://", zen72.Manual);
        Assert.StartsWith("Tap the upper paddle 3 times", zen72.Instructions.Inclusion);
        Assert.Equal(["Upper Paddle", "Lower Paddle", "Remote Switch"], zen72.Buttons.Select(b => b.Label));
        Assert.True(Devices.Count(d => d.Info.Manual is not null) > 1000);
        Assert.True(Devices.Count(d => d.Info.Instructions.Reset is not null) > 1000);
    }
}
