using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Devices;

namespace CL.DeviceProtocols.Catalog.Wintop;

/// <summary>What Z-Wave needs to know about the Wintop Mini Keypad RFID.</summary>
public class MiniKeypadRfidZWave : ZWavePart
{
    /// <summary>Creates the part.</summary>
    public MiniKeypadRfidZWave()
    {
        Lifeline(1, maxNodes: 5, "Association");

        // It reports a tag that it does not know as user 0, and accepts the same bytes in a slot. A slot is emptied with zeros.
        AddFeature(new CredentialSlots("slots", from: 1, to: 10) { LearnUserId = 0, CodeLength = 10, Raw = true, ClearWithZeros = true, WakeUpCode = "1" });
    }

    /// <summary>It remembers which key was used last: 0 after Home, 255 after Away (seen on a real one).</summary>
    public override StatusText StatusText { get; } = new("Mode", "Away", "Home");

    /// <summary>The first interview neither reads nor deletes the codes on the keypad.</summary>
    public override UserCodeAction? UserCodes => UserCodeAction.Leave;
}
