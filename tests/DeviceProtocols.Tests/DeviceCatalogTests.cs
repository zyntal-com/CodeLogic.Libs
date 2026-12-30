using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>Every Z-Wave product of CL.DeviceProtocols.Catalog: over two thousand, most of them made from the zwave-js database.</summary>
public class DeviceCatalogTests
{
    private static readonly Lazy<IReadOnlyList<Device>> All = new(() => [.. Entries!.Select(e => e.Create())]);

    private static IReadOnlyList<DeviceEntry> Entries { get; } = [.. CL.DeviceProtocols.Catalog.Catalog.All.Where(e => e.Speaks(ProtocolNames.ZWave))];

    /// <summary>One of each, without a node.</summary>
    public static IReadOnlyList<Device> Devices => All.Value;

    [Fact]
    public void Every_product_says_what_it_is()
    {
        Assert.True(Devices.Count > 2300, $"{Devices.Count}");
        Assert.All(Devices, d =>
        {
            Assert.StartsWith("CL.DeviceProtocols.Catalog.", d.GetType().Namespace);
            Assert.False(string.IsNullOrWhiteSpace(d.Info.Manufacturer));
            Assert.False(string.IsNullOrWhiteSpace(d.Info.Name));
            Assert.NotEqual(DeviceClassStatus.Unknown, d.Info.Status);
            Assert.StartsWith("https://github.com/zwave-js/", d.Info.Source!.Url);
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*/[a-z0-9]+(-[a-z0-9]+)*$", d.Info.Id);
        });
        Assert.Equal(Entries.Select(e => e.Id), Devices.Select(d => d.Info.Id)); // the catalogue and the class say the same
        Assert.Equal(Entries.Select(e => e.Name), Devices.Select(d => d.Info.FullName));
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
                if (s.Addresses[0] is not ZWaveParameter p) continue;
                Assert.InRange(p.Size, 1, 4);
                // Some manuals mix up signed and unsigned, so either will do.
                var (lo, hi) = (ZWaveParameter.RangeOf(p.Size, false).Min, ZWaveParameter.RangeOf(p.Size, true).Max);
                foreach (var n in new[] { s.Min, s.Max, s.Default }.OfType<long>().Concat(s.Options.Keys))
                    Assert.True(n >= lo && n <= hi, $"{d.Info.Id} {s}: {n} does not fit in {p.Size} byte(s)");
            }
        }
    }

    /// <summary>A product with several classes: which one it is must follow from the firmware.</summary>
    [Fact]
    public void Only_one_class_goes_with_a_product_and_its_firmware()
    {
        static ZWaveConnection Of(DeviceEntry e) => Assert.Single(e.Connections.OfType<ZWaveConnection>());
        foreach (var product in Entries.SelectMany(e => Of(e).Products.Select(m => (Match: m, Entry: e))).GroupBy(x => x.Match).Where(g => g.Count() > 1))
        {
            var all = product.Select(p => p.Entry).ToList();
            foreach (var firmware in all.SelectMany(e => new[] { Of(e).FirmwareMin ?? new Version(0, 0), Of(e).FirmwareMax ?? new Version(255, 255) }).Distinct())
            {
                var fitting = all.Where(e => Of(e).MatchesFirmware(firmware)).ToList();
                Assert.True(fitting.Count <= 1 || fitting.Count(e => e.IsPreferred) == 1, $"{product.Key} {firmware}: {string.Join(", ", fitting.Select(e => e.Name))}");
            }
        }
    }

    /// <summary>Every class on a node of its own: attaching, settings, contracts, functions, guides and the JSON must work.</summary>
    [Fact]
    public async Task Every_product_works_on_a_node()
    {
        var root = Path.Combine(Path.GetTempPath(), $"deviceprotocols-catalog-{Guid.NewGuid():N}");
        await using var network = NetworkFactory.Create(root);
        await using var rig = await StartAsync(owner: network);
        ushort id = 1;
        var problems = new List<string>();
        foreach (var definition in Entries)
        {
            id = id >= 230 ? (ushort)2 : (ushort)(id + 1);
            var node = new ZWaveNode(id) { DeviceClass = new DeviceClass(0x04, 0x11, 0x01) };
            foreach (var cc in new[] { CommandClasses.MultilevelSwitch, CommandClasses.Configuration, CommandClasses.CentralScene, CommandClasses.Battery })
                node.SetCc(cc, new CcSupport(true, Version: 1));
            var connection = definition.Connections.OfType<ZWaveConnection>().Single();
            var m = connection.Products[0];
            node.SetValue(ManufacturerSpecificCc.ManufacturerId, (int)m.ManufacturerId);
            node.SetValue(ManufacturerSpecificCc.ProductType, (int)(m.ProductType ?? 0));
            node.SetValue(ManufacturerSpecificCc.ProductId, (int)(m.ProductId ?? 0));
            var firmware = connection.FirmwareMin ?? connection.FirmwareMax ?? new Version(1, 5);
            // As a device tells it: two numbers in the Version report, and the patch number only in its application version.
            node.SetValue(new ValueId(CommandClasses.Version, 0, "firmwareVersions"), new[] { firmware.ToString(2) });
            if (firmware.Build >= 0) node.SetValue(new ValueId(CommandClasses.Version, 0, "applicationVersion"), firmware.ToString(3));
            node.InterviewStage = InterviewStage.Complete;
            try
            {
                rig.Driver.AttachDevice(node);
                if (node.Link is not { Entry: { } entry } link) { problems.Add($"{definition.Name}: not attached"); continue; }
                var device = link.Device;
                if (entry != definition && !entry.IsPreferred) problems.Add($"{definition.Name}: is {entry.Name}");
                if (!link.Part.Quirks.Removes(CommandClasses.MultilevelSwitch, 0) && device.Functions.Find("setLevel") is null) problems.Add($"{definition.Name}: no setLevel");
                if (device.Guides.Find("setup") is null || device.Guides.Count < device.Functions.Count) problems.Add($"{definition.Name}: no guides");
                if (DeviceJson.Describe(device).ToJsonString().Length < 100) problems.Add($"{definition.Name}: no JSON");
            }
            catch (Exception ex) { problems.Add($"{definition.Name}: {ex.Message}"); }
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void Manuals_and_instructions_are_there()
    {
        var zen72 = Devices.Single(d => d.Info.Id == "zooz/zen72").Info;
        Assert.StartsWith("https://", zen72.Links.Manual);
        Assert.StartsWith("Tap the upper paddle 3 times", zen72.Instructions.Add);
        Assert.Equal(["Upper Paddle", "Lower Paddle", "Remote Switch"], zen72.Buttons.Select(b => b.Label));
        Assert.True(Devices.Count(d => d.Info.Links.Manual is not null) > 1000);
        Assert.True(Devices.Count(d => d.Info.Instructions.Reset is not null) > 1000);
    }
}
