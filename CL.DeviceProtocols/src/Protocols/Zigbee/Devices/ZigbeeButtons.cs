using CL.DeviceProtocols.Protocols.Zigbee.Driver;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>
/// The buttons of remotes and wall switches. Zigbee has no buttons: a remote sends what a lamp should do. So the buttons are named after that, and have the same
/// numbers on every device. With several endpoints, the number of the endpoint goes before them: 203 is button 3 of endpoint 2. Remotes that say it in another
/// way have a class, or their manufacturer has one (<see cref="ZigbeeManufacturer.ButtonOf"/>).
/// </summary>
/// <remarks>What the commands mean is ported from zigbee-herdsman-converters <c>converters/fromZigbee.ts</c>.</remarks>
internal static class ZigbeeButtons
{
    private const int Main = 1, Brighter = 2, Darker = 3, Tone = 4, Open = 7, Close = 8, Stop = 9, Scene = 20;

    private static readonly Dictionary<int, string> Labels = new()
    {
        [Main] = "On/off", [Brighter] = "Brighter", [Darker] = "Darker", [Tone] = "Colour", [Open] = "Open", [Close] = "Close", [Stop] = "Stop",
    };

    private static List<ZigbeeEndpoint> Controls(ZigbeeNode node) => [.. node.Endpoints.Where(e => e.Outputs.Any(ZigbeeStandard.Controls.Contains))];

    /// <summary>The buttons that a device can have, by what it says about itself.</summary>
    public static IReadOnlyList<DeviceButton> Of(ZigbeeNode node)
    {
        // Lamps and plugs name these clusters too, but never use them.
        if (node.Endpoints.Any(e => e.Inputs.Contains(ZigbeeStandard.OnOff)) && node.Kind == Zdo.NodeKind.Router) return [];
        var all = Controls(node);
        List<DeviceButton> buttons = [];
        foreach (var e in all)
        {
            void Add(params int[] keys) => buttons.AddRange(keys.Select(k => new DeviceButton(Number(all, e.Id, k), all.Count > 1 ? $"{Labels[k]} ({e.Id})" : Labels[k])));
            if (e.Outputs.Contains(ZigbeeStandard.OnOff)) Add(Main);
            if (e.Outputs.Contains(ZigbeeStandard.Level)) Add(Brighter, Darker);
            if (e.Outputs.Contains(ZigbeeStandard.Color)) Add(Tone);
            if (e.Outputs.Contains(ZigbeeStandard.Covering)) Add(Open, Close, Stop);
        }
        return buttons;
    }

    private static int Number(List<ZigbeeEndpoint> all, byte endpoint, int key) => all.Count > 1 ? endpoint * 100 + key : key;

    /// <summary>What was done, or null when a command is not from a button.</summary>
    public static (int Number, ButtonAction Action, int Presses)? Read(ZigbeeCommand c)
    {
        if (c.Header.FromServer) return null;
        var all = Controls(c.Node);
        (int, ButtonAction, int)? Is(int key, ButtonAction action, int presses = 0) => (Number(all, c.Endpoint, key), action, presses);
        switch (c.Cluster, c.Header.Command)
        {
            case (ZigbeeStandard.OnOff, 0x00 or 0x40): return Is(Main, ButtonAction.Off);
            case (ZigbeeStandard.OnOff, 0x01 or 0x41 or 0x42): return Is(Main, ButtonAction.On);
            case (ZigbeeStandard.OnOff, 0x02): return Is(Main, ButtonAction.Pressed, 1);
            case (ZigbeeStandard.Level, 0x02 or 0x06): return Is(c.Number("stepmode") == 1 ? Darker : Brighter, ButtonAction.Pressed, 1);
            case (ZigbeeStandard.Level, 0x01 or 0x05): return Hold(c.Number("movemode") == 1 ? Darker : Brighter);
            case (ZigbeeStandard.Level, 0x03 or 0x07): return Release();
            case (ZigbeeStandard.Color, 0x4C or 0x02 or 0x05 or 0x07 or 0x0A): return Is(Tone, ButtonAction.Pressed, 1);
            case (ZigbeeStandard.Color, 0x4B or 0x01 or 0x04): return c.Number("movemode") == 0 ? Release() : Hold(Tone);
            case (ZigbeeStandard.Color, 0x47): return Release();
            case (ZigbeeStandard.Covering, 0x00): return Is(Open, ButtonAction.Pressed, 1);
            case (ZigbeeStandard.Covering, 0x01): return Is(Close, ButtonAction.Pressed, 1);
            case (ZigbeeStandard.Covering, 0x02): return Is(Stop, ButtonAction.Pressed, 1);
            case (ZigbeeStandard.Scenes, 0x05) when c.Number("sceneid") is { } scene: return Is(Scene + (int)scene, ButtonAction.Pressed, 1);
            default: return null;
        }

        (int, ButtonAction, int)? Hold(int key)
        {
            c.Node.HeldButton = Number(all, c.Endpoint, key);
            return (c.Node.HeldButton.Value, ButtonAction.Held, 0);
        }
        // It does not say which one: it is the one that was held.
        (int, ButtonAction, int)? Release()
        {
            if (c.Node.HeldButton is not { } held) return null;
            c.Node.HeldButton = null;
            return (held, ButtonAction.Released, 0);
        }
    }
}
