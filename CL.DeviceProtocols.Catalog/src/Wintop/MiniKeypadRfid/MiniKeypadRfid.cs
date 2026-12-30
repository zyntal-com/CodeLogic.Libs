using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Wintop;

/// <summary>Wintop Mini Keypad RFID, with 10 slots for tags or codes; also sold as Zipato, Vision and Schlage.</summary>
public class MiniKeypadRfid : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new("wintop/mini-keypad-rfid", "Wintop Mini Keypad RFID", () => new MiniKeypadRfid(),
        new ZWaveConnection([new(0x0097, 0x6131, 0x4101), new(0x0097, 0x6131, 0x4501), new(0x0097, 0x6131, 0x5501)]));

    /// <inheritdoc/>
    public override MiniKeypadRfidInfo Info { get; } = new();

    /// <inheritdoc/>
    public override MiniKeypadRfidSettings Settings { get; } = new();

    /// <inheritdoc/>
    public override MiniKeypadRfidGuides Guides { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new MiniKeypadRfidZWave()];

    /// <summary>The slots for tags and codes.</summary>
    public ICodeSlots Slots => As<ICodeSlots>() ?? throw new InvalidOperationException("The keypad is not in a network.");
}
