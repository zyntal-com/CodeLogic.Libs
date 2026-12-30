using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>Settings that are a part of a parameter, parameters of 3 bytes, and the firmware they depend on.</summary>
public class SettingPartsTests
{
    private sealed class PartsDevice : TestDevice
    {
        public override DeviceSettings Settings { get; } = new TestSettings(
            new DeviceSetting("Cooldown", new ZWaveParameter(2, 2, 0xFF00)) { Label = "Cooldown", Min = -1, Max = 15, Default = -1, Options = new Dictionary<long, string> { [-1] = "None" } },
            new DeviceSetting("Mode", new ZWaveParameter(2, 2, 0x0F) { IsUnsigned = true }) { Label = "Mode" },
            new DeviceSetting("Extra", new ZWaveParameter(2, 2, 0xF0) { IsUnsigned = true, When = v => v.FirmwareAtLeast(1, 5) }) { Label = "Extra" },
            new DeviceSetting("Threshold", new ZWaveParameter(41, 3, 0xFFFF00) { IsUnsigned = true }) { Label = "Threshold" },
            new DeviceSetting("Unit", new ZWaveParameter(41, 3, 0x0F) { IsUnsigned = true }) { Label = "Unit" },
            new DeviceSetting("Patched", new ZWaveParameter(7) { FirmwareMin = new Version(1, 5, 2) }) { Label = "Patched" });
    }

    private static readonly ValueId Firmware = new(CommandClasses.Version, 0, "firmwareVersions");
    private static readonly ValueId Application = new(CommandClasses.Version, 0, "applicationVersion");

