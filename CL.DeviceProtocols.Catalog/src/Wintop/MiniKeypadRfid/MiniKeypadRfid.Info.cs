namespace CL.DeviceProtocols.Catalog.Wintop;

/// <summary>What the Wintop Mini Keypad RFID is.</summary>
public class MiniKeypadRfidInfo : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public MiniKeypadRfidInfo()
    {
        Id = "wintop/mini-keypad-rfid";
        Vendor = Vendors.Wintop;
        Name = "Mini Keypad RFID";
        Description = "Keypad with RFID tag reader and 10 memory slots for tags or codes";
        AlsoSoldAs = ["Zipato", "Vision", "Schlage"];
        Icon = "keypad";
        Category = DeviceCategory.Security;
        Power = PowerSource.Battery;
        Instructions = new()
        {
            WakeUp = "Press Home, then 1, then Enter.",
        };
        Notes =
        [
            "The keypad sleeps: it gets changes when it wakes up.",
            "It tells which slot was used, but not which tag it was, once it knows the tag.",
        ];
        Source = Sources.ZWaveJs("0x0097/mini_keypad_rfid.json");
        Creator = "CodeLogic";
        Status = DeviceClassStatus.Written;
    }
}
