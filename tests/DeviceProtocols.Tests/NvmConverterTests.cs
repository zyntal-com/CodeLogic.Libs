using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nvm;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

namespace DeviceProtocols.Tests;

/// <summary>
/// NVM images against those zwave-js makes (Vectors/nvm-vectors.json, written by gen-nvm-vectors.mjs from made-up contents),
/// and the rules of the migration. <see cref="NvmFixtureTests"/> checks real backups.
/// </summary>
public class NvmConverterTests
{
    private static readonly JsonArray Vectors =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "nvm-vectors.json")))!.AsArray();

    public static TheoryData<int> VectorIndexes => [.. Enumerable.Range(0, Vectors.Count)];

    private static NvmModel Model700(int vector) => NvmJson.Deserialize700(Vectors[vector]!["model700"]!.ToJsonString()).ValueOrThrow();
    private static Nvm500Model Model500(int vector) => NvmJson.Deserialize500(Vectors[vector]!["model500"]!.ToJsonString()).ValueOrThrow();

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data))[..24];

    // ── Same bytes as zwave-js ──────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(VectorIndexes))]
    public void Images_and_migrations_are_the_same_as_in_zwave_js(int vector)
    {
        var v = Vectors[vector]!;
        var images = new Dictionary<string, byte[]>();
        foreach (var (sdk, hash) in v["build700"]!.AsObject())
        {
            images[sdk] = NvmConverter.Write700(Model700(vector), sdk).ValueOrThrow();
            Assert.True((string?)hash == Hash(images[sdk]), $"700 series, SDK {sdk}");
        }
        foreach (var (protocol, hash) in v["build500"]!.AsObject())
        {
            images[protocol] = NvmConverter.Write500(Model500(vector), protocol).ValueOrThrow();
            Assert.True((string?)hash == Hash(images[protocol]), $"500 series, protocol {protocol}");
        }
        Assert.Equal(12, images.Count);
        foreach (var (name, hash) in v["migrate"]!.AsObject())
        {
            var parts = name.Split(" > ");
            var migrated = NvmConverter.Migrate(images[parts[0]], images[parts[1]]).ValueOrThrow();
            Assert.True((string?)hash == Hash(migrated), name);
        }
        Assert.Equal(12 * 12, v["migrate"]!.AsObject().Count);
    }

    [Theory]
    [MemberData(nameof(VectorIndexes))]
    public void Reading_and_writing_gives_the_same_image(int vector)
    {
        foreach (var (sdk, _) in Vectors[vector]!["build700"]!.AsObject())
        {
            var image = NvmConverter.Write700(Model700(vector), sdk).ValueOrThrow();
            var model = NvmConverter.Read700(image).ValueOrThrow();
            Assert.Equal(image, NvmConverter.Write700(model, sdk).ValueOrThrow());
            // Also by way of JSON.
            Assert.Equal(image, NvmConverter.Write700(NvmJson.Deserialize700(NvmJson.Serialize(model)).ValueOrThrow(), sdk).ValueOrThrow());
        }
        foreach (var (protocol, _) in Vectors[vector]!["build500"]!.AsObject())
        {
            var image = NvmConverter.Write500(Model500(vector), protocol).ValueOrThrow();
            var model = NvmConverter.Read500(image).ValueOrThrow();
            Assert.Equal(image, NvmConverter.Write500(NvmJson.Deserialize500(NvmJson.Serialize(model)).ValueOrThrow(), protocol).ValueOrThrow());
        }
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    [Fact]
    public void Everything_in_the_model_survives()
    {
        var model = Sample700();
        var read = NvmConverter.Read700(NvmConverter.Write700(model, "7.21.0").ValueOrThrow()).ValueOrThrow();

        Assert.Equal(5, read.Format);
        Assert.Null(read.ApplicationFileFormat);
        Assert.Equal("7.19.0", read.Controller.ProtocolVersion);
        Assert.Equal("7.21.0", read.Controller.ApplicationVersion);
        var expected = model with
        {
            Format = 5,
            Controller = model.Controller with { ProtocolVersion = "7.19.0", ApplicationVersion = "7.21.0" },
        };
        Assert.Equal(NvmJson.Serialize(expected), NvmJson.Serialize(read));
    }

    [Fact]
    public void Json_has_the_form_of_zwave_js()
    {
        var json = JsonNode.Parse(NvmJson.Serialize(Sample700()))!;

        Assert.Equal("0xc0ffee01", (string?)json["controller"]!["homeId"]);
        Assert.Equal("0102ff", (string?)json["controller"]!["applicationData"]);
        Assert.Equal("[40000,100000]", json["nodes"]!["2"]!["supportedDataRates"]!.ToJsonString());
        Assert.Equal("1000ms", (string?)json["nodes"]!["2"]!["isFrequentListening"]);
        Assert.False((bool)json["nodes"]!["1"]!["isFrequentListening"]!);
        Assert.Equal("""{"beaming":"250ms","protocolRate":3,"repeaterNodeIDs":[1,7]}""", json["nodes"]!["2"]!["lwr"]!.ToJsonString());
        Assert.Equal("""{"beaming":false,"protocolRate":2}""", json["nodes"]!["2"]!["nlwr"]!.ToJsonString()); // no route
        Assert.Equal("""{"isVirtual":true}""", json["nodes"]!["9"]!.ToJsonString());
        Assert.Equal([256, 300], json["lrNodes"]!.AsObject().Select(n => int.Parse(n.Key)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"format":5,"controller":null}""")]
    [InlineData("""{"format":5,"controller":{"protocolVersion":"7.19.0","applicationVersion":"7.19.0","homeId":"xyz"}}""")]
    [InlineData("""{"format":5,"controller":{"protocolVersion":"7.19.0","applicationVersion":"7.19.0","homeId":"0x01020304","sucUpdateEntries":null}}""")]
    [InlineData("""{"format":5,"controller":{"protocolVersion":"7.19.0","applicationVersion":"7.19.0","homeId":"0x01020304"},"nodes":{"1":5}}""")]
    [InlineData("""{"format":500,"controller":{"protocolVersion":"6.07","applicationVersion":"1.2","ownHomeId":"0x01020304"}}""")]
    public void Invalid_JSON_is_an_error(string json) =>
        Assert.Equal(ZWaveErrors.NvmModelInvalid, NvmJson.Deserialize700(json).Error!.Code);

    [Fact]
    public void SDK_7_23_without_a_protocol_version_file_is_read()
    {
        var image = Edit(NvmConverter.Write700(Sample700() with { Meta = new Nvm3Meta { SharedFileSystem = true } }, "7.23.0").ValueOrThrow(),
            e => e.DeleteFile(Nvm3Files.ProtocolVersion).ThrowIfFailure());

        var model = NvmConverter.Read700(image).ValueOrThrow();

        Assert.Equal((5, "7.23.0"), (model.Format, model.Controller.ProtocolVersion));
        Assert.Equal(2, model.LongRangeNodes!.Count);

        // Other controllers must have the file.
        var other = Edit(NvmConverter.Write700(Sample700(), "7.19.0").ValueOrThrow(), e => e.DeleteFile(Nvm3Files.ProtocolVersion).ThrowIfFailure());
        Assert.Equal(ZWaveErrors.NvmObjectNotFound, NvmConverter.Read700(other).Error!.Code);
    }

    [Fact]
    public void A_newer_protocol_file_format_is_not_supported()
    {
        var read = NvmConverter.Read700(WithFormat(NvmConverter.Write700(Sample700(), "7.21.0").ValueOrThrow(), 6));
        Assert.Equal(ZWaveErrors.NvmNotSupported, read.Error!.Code);
    }

    [Fact]
    public void The_500_series_modules_can_be_larger_than_their_entries()
    {
        // The descriptor of a module is at its end, wherever that is: 100 more bytes of host application data.
        var image = NvmConverter.Write500(Sample500(), "6.07").ValueOrThrow();
        var layout = Nvm500Layout.All.Single(l => l.Name == "Static 6.8x");
        var start = layout[Nvm500Entry.HostApplicationSize]!.Value.Offset;
        var descriptor = layout[Nvm500Entry.HostApplicationDescriptor]!.Value.Offset;
        byte[] larger = [.. image[..descriptor], .. new byte[100], .. image[descriptor..]];
        var size = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(image.AsSpan(start)) + 100);
        BinaryPrimitives.WriteUInt16BigEndian(larger.AsSpan(start), size);
        BinaryPrimitives.WriteUInt16BigEndian(larger.AsSpan(descriptor + 100), size);
        BinaryPrimitives.WriteUInt16BigEndian(larger, (ushort)(larger.Length - 1));

        Assert.Equal(NvmJson.Serialize(NvmConverter.Read500(image).ValueOrThrow()), NvmJson.Serialize(NvmConverter.Read500(larger).ValueOrThrow()));
    }

    // ── Bad input ───────────────────────────────────────────────────────────

    [Fact]
    public void Damaged_images_never_throw()
    {
        byte[][] images =
        [
            NvmConverter.Write700(Sample700(), "7.0.0").ValueOrThrow(),
            NvmConverter.Write700(Sample700(), "7.21.0").ValueOrThrow(),
            NvmConverter.Write700(Sample700() with { Meta = new Nvm3Meta { SharedFileSystem = true } }, "7.21.0").ValueOrThrow(),
            NvmConverter.Write500(Sample500(), "6.07").ValueOrThrow(),
        ];
        var rng = new Random(1);
        for (var i = 0; i < 3000; i++)
        {
            var image = (byte[])images[i % images.Length].Clone();
            // Mostly hit bytes that are in use.
            for (var n = rng.Next(1, 4); n > 0; n--)
            {
                var at = rng.Next(image.Length);
                for (var tries = 0; tries < 50 && image[at] == 0xFF; tries++) at = rng.Next(image.Length);
                image[at] = (byte)rng.Next(256);
            }
            if (i % 5 == 0) image = image[..rng.Next(image.Length)];
            _ = NvmConverter.Read700(image);
            _ = NvmConverter.Read500(image);
            _ = NvmConverter.Migrate(image, images[(i + 1) % images.Length]);
            _ = NvmConverter.Migrate(images[(i + 1) % images.Length], image);
            var opened = NvmEditor.Open(image);
            if (opened.IsSuccess) _ = opened.Value!.Get(NvmProperties.SucUpdateEntries);
        }
    }

    [Fact]
    public void Damaged_files_never_throw()
    {
        // Valid pages, but random content or length in one file.
        var image = NvmConverter.Write700(Sample700(), "7.21.0").ValueOrThrow();
        var ids = NvmEditor.Open(image).ValueOrThrow().FileIds;
        var rng = new Random(2);
        foreach (var id in ids)
        {
            for (var i = 0; i < 30; i++)
            {
                var data = new byte[i < 10 ? i : rng.Next(0, 300)];
                rng.NextBytes(data);
                var editor = NvmEditor.Open(image).ValueOrThrow();
                editor.SetFile(id, data).ThrowIfFailure();
                if (editor.Commit().IsFailure) continue; // a version file that cannot be read
                var damaged = editor.ToArray();
                _ = NvmConverter.Read700(damaged);
                _ = NvmConverter.Migrate(damaged, image);
                _ = NvmConverter.Migrate(image, damaged);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(48 * 1024)]
    public void Blank_data_is_no_NVM(int size)
    {
        var data = new byte[size];
        data.AsSpan().Fill(0xFF);
        Assert.Equal(ZWaveErrors.NvmInvalid, NvmConverter.Read700(data).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, NvmConverter.Read500(data).Error!.Code);
        Assert.True(NvmConverter.Migrate(data, NvmConverter.Write700(Sample700(), "7.19.0").ValueOrThrow()).IsFailure);
        Assert.True(NvmConverter.Migrate(NvmConverter.Write700(Sample700(), "7.19.0").ValueOrThrow(), data).IsFailure);
    }

    [Fact]
    public void Models_that_do_not_fit_are_errors()
    {
        var c = Sample700().Controller;
        NvmModel[] invalid =
        [
            Sample700() with { Nodes = new Dictionary<int, NvmNode> { [233] = new() { Info = new NvmNodeInfo() } } },
            Sample700() with { Nodes = new Dictionary<int, NvmNode> { [0] = new() { Info = new NvmNodeInfo() } } },
            Sample700() with { LongRangeNodes = new Dictionary<int, NvmDeviceInfo> { [255] = new() } },
            Sample700() with { Controller = c with { CommandClasses = new NvmCommandClasses { IncludedInsecurely = new CommandClasses[36] } } },
            Sample700() with { Controller = c with { RfConfig = new NvmRfConfig { TxPower = double.NaN } } },
            Sample700() with { Controller = c with { SucUpdateEntries = [new NvmSucUpdateEntry { NodeId = 1, SupportedCCs = Enumerable.Repeat(CommandClasses.Basic, 21).ToArray() }] } },
            Sample700() with { Meta = new Nvm3Meta { PageSize = 1000 } },
            Sample700() with { Meta = new Nvm3Meta { PageSize = 0 } },
        ];
        foreach (var model in invalid) Assert.Equal(ZWaveErrors.NvmModelInvalid, NvmConverter.Write700(model, "7.19.0").Error!.Code);
        foreach (var version in (string[])["", "7", "7.19", "7.19.0.1", "x.y.z"])
            Assert.Equal(ZWaveErrors.NvmModelInvalid, NvmConverter.Write700(Sample700(), version).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNoSpace, NvmConverter.Write700(Sample700() with { Controller = c with { ApplicationData = new byte[20000] } }, "7.19.0").Error!.Code);

        Assert.Equal(ZWaveErrors.NvmNotSupported, NvmConverter.Write500(Sample500(), "7.00").Error!.Code);
        Assert.Equal(ZWaveErrors.NvmModelInvalid, NvmConverter.Write500(Sample500() with { Meta = null }, "6.07").Error!.Code);
        Assert.Equal(ZWaveErrors.NvmModelInvalid,
            NvmConverter.Write500(Sample500() with { Controller = Sample500().Controller with { ApplicationData = new byte[2049] } }, "6.07").Error!.Code);
    }

    // ── Between the series ──────────────────────────────────────────────────

    [Fact]
    public void A_500_series_controller_that_started_its_network_gets_its_own_home_ID_and_node_ID()
    {
        var c = Sample500().Controller;
        var model = NvmConverter.Convert500To700(Sample500()).ValueOrThrow().Controller;
        Assert.Equal((0xC0FFEE01u, (ushort)1), (model.HomeId, model.NodeId));

        // Not the SUC: node 1.
        model = NvmConverter.Convert500To700(Sample500() with { Controller = c with { ControllerConfiguration = 0x08, StaticControllerNodeId = 5 } }).ValueOrThrow().Controller;
        Assert.Equal(1, model.NodeId);

        // On another network: that one's home ID, and the flag stays.
        model = NvmConverter.Convert500To700(Sample500() with { Controller = c with { ControllerConfiguration = 0x02, LearnedHomeId = 0xDEADBEEF, NodeId = 7 } }).ValueOrThrow().Controller;
        Assert.Equal((0xDEADBEEFu, (ushort)7, (byte)0x02), (model.HomeId, model.NodeId, model.ControllerConfiguration));

        // The flag without the IDs means nothing.
        model = NvmConverter.Convert500To700(Sample500() with { Controller = c with { ControllerConfiguration = 0x02 } }).ValueOrThrow().Controller;
        Assert.Equal((0xC0FFEE01u, (ushort)1, (byte)0), (model.HomeId, model.NodeId, model.ControllerConfiguration));
    }

    [Fact]
    public void Values_a_500_series_controller_never_set_get_defaults()
    {
        var model = NvmConverter.Convert500To700(Sample500() with
        {
            Nodes = new Dictionary<int, NvmNode>(), // no entry of its own either: zwave-js fails here
            Controller = Sample500().Controller with { ControllerConfiguration = 0xFF, MaxNodeId = 0xFF, ReservedId = 0xFF, LastNodeId = 12, StaticControllerNodeId = 0 },
        }).ValueOrThrow().Controller;

        Assert.Equal((byte)(0x04 | 0x08 | 0x10), model.ControllerConfiguration);
        Assert.Equal((12, 0, 1), (model.MaxNodeId, model.ReservedId, model.NodeId));
        Assert.Equal((true, 2, 1), (model.IsListening, model.GenericDeviceClass, model.SpecificDeviceClass));
    }

    [Theory]
    [InlineData("0000FFFF010200FF0000", "010200FF")]
    [InlineData("FF01", "FF01")] // 0xFF is only skipped after zeroes
    [InlineData("0000", "")]
    [InlineData("0001", "01")]
    public void Unused_500_series_application_data_is_cut_off(string stored, string expected)
    {
        var model = Sample500() with { Controller = Sample500().Controller with { ApplicationData = Convert.FromHexString(stored) } };
        Assert.Equal(expected, Convert.ToHexString(NvmConverter.Convert500To700(model).ValueOrThrow().Controller.ApplicationData!));
    }

    [Fact]
    public void Too_much_application_data_is_only_cut_off_on_request()
    {
        var model = Sample500() with { Controller = Sample500().Controller with { ApplicationData = Enumerable.Repeat((byte)1, 600).ToArray() } };
        Assert.Equal(ZWaveErrors.NvmModelInvalid, NvmConverter.Convert500To700(model).Error!.Code);
        Assert.Equal(512, NvmConverter.Convert500To700(model, truncateApplicationData: true).ValueOrThrow().Controller.ApplicationData!.Length);
    }

    [Fact]
    public void Migrating_between_series_keeps_the_network_and_the_power_settings_of_the_target()
    {
        var from500 = NvmConverter.Write500(Sample500(), "6.07").ValueOrThrow();
        var to800 = NvmConverter.Write700(Other700() with { Meta = new Nvm3Meta { SharedFileSystem = true } }, "7.21.0").ValueOrThrow();

        var on800 = NvmConverter.Migrate(from500, to800).ValueOrThrow();

        Assert.Equal(to800.Length, on800.Length);
        var model = NvmConverter.Read700(on800).ValueOrThrow();
        Assert.True(model.Meta!.SharedFileSystem);
        Assert.Equal(0xC0FFEE01u, model.Controller.HomeId);
        Assert.Equal([1, 2, 7], model.Nodes.Keys);
        Assert.Equal([1, 7], model.Nodes[2].LastWorkingRoute!.Repeaters);
        Assert.Equal(RFRegion.UsaLongRange, model.Controller.RfConfig!.Region);
        Assert.Equal("7.21.0", model.Controller.ApplicationVersion);

        // And back to another 500-series controller.
        var target500 = Sample500() with
        {
            Meta = new Nvm500Meta { ManufacturerId = 0x147, ProductId = 9, Library = Nvm500Library.Bridge },
            Controller = Sample500().Controller with { OwnHomeId = 1, ApplicationVersion = "5.39", RfConfig = new Nvm500RfConfig { PowerLevelNormal = [1, 2, 3], PowerLevelLow = [4, 5, 6] } },
        };
        var back = NvmConverter.Read500(NvmConverter.Migrate(on800, NvmConverter.Write500(target500, "5.03").ValueOrThrow()).ValueOrThrow()).ValueOrThrow();
        Assert.Equal(("5.03", "5.39", 0xC0FFEE01u, (byte)0), (back.Controller.ProtocolVersion, back.Controller.ApplicationVersion, back.Controller.OwnHomeId, back.Controller.NodeId));
        Assert.Equal((0x147, Nvm500Library.Bridge), (back.Meta!.ManufacturerId, back.Meta.Library));
        Assert.Equal([1, 2, 3], back.Controller.RfConfig.PowerLevelNormal!);
        Assert.Equal([1, 2, 7], back.Nodes.Keys);
        Assert.Equal(Sample500().Nodes[2].Info!.Neighbors, back.Nodes[2].Info!.Neighbors);
    }

    // ── 700 to 700 ──────────────────────────────────────────────────────────

    [Fact]
    public void Firmware_that_can_read_the_source_gets_it_unchanged()
    {
        var source = NvmConverter.Write700(Sample700(), "7.12.0").ValueOrThrow();
        var target = NvmConverter.Write700(Other700(), "7.17.2").ValueOrThrow();

        Assert.Equal(source, NvmConverter.Migrate(source, target).ValueOrThrow());
        // Newer to older, and firmware that may not update old formats, needs a conversion.
        Assert.NotEqual(target, NvmConverter.Migrate(target, source).ValueOrThrow());
        Assert.NotEqual(source, NvmConverter.Migrate(source, NvmConverter.Write700(Other700(), "7.15.3").ValueOrThrow()).ValueOrThrow());
        // So does leaving something out.
        Assert.NotEqual(source, NvmConverter.Migrate(source, target, new NvmMigrateOptions { PreserveRoutes = false }).ValueOrThrow());
    }

    [Theory]
    [InlineData(false, 2, 7)]
    [InlineData(true, 1, 1)]
    public void The_controller_becomes_a_listening_static_controller(bool listening, byte generic, byte specific)
    {
        // Otherwise the radio of SDK 8 stops after one frame.
        var sample = Sample700();
        var source = NvmConverter.Write700(sample with
        {
            Controller = sample.Controller with { IsListening = listening, GenericDeviceClass = generic, SpecificDeviceClass = 7 },
            Nodes = new Dictionary<int, NvmNode>(sample.Nodes)
            {
                [1] = sample.Nodes[1] with { Info = sample.Nodes[1].Info! with { IsListening = listening, GenericDeviceClass = generic, SpecificDeviceClass = 7 } },
            },
        }, "7.17.2").ValueOrThrow();

        var model = NvmConverter.Read700(NvmConverter.Migrate(source, NvmConverter.Write700(Other700(), "7.17.2").ValueOrThrow()).ValueOrThrow()).ValueOrThrow();

        Assert.Equal((true, 2, specific), (model.Controller.IsListening, model.Controller.GenericDeviceClass, model.Controller.SpecificDeviceClass));
        var own = model.Nodes[1].Info!;
        Assert.Equal((true, (byte)2, (byte?)specific), (own.IsListening, own.GenericDeviceClass, own.SpecificDeviceClass));
    }

    [Fact]
    public void Options_leave_parts_out()
    {
        var source = NvmConverter.Write700(Sample700(), "7.17.2").ValueOrThrow();
        var target = NvmConverter.Write700(Other700(), "7.17.2").ValueOrThrow();
        NvmModel Migrate(NvmMigrateOptions options) => NvmConverter.Read700(NvmConverter.Migrate(source, target, options).ValueOrThrow()).ValueOrThrow();

        Assert.Null(Migrate(new NvmMigrateOptions { PreserveApplicationData = false }).Controller.ApplicationData);

        var node = Migrate(new NvmMigrateOptions { PreserveNeighbors = false }).Nodes[2];
        Assert.Empty(node.Info!.Neighbors);
        Assert.NotNull(node.LastWorkingRoute);

        node = Migrate(new NvmMigrateOptions { PreserveRoutes = false }).Nodes[2];
        Assert.Equal((null, null, false), (node.LastWorkingRoute, node.NextToLastWorkingRoute, node.AppRouteLock));
        Assert.NotEmpty(node.Info!.Neighbors);

        var model = Migrate(new NvmMigrateOptions { PreserveSucUpdateEntries = false });
        Assert.Empty(model.Controller.SucUpdateEntries);
        Assert.Equal(0xFF, model.Controller.SucLastIndex);
        Assert.Equal((0xFE, false), (model.Nodes[2].Info!.SucUpdateIndex, model.Nodes[2].SucPendingUpdate));
    }

    [Theory]
    [InlineData("7.12.0", 13)]
    [InlineData("7.15.3", 22)]
    [InlineData("7.21.0", 22)]
    public void Old_controller_information_gets_the_form_of_the_target(string sdk, int size)
    {
        // zwave-js writes 13 bytes for all of them, and newer firmware then has no home ID.
        var old = Sample700() with
        {
            Controller = Sample700().Controller with
            {
                SucAwarenessPushNeeded = 0, LastNodeIdLongRange = null, MaxNodeIdLongRange = null, ReservedIdLongRange = null,
                PrimaryLongRangeChannelId = null, DcdcConfig = null,
            },
        };
        var image = NvmConverter.Write700(old, sdk).ValueOrThrow();
        Assert.Equal(size, NvmEditor.Open(image).ValueOrThrow().GetFile(Nvm3Files.ControllerInfo).ValueOrThrow().Length);
        Assert.Equal(0xC0FFEE01u, NvmConverter.Read700(image).ValueOrThrow().Controller.HomeId);
    }

    [Theory]
    [InlineData("7.15.2", 3, 12.7)]
    [InlineData("7.15.3", 6, 12.7)]
    [InlineData("7.18.1", 8, 20.0)]
    [InlineData("7.21.0", 9, 20.0)]
    public void The_RF_settings_have_the_form_of_the_SDK_version(string sdk, int size, double power)
    {
        var model = Sample700() with { Controller = Sample700().Controller with { RfConfig = new NvmRfConfig { TxPower = 20, Measured0dBm = -2.3 } } };
        var editor = NvmEditor.Open(NvmConverter.Write700(model, sdk).ValueOrThrow()).ValueOrThrow();
        Assert.Equal(size, editor.GetFile(Nvm3Files.ApplicationRfConfig).ValueOrThrow().Length);
        var rf = editor.Get(NvmProperties.RfConfig).ValueOrThrow();
        Assert.Equal((power, -2.3), (rf.TxPower, rf.Measured0dBm));
        Assert.Equal(size >= 6 ? 14.0 : null, rf.MaxTxPower);
    }

    [Fact]
    public void A_shifted_application_version_file_is_repaired()
    {
        // Some 800-series firmware wrote the version one byte too far: format 7, version 19.x.
        var shared = Sample700() with { Meta = new Nvm3Meta { SharedFileSystem = true } };
        var good = NvmConverter.Write700(shared, "7.19.0").ValueOrThrow();
        var shifted = Edit(good, e => e.SetFile(Nvm3Files.ApplicationVersion800, new byte[] { 0, 0, 19, 7 }).ThrowIfFailure());
        Assert.Equal(7, NvmConverter.Read700(shifted).ValueOrThrow().ApplicationFileFormat);

        var model = NvmConverter.Read700(NvmConverter.Migrate(shifted, good).ValueOrThrow()).ValueOrThrow();

        Assert.Equal((null, "7.19.0"), (model.ApplicationFileFormat, model.Controller.ApplicationVersion));
    }

    [Fact]
    public void A_255_application_version_of_the_target_is_replaced_by_the_protocol_version()
    {
        var target = Edit(NvmConverter.Write700(Other700(), "7.17.2").ValueOrThrow(), e => e.Set(NvmProperties.ApplicationVersion, "255.0.0").ThrowIfFailure());
        var source = NvmConverter.Write700(Sample700(), "7.17.2").ValueOrThrow();
        Assert.Equal("7.17.0", NvmConverter.Read700(NvmConverter.Migrate(source, target).ValueOrThrow()).ValueOrThrow().Controller.ApplicationVersion);
    }

    [Fact]
    public void Unknown_formats_are_only_passed_on_when_the_target_is_newer()
    {
        var known = NvmConverter.Write700(Sample700(), "7.21.0").ValueOrThrow();
        var newer = WithFormat(NvmConverter.Write700(Other700(), "7.21.0").ValueOrThrow(), 6);
        var newest = WithFormat(NvmConverter.Write700(Other700(), "7.21.0").ValueOrThrow(), 7);

        Assert.Equal(known, NvmConverter.Migrate(known, newer).ValueOrThrow()); // the newer firmware updates it
        Assert.Equal(newer, NvmConverter.Migrate(newer, newest).ValueOrThrow());
        // Leaving parts out needs a conversion, and an unknown source cannot be converted.
        Assert.Equal(ZWaveErrors.NvmNotSupported, NvmConverter.Migrate(known, newer, new NvmMigrateOptions { PreserveRoutes = false }).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, NvmConverter.Migrate(newer, known).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, NvmConverter.Migrate(NvmConverter.Write500(Sample500(), "6.07").ValueOrThrow(), newer).Error!.Code);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static byte[] Edit(byte[] image, Action<NvmEditor> edit)
    {
        var editor = NvmEditor.Open(image).ValueOrThrow();
        edit(editor);
        editor.Commit().ThrowIfFailure();
        return editor.ToArray();
    }

    private static byte[] WithFormat(byte[] image, int format) => Edit(image, e => e.Set(NvmProperties.ProtocolFileFormat, format).ThrowIfFailure());

    internal static NvmModel Sample700() => new()
    {
        Meta = new Nvm3Meta { PageSize = 2048, DeviceFamily = 1234, WriteSize = 0 },
        Controller = new NvmController
        {
            ProtocolVersion = "7.0.0",
            ApplicationVersion = "7.0.0",
            HomeId = 0xC0FFEE01,
            NodeId = 1,
            LastNodeId = 7,
            StaticControllerNodeId = 1,
            SucLastIndex = 2,
            ControllerConfiguration = 0x3C,
            SucUpdateEntries =
            [
                new NvmSucUpdateEntry { NodeId = 2, ChangeType = 1, SupportedCCs = [CommandClasses.Basic, CommandClasses.Security2], ControlledCCs = [CommandClasses.Battery] },
                new NvmSucUpdateEntry { NodeId = 5, ChangeType = 2 },
            ],
            MaxNodeId = 7,
            LastNodeIdLongRange = 300,
            MaxNodeIdLongRange = 300,
            ReservedIdLongRange = 0,
            PrimaryLongRangeChannelId = 1,
            DcdcConfig = 255,
            RfConfig = new NvmRfConfig { Region = RFRegion.Europe, TxPower = 9.9, Measured0dBm = -2.3, EnablePti = 0, MaxTxPower = 14, NodeIdType = NodeIdType.Long },
            PreferredRepeaters = [7],
            IsListening = true,
            GenericDeviceClass = 2,
            SpecificDeviceClass = 1,
            CommandClasses = new NvmCommandClasses
            {
                IncludedInsecurely = [CommandClasses.Basic, CommandClasses.Security2],
                IncludedSecurelyInsecure = [CommandClasses.Security2],
                IncludedSecurelySecure = [CommandClasses.Version],
            },
            ApplicationData = [1, 2, 0xFF],
        },
        Nodes = new Dictionary<int, NvmNode>(Nodes()) { [9] = new() { IsVirtual = true } },
        LongRangeNodes = new Dictionary<int, NvmDeviceInfo> { [256] = LongRange(0x40), [300] = LongRange(null) },
    };

    // The present content of a target.
    private static NvmModel Other700()
    {
        var sample = Sample700();
        return sample with
        {
            Controller = sample.Controller with { HomeId = 0x11111111, RfConfig = new NvmRfConfig { Region = RFRegion.UsaLongRange, TxPower = 5 } },
            Nodes = new Dictionary<int, NvmNode> { [1] = sample.Nodes[1] },
            LongRangeNodes = null,
        };
    }

    internal static Nvm500Model Sample500() => new()
    {
        Meta = new Nvm500Meta { ManufacturerId = 0x86, FirmwareId = 0x5A, ProductType = 1, ProductId = 0x5A, Library = Nvm500Library.Static },
        Controller = new Nvm500Controller
        {
            ProtocolVersion = "6.07",
            ApplicationVersion = "1.2",
            OwnHomeId = 0xC0FFEE01,
            LastNodeId = 7,
            StaticControllerNodeId = 1,
            SucLastIndex = 2,
            ControllerConfiguration = 0x3C,
            SucUpdateEntries = [new NvmSucUpdateEntry { NodeId = 2, ChangeType = 1, SupportedCCs = [CommandClasses.Basic] }],
            MaxNodeId = 7,
            SystemState = 1,
            RfConfig = new Nvm500RfConfig
            {
                PowerLevelNormal = [255, 254, 253], PowerLevelLow = [1, 2, 3], PowerMode = 255, PowerModeExtintEnable = 1, PowerModeWutTimeout = 0x01020304,
            },
            PreferredRepeaters = [7],
            CommandClasses = [CommandClasses.Basic, CommandClasses.Version],
            ApplicationData = [1, 2, 3],
        },
        Nodes = Nodes(),
    };

    private static Dictionary<int, NvmNode> Nodes() => new()
    {
        [1] = new NvmNode
        {
            Info = new NvmNodeInfo
            {
                IsListening = true, SupportedDataRates = DataRates.Rate40k | DataRates.Rate100k, ProtocolVersion = 3, NodeType = NodeType.Controller,
                SupportsBeaming = true, GenericDeviceClass = 2, SpecificDeviceClass = 1, Neighbors = [2, 7], SucUpdateIndex = 255,
            },
        },
        [2] = new NvmNode
        {
            Info = new NvmNodeInfo
            {
                FrequentListening = FrequentListening.Every1000Ms, SupportedDataRates = DataRates.Rate40k | DataRates.Rate100k, ProtocolVersion = 3,
                OptionalFunctionality = true, SupportsSecurity = true, GenericDeviceClass = 0x40, SpecificDeviceClass = 3, Neighbors = [1, 7, 232], SucUpdateIndex = 1,
            },
            AppRouteLock = true,
            SucPendingUpdate = true,
            LastWorkingRoute = new NvmRoute { Beaming = FrequentListening.Every250Ms, DataRate = NvmRouteDataRate.Rate100k, Repeaters = [1, 7] },
            NextToLastWorkingRoute = new NvmRoute { DataRate = NvmRouteDataRate.Rate40k },
        },
        [7] = new NvmNode
        {
            Info = new NvmNodeInfo { IsListening = true, IsRouting = true, SupportedDataRates = DataRates.Rate9600, ProtocolVersion = 2, GenericDeviceClass = 0x10 },
            RouteSlaveSuc = true,
            PendingDiscovery = true,
        },
    };

    private static NvmDeviceInfo LongRange(byte? specific) => new()
    {
        IsListening = specific is null, FrequentListening = specific is null ? FrequentListening.No : FrequentListening.Every1000Ms, OptionalFunctionality = true,
        SupportedDataRates = DataRates.Rate100k, ProtocolVersion = 3, SupportsSecurity = true, GenericDeviceClass = 0x40, SpecificDeviceClass = specific,
    };
}