    private static MockNode Node(Dictionary<int, long> parameters, Dictionary<int, int> sizes) => new(11)
    {
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Configuration],
        Handler = cc =>
        {
            if (cc is ConfigurationSet s)
            {
                sizes[s.Parameter] = s.ValueSize ?? 0;
                parameters[s.Parameter] = ConfigurationCc.ToUnsigned(s.Value ?? 0, sizes[s.Parameter]);
            }
            return cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x1234, 1, 1)],
                ConfigurationGet g when parameters.TryGetValue(g.Parameter, out var v) =>
                    [new ConfigurationReport(g.Parameter, ConfigurationCc.ToSigned(v, g.Parameter == 41 ? 3 : 2), g.Parameter == 41 ? 3 : 2)],
                _ => [],
            };
        },
    };

    private static async Task<(Rig Rig, PartsDevice Device, Dictionary<int, long> Parameters, Dictionary<int, int> Sizes)> StartWithAsync(Dictionary<int, long> parameters)
    {
        var sizes = new Dictionary<int, int>();
        var rig = await StartAsync(TestDevice.For(() => new PartsDevice()));
        var mock = rig.Network.Add(Node(parameters, sizes));
        mock.Context.GetSupportedVersion = (_, _, _) => 1;
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        return (rig, Assert.IsType<PartsDevice>(rig.Driver.GetDevice(11).ValueOrThrow()), parameters, sizes);
    }

    [Fact]
    public async Task A_part_with_several_bits_has_a_sign_unless_it_is_unsigned()
    {
        var (rig, device, parameters, _) = await StartWithAsync(new() { [2] = 0xFF03, [41] = 0x001401 });
        await using var _ = rig;
        Assert.Equal(-1L, Convert.ToInt64(device.Settings["Cooldown"].Value));
        Assert.Equal(3L, Convert.ToInt64(device.Settings["Mode"].Value));

        (await device.Settings["Cooldown"].SetAsync(5)).ThrowIfFailure();
        Assert.Equal(0x0503, parameters[2]);
        (await device.Settings["Cooldown"].SetAsync("None")).ThrowIfFailure();
        Assert.Equal(0xFF03, parameters[2]);
        (await device.Settings["Cooldown"].SetAsync(7)).ThrowIfFailure();
        (await device.Settings["Cooldown"].ResetAsync()).ThrowIfFailure();
        Assert.Equal(0xFF03, parameters[2]);
        Assert.True((await device.Settings["Cooldown"].SetAsync(-2)).IsFailure);
        Assert.True((await device.Settings["Mode"].SetAsync(-1)).IsFailure);

        Assert.Equal((-128, 127), ConfigurationCc.PartialLimits(0xFF00, signed: true));
        Assert.Equal((0, 255), ConfigurationCc.PartialLimits(0xFF00, signed: false));
        Assert.Equal((0, 1), ConfigurationCc.PartialLimits(0x10, signed: true)); // one bit has no sign
    }

    [Fact]
    public async Task Nothing_goes_out_in_plain_to_a_secure_node_whose_key_is_missing()
    {
        var (rig, device, parameters, _) = await StartWithAsync(new() { [2] = 0x0003, [41] = 0 });
        await using var _ = rig;
        var node = rig.Driver.Nodes[11];
        foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, c == SecurityClass.S2AccessControl);
        var set = await device.Settings["Mode"].SetAsync(5);
        Assert.Equal(DeviceProtocolsErrors.KeyMissing, set.Error!.Code);
        Assert.Equal(0x0003, parameters[2]);
    }

    [Fact]
    public async Task A_parameter_of_three_bytes_is_written_with_three()
    {
        var (rig, device, parameters, sizes) = await StartWithAsync(new() { [2] = 0, [41] = 0x000A01 });
        await using var _ = rig;
        (await device.Settings["Threshold"].SetAsync(20)).ThrowIfFailure();
        Assert.Equal(0x001401, parameters[41]);
        Assert.Equal(3, sizes[41]);
    }

    [Fact]
    public async Task The_parts_of_a_parameter_follow_the_firmware_once_it_is_known()
    {
        var (rig, device, parameters, _) = await StartWithAsync(new() { [2] = 0x0523, [41] = 0 });
        await using var _ = rig;
        var node = rig.Driver.Nodes[11];
        Assert.Equal([0xFF00, 0x0F], Info().BitMasks);
        Assert.Null(device.Settings.Find("Extra"));

        rig.Driver.StoreValue(node, new ValueUpdate(Firmware, new[] { "1.5" }));
        rig.Driver.AttachDevice(node);
        Assert.Equal([0xFF00, 0x0F, 0xF0], Info().BitMasks);
        Assert.Equal([0xFF00], Info().SignedBitMasks);

        // The new part is read before another one is written, so it keeps its value.
        (await device.Settings["Mode"].SetAsync(4)).ThrowIfFailure();
        Assert.Equal(0x0524, parameters[2]);
        Assert.Equal(2L, Convert.ToInt64(device.Settings["Extra"].Value));

        ConfigurationParameterInfo Info() => ((IReadOnlyDictionary<int, ConfigurationParameterInfo>)node.GetValue(ConfigurationCc.ParameterInfoValue())!)[2];
    }

    [Fact]
    public async Task The_firmware_has_its_patch_number_when_the_application_version_tells_it()
    {
        var (rig, device, _, _) = await StartWithAsync(new() { [2] = 0, [41] = 0 });
        await using var _ = rig;
        var node = rig.Driver.Nodes[11];
        rig.Driver.StoreValue(node, new ValueUpdate(Firmware, new[] { "1.5" }));
        Assert.Equal(new Version(1, 5), DeviceTraits.Of(node).Firmware);
        Assert.Null(device.Settings.Find("Patched"));

        rig.Driver.StoreValue(node, new ValueUpdate(Application, "7.18.3")); // the version of something else
        Assert.Equal(new Version(1, 5), DeviceTraits.Of(node).Firmware);

        rig.Driver.StoreValue(node, new ValueUpdate(Application, "1.5.2"));
        Assert.Equal(new Version(1, 5, 2), DeviceTraits.Of(node).Firmware);
        Assert.NotNull(device.Settings.Find("Patched"));

        var limited = new ZWaveConnection([new DeviceMatch(0x1234)]) { FirmwareMin = new(1, 5, 1), FirmwareMax = new(1, 5, 3) };
        Assert.True(limited.MatchesFirmware(DeviceTraits.Of(node).Firmware));
        Assert.False(limited.MatchesFirmware(new Version(1, 5)));
        // "1.9" is 1.9.0: a limit without a patch number does not include 1.9.1, as in zwave-js.
        Assert.False(new ZWaveParameter(1) { FirmwareMax = new Version(1, 9) }.AppliesTo(new DeviceTraits(null, new Version(1, 9, 1))));
        Assert.True(new ZWaveParameter(1) { FirmwareMax = new Version(1, 9) }.AppliesTo(new DeviceTraits(null, new Version(1, 9, 0))));
    }
}
