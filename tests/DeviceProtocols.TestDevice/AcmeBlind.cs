using CL.DeviceProtocols;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CodeLogic.Core.Results;

namespace DeviceProtocols.TestDevice;

/// <summary>
/// A made-up blind with everything a manufacturer can add: extra commands in Binary Switch (tilt), another way to switch it,
/// a mode behind Manufacturer Proprietary, and a command class of its own (lamp).
/// </summary>
public sealed class AcmeBlind : Device
{
    public static DeviceEntry Entry { get; } = new("acme/blind", "Acme blind", () => new AcmeBlind(), new ZWaveConnection([new(AcmeBlindZWave.Manufacturer, 1, 1)]));

    public override AcmeBlindInfo Info { get; } = new();
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new AcmeBlindZWave()];
}

public sealed class AcmeBlindInfo : DeviceInfo
{
    public AcmeBlindInfo() => (Id, Vendor, Name) = ("acme/blind", new Vendor("Acme"), "blind");
}

public sealed class AcmeBlindZWave : ZWavePart
{
    public const ushort Manufacturer = 0x7FF0;
    public const CommandClasses LampCc = (CommandClasses)0xE5;

    public static ValueId Tilt { get; } = new(CommandClasses.BinarySwitch, 0, "tilt");
    public static ValueId Mode { get; } = new(CommandClasses.ManufacturerProprietary, 0, "mode");
    public static ValueId Lamp { get; } = new(LampCc, 0, "lamp");

    public override CcDefinition? GetDefinition(CommandClasses cc) => cc switch
    {
        CommandClasses.BinarySwitch => Switch,
        CommandClasses.ManufacturerProprietary => Proprietary,
        LampCc => LampDefinition,
        _ => null,
    };

    // A standard class with two more commands. "On" must be sent as 0x63 to this device.
    private static CcDefinition Switch { get; } = BinarySwitchCc.Definition.WithCommands(new Dictionary<byte, CcParser>
    {
        [0x11] = (_, _) => new TiltGet(),
        [0x12] = (frame, _) => new TiltReport(frame.Reader().ReadByte()),
    }) with
    {
        SetValue = (id, value, options) => id.Property switch
        {
            "tilt" => new RawCommand(CommandClasses.BinarySwitch, 0x10, new[] { (byte)Cch.ToInt(value) }),
            "targetValue" => new RawCommand(CommandClasses.BinarySwitch, 0x01, new[] { Cch.ToBool(value) ? (byte)0x63 : (byte)0 }),
            _ => BinarySwitchCc.Definition.SetValue!(id, value, options),
        },
        PollValue = id => id.Property == "tilt" ? new TiltGet() : BinarySwitchCc.Definition.PollValue!(id),
        Interviewer = new SwitchInterviewer(),
    };

    // Manufacturer Proprietary has no command byte: its parser is number 0.
    private static CcDefinition Proprietary { get; } = ManufacturerProprietaryCc.Definition.WithCommands(new Dictionary<byte, CcParser>
    {
        [0] = (frame, _) => new ModeReport(frame.Payload.Span[3]),
    }) with
    {
        SetValue = (id, value, _) => id.Property == "mode"
            ? new ManufacturerProprietaryCommand(Manufacturer, new byte[] { 1, (byte)Cch.ToInt(value) })
            : null,
        PollValue = id => id.Property == "mode" ? new ModeGet() : null,
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) => (await ctx.GetAsync(new ModeGet(), ct)).Ok()),
    };

    // A class that CL.DeviceProtocols has never heard of.
    private static CcDefinition LampDefinition { get; } = new(LampCc, 3, new Dictionary<byte, CcParser>
    {
        [0x03] = (frame, _) => new LampReport(frame.Reader().ReadByte() != 0),
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) => (await ctx.GetAsync(new LampGet(), ct)).Ok()),
        SetValue = (id, value, _) => new RawCommand(LampCc, 0x01, new[] { Cch.ToBool(value) ? (byte)1 : (byte)0 }),
        PollValue = _ => new LampGet(),
    };

    private sealed class SwitchInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext context, CancellationToken cancellationToken)
        {
            var standard = await BinarySwitchCc.Definition.Interviewer!.InterviewAsync(context, cancellationToken);
            return standard.IsFailure ? standard : (await context.GetAsync(new TiltGet(), cancellationToken)).Ok();
        }
    }
}

public sealed class TiltGet : CcGet<TiltReport>
{
    public override CommandClasses Cc => CommandClasses.BinarySwitch;
    public override byte Command => 0x11;
}

public sealed class TiltReport(byte tilt) : CommandClass
{
    public override CommandClasses Cc => CommandClasses.BinarySwitch;
    public override byte Command => 0x12;
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(tilt);
    public override IEnumerable<ValueUpdate> GetValues() => [new(Value("tilt"), (int)tilt, ValueMetadata.Number("Tilt", 0, 99))];
}

public sealed class ModeGet : CcGet<ModeReport>
{
    public override CommandClasses Cc => CommandClasses.ManufacturerProprietary;
    public override byte Command => AcmeBlindZWave.Manufacturer >> 8;
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(AcmeBlindZWave.Manufacturer & 0xFF).Byte(2);
}

public sealed class ModeReport(byte mode) : CommandClass
{
    public override CommandClasses Cc => CommandClasses.ManufacturerProprietary;
    public override byte Command => AcmeBlindZWave.Manufacturer >> 8;
    public override IEnumerable<ValueUpdate> GetValues() => [new(Value("mode"), (int)mode, ValueMetadata.Number("Mode", 0, 3))];
}

public sealed class LampGet : CcGet<LampReport>
{
    public override CommandClasses Cc => AcmeBlindZWave.LampCc;
    public override byte Command => 0x02;
}

public sealed class LampReport(bool on) : CommandClass
{
    public override CommandClasses Cc => AcmeBlindZWave.LampCc;
    public override byte Command => 0x03;
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(on ? (byte)1 : (byte)0);
    public override IEnumerable<ValueUpdate> GetValues() => [new(Value("lamp"), on, ValueMetadata.Boolean("Lamp"))];
}

/// <summary>A firmware file format of the same manufacturer: "ACME" and then the image.</summary>
public sealed class AcmeFirmware : IFirmwareFileFormat
{
    public string Name => "Acme";
    public IReadOnlyList<string> Extensions { get; } = [".acme"];
    public bool Matches(string fileName, ReadOnlyMemory<byte> rawData) => rawData.Span.StartsWith("ACME"u8);

    public Result<FirmwareImage> Extract(string fileName, ReadOnlyMemory<byte> rawData) => rawData.Length == 4
        ? throw new InvalidDataException("no image")
        : new FirmwareImage(rawData[4..], 1);
}
