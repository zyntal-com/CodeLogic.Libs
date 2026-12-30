using CL.DeviceProtocols.Guides;

namespace CL.DeviceProtocols.Catalog.Wintop;

/// <summary>What people are guided through with the Wintop Mini Keypad RFID.</summary>
public class MiniKeypadRfidGuides : DeviceGuides
{
    /// <summary>Adds the guides.</summary>
    public MiniKeypadRfidGuides() => Add("learn", ("wintop.learn", "Add a tag or code"), LearnAsync);

    private async Task LearnAsync(GuideContext g)
    {
        var slots = ((MiniKeypadRfid)Device).Slots;
        var slot = await AskSlotAsync(g, slots).ConfigureAwait(false);

        // The keypad must be awake to read a tag, and stays awake for a moment: enough to store it at once.
        var code = await g.WaitForAsync(("wintop.learn.read", "Press Home, then hold the new tag at the keypad."), slots.ReadNextAsync, TimeSpan.FromMinutes(2),
            ("wintop.learn.code", "For a code instead of a tag: press Home, type the code, and press Enter."),
            ("wintop.learn.known", "Nothing happens with a tag that the keypad knows already.")).ConfigureAwait(false);
        await g.WaitForAsync(("wintop.learn.store", "Got it! Storing it. When this takes long, press Home, 1, Enter to wake the keypad."),
            ct => slots.StoreAsync(slot, code, ct)).ConfigureAwait(false);

        g.Done(new GuideText("wintop.learn.done", "It is in slot {slot}. Try it now: the keypad accepts it.", ("slot", slot)), slot);
    }

    private static async Task<int> AskSlotAsync(GuideContext g, ICodeSlots slots)
    {
        var free = slots.Slots.FirstOrDefault(s => s.IsUsed != true);
        var asked = await g.AskAsync(("wintop.learn.slot", "Which of the 10 slots do you want to use? What is in a used slot is overwritten."),
        [
            new FunctionArgument("slot", ArgumentKind.Number, "Slot")
            {
                Options = slots.Slots.ToDictionary(s => (long)s.Number, s => s.IsUsed == true ? $"{s.Number} (in use)" : $"{s.Number}"),
                Default = free?.Number,
            },
        ]).ConfigureAwait(false);
        return asked!.Whole("slot")!.Value;
    }
}
