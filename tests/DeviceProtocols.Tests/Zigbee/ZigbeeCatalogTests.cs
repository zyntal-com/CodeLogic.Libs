using System.Diagnostics;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Logging;

namespace DeviceProtocols.Tests.Zigbee;

/// <summary>Tests that keep every processor busy: they run alone, because others wait for answers with short times.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeavyTests
{
    public const string Name = "Heavy";
}

/// <summary>Every Zigbee product of CL.DeviceProtocols.Catalog, and that the catalogue with all protocols fits together.</summary>
[Collection(HeavyTests.Name)]
public class ZigbeeCatalogTests
{
    private static readonly Lazy<IReadOnlyList<(DeviceEntry Entry, Device Device)>> Made = new(() => [.. Entries!.Select(e => (e, e.Create()))]);
    private static IReadOnlyList<DeviceEntry> Entries { get; } = [.. Catalog.All.Where(e => e.Speaks(ProtocolNames.Zigbee))];

    [Fact]
    public void Every_product_says_what_it_is_and_where_it_comes_from()
    {
        Assert.True(Entries.Count > 5600, $"{Entries.Count}");
        Assert.All(Made.Value, x =>
        {
            var info = x.Device.Info;
            Assert.Equal((x.Entry.Id, x.Entry.Name), (info.Id, info.FullName));
            Assert.False(string.IsNullOrWhiteSpace(info.Description));
            Assert.NotNull(info.Category);
            Assert.NotEqual(DeviceClassStatus.Unknown, info.Status);
            Assert.StartsWith("https://github.com/", info.Source!.Url);
            Assert.NotNull(info.Source.License);
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*/[a-z0-9]+(-[a-z0-9]+)*$", info.Id);
        });
    }

    [Fact]
    public void Ids_are_there_once_whatever_the_protocol()
    {
        Assert.Empty(Catalog.All.GroupBy(e => e.Id).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Equal(Entries.Count, Made.Value.Select(x => x.Device.GetType()).Distinct().Count());
    }

    [Fact]
    public void Settings_fit_their_places()
    {
        Assert.All(Made.Value, x =>
        {
            foreach (var s in x.Device.Settings.Defined)
            {
                Assert.False(string.IsNullOrWhiteSpace(s.Label), $"{x.Entry.Id} {s.Name}");
                Assert.True(!s.OnlyOptions || s.Options.Count > 0, $"{x.Entry.Id} {s} has no options");
                Assert.True(s.Min is null || s.Max is null || s.Min <= s.Max, $"{x.Entry.Id} {s}: {s.Min} to {s.Max}");
                if (s.Addresses[0].Range is not { } fits) continue;
                foreach (var n in new[] { s.Min, s.Max }.OfType<long>().Concat(s.Options.Keys)) Assert.True(n >= fits.Min - 1 && n <= fits.Max, $"{x.Entry.Id} {s}: {n} does not fit in {s.Addresses[0]}");
            }
        });
    }

    private static ZigbeeNode Node(ZigbeeMatch m, int number)
    {
        var start = m.AddressStart is { } a ? Convert.ToUInt64(a[2..].PadRight(16, '0'), 16) : 0x0011220000000000;
        return new ZigbeeNode(new IeeeAddress(start + (ulong)number + 1), (ushort)(number + 1))
        {
            Kind = m.Kind ?? NodeKind.Router, ManufacturerCode = m.ManufacturerCode ?? 0x1111, IsReady = true,
            Product = new() { Model = m.Model, Manufacturer = m.Manufacturer, PowerSource = m.PowerSource, ApplicationVersion = m.ApplicationVersion, StackVersion = m.StackVersion, HardwareVersion = m.HardwareVersion, ZclVersion = m.ZclVersion, DateCode = m.DateCode, SoftwareBuild = m.SoftwareBuild },
            Endpoints = m.Endpoints is { } all ? [.. all.Select(e => new ZigbeeEndpoint(e.Id) { ProfileId = e.ProfileId ?? 260, DeviceId = e.DeviceId ?? 0, Inputs = e.Inputs ?? [], Outputs = e.Outputs ?? [] })]
                : [.. Enumerable.Range(1, 4).Select(i => new ZigbeeEndpoint((byte)i) { ProfileId = 260, DeviceId = 0x0100, Inputs = [0, 1, 3, 6, 8, 0x0102, 0x0201, 0x0300, 0x0402, 0x0405, 0x0500, 0x0702, 0x0B04, 0xEF00, 0xFCC0], Outputs = [] })],
        };
    }

    /// <summary>A device that says what the catalogue asks for is that product. For some, several entries fit, and then another one can be better.</summary>
    [Fact]
    public void Products_are_recognised()
    {
        var products = new ZigbeeProducts(Entries);
        var types = Made.Value.ToDictionary(x => x.Entry.Id, x => x.Device.GetType());
        var (n, others) = (0, new List<string>());
        var clock = Stopwatch.StartNew();
        foreach (var e in Entries)
            foreach (var m in e.Connections.OfType<ZigbeeConnection>().SelectMany(c => c.Products))
            {
                n++;
                var found = products.Find(Node(m, n % 60000));
                Assert.True(found is not null, $"{e.Id}: {m}");
                // Another name of the same product, which says more exactly what it is.
                if (found != e && !types[found.Id].IsSubclassOf(types[e.Id])) others.Add($"{e.Id} {m.Model}/{m.Manufacturer} is {found.Id}");
            }
        Assert.True(n > 8500, $"{n}");
        Assert.True(others.Count < 120, $"{others.Count} of {n}:\n{string.Join('\n', others.Take(80))}");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"{clock.Elapsed}");
    }

    /// <summary>Everything of every product can be looked at, also before a single value is known.</summary>
    [Fact]
    public async Task Every_product_works_in_a_network()
    {
        await using var rig = await new ZigbeeRig { Options = o => o.UseCache = false }.StartAsync();
        var count = 0;
        Parallel.ForEach(Made.Value, x =>
        {
            var (entry, n) = (x.Entry, Interlocked.Increment(ref count));
            var link = new ZigbeeLink(rig.Network, rig.Network.Driver!, Node(entry.Connections.OfType<ZigbeeConnection>().First().Products[0], n), entry, entry.Create());
            var d = link.Device;
            try { _ = d.Functions.Count; } catch (Exception ex) { Assert.Fail($"{entry.Id}: {ex.Message}"); }
            Assert.Equal(d.Settings.Count(), d.Settings.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.True(d.States.All(s => s.Name.Length > 0 && s.Label.Length > 0), entry.Id);
            Assert.NotNull(d.Functions.Select(f => f.Label).ToList());
            Assert.NotNull(DeviceJson.Describe(d));
        });
        Assert.Equal(Made.Value.Count, count);
    }
}
