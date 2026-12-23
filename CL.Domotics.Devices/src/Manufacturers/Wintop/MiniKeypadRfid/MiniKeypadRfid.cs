using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;

namespace CL.Domotics.Devices.Wintop;

/// <summary>Wintop Mini Keypad RFID, with 10 slots for tags or codes; also sold as Zipato, Vision and Schlage.</summary>
/// <remarks>
/// Press Home and swipe a tag, or type a code and press Enter: the keypad reports it as user 0. Writing those bytes into a slot
/// makes the keypad accept it. The keypad sleeps: it gets changes at its next wake-up (press Home, 1, Enter).
/// </remarks>
public class MiniKeypadRfid : Device
{
    /// <summary>The products, and how to create the device.</summary>
    public static DeviceDefinition CatalogEntry { get; } = new("Wintop Mini Keypad RFID",
        [new(0x0097, 0x6131, 0x4101), new(0x0097, 0x6131, 0x4501), new(0x0097, 0x6131, 0x5501)], () => new MiniKeypadRfid());

    /// <summary>Creates the device.</summary>
    public MiniKeypadRfid()
    {
        Lifeline(1, maxNodes: 5, "Association");
        Slots = AddFeature(new CredentialSlots("slots", from: 1, to: 10) { LearnUserId = 0, CodeLength = 10, Raw = true, ClearWithZeros = true });
    }

    /// <summary>The slots for tags and codes.</summary>
    public CredentialSlots Slots { get; }

    /// <inheritdoc/>
    public override DeviceInfo Info { get; } = new()
    {
        Id = "wintop/mini-keypad-rfid",
        Manufacturer = "Wintop",
        Name = "Mini Keypad RFID",
        Description = "Keypad with RFID tag reader and 10 memory slots for tags or codes (also sold as Zipato, Vision and Schlage)",
        Icon = "keypad",
        Category = "security",
        Credits = "Parameters from the zwave-js device database (0x0097/mini_keypad_rfid.json), MIT license",
        Notes =
        [
            "Press Home and swipe a tag (or type a code and press Enter): the keypad reports it as user 0. Writing those raw bytes into slot 1-10 makes the keypad accept it (Jeedom/OpenZWave flow).",
            "The keypad sleeps: writes and reads are sent at the next wake-up (press Home, 1, Enter).",
        ],
    };

    /// <inheritdoc/>
    public override MiniKeypadRfidSettings Settings { get; } = new();

    /// <summary>The first interview neither reads nor deletes the codes on the keypad.</summary>
    public override UserCodeAction? UserCodes => UserCodeAction.Leave;

    /// <inheritdoc/>
    public override IReadOnlyList<ViewDefinition> Views =>
    [
        new("main", "Keypad",
            Widget.BinarySensor("Tamper", new ValueId(CommandClasses.Notification, 0, "Home Security", "Cover status"), 3),
            Widget.Event("Last action", new ValueId(CommandClasses.Notification, 0, "Access Control")),
            Widget.Battery,
            Widget.Slots("Tags and codes", "slots", "Learn: start it here, then press Home and swipe the tag (or type the code and press Enter). The keypad takes the change at its next wake-up: press Home, 1, Enter.")),
        ViewDefinition.Settings,
    ];
}
