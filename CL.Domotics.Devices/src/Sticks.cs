namespace CL.Domotics.Devices;

/// <summary>
/// The USB sticks that are recognised before anything is sent to them. The IDs are those that Home Assistant uses to find them
/// (<c>homeassistant/generated/usb.py</c>). A stick that is not here works too: it is chosen by hand, and says itself what it is.
/// </summary>
public static class Sticks
{
    // Chips that many makers use: only with a word in the name it is clear what it is.
    private const ushort SiliconLabs = 0x10C4, Cp210x = 0xEA60, HubZ = 0x8A2A, Qinheng = 0x1A86, Ch340 = 0x7523, Ch9102 = 0x55D4, Ftdi = 0x0403, Ft230x = 0x6015, Espressif = 0x303A;

    /// <summary>All of them. The first one that fits counts.</summary>
    public static IReadOnlyList<StickEntry> All { get; } =
    [
        // Z-Wave
        new(0x0658, 0x0200, "Generic Z-Wave USB stick", ProtocolNames.ZWave), // every stick with a 500 series chip; which one it is, it says itself
        new(Espressif, 0x4001, "Home Assistant Connect ZWA-2", ProtocolNames.ZWave) { Words = ["zwa-2"] },
        new(SiliconLabs, Cp210x, "SONOFF Z-Wave stick", ProtocolNames.ZWave) { Words = ["sonoff", "zwave"] },
        new(SiliconLabs, HubZ, "HUSBZB-1, Z-Wave part", ProtocolNames.ZWave) { Words = ["z-wave"] },

        // Zigbee
        new(SiliconLabs, HubZ, "HUSBZB-1, Zigbee part", ProtocolNames.Zigbee) { Words = ["zigbee"] },
        new(Espressif, 0x4001, "Home Assistant Connect ZBT-2", ProtocolNames.Zigbee) { Words = ["zbt-2"] },
        new(Espressif, 0x831A, "Home Assistant Connect ZBT-2", ProtocolNames.Zigbee) { Words = ["zbt-2"] },
        new(SiliconLabs, Cp210x, "Home Assistant Connect ZBT-1", ProtocolNames.Zigbee) { Words = ["zbt-1"] },
        new(SiliconLabs, Cp210x, "Home Assistant SkyConnect", ProtocolNames.Zigbee) { Words = ["skyconnect"] },
        new(SiliconLabs, Cp210x, "SONOFF Zigbee stick Plus", ProtocolNames.Zigbee) { Words = ["sonoff", "plus"] },
        new(Qinheng, Ch9102, "SONOFF Zigbee stick Plus", ProtocolNames.Zigbee) { Words = ["sonoff", "plus"] },
        new(SiliconLabs, Cp210x, "SONOFF Zigbee stick Max", ProtocolNames.Zigbee) { Words = ["sonoff", "max"] },
        new(Espressif, 0x4001, "SONOFF Zigbee stick Max", ProtocolNames.Zigbee) { Words = ["sonoff", "max"] },
        new(Espressif, 0x83F3, "SONOFF Zigbee stick Max", ProtocolNames.Zigbee) { Words = ["sonoff", "max"] },
        new(SiliconLabs, Cp210x, "SONOFF Zigbee stick Lite", ProtocolNames.Zigbee) { Words = ["sonoff", "lite"] },
        new(SiliconLabs, Cp210x, "SMLIGHT SLZB-07", ProtocolNames.Zigbee) { Words = ["slzb-07"] },
        new(SiliconLabs, Cp210x, "TubesZB coordinator", ProtocolNames.Zigbee) { Words = ["tubeszb"] },
        new(Qinheng, Ch340, "TubesZB coordinator", ProtocolNames.Zigbee) { Words = ["tubeszb"] },
        new(Qinheng, Ch340, "ZigStar stick", ProtocolNames.Zigbee) { Words = ["zigstar"] },
        new(0x1CF1, 0x0030, "ConBee II or III", ProtocolNames.Zigbee) { Words = ["conbee"] },
        new(Ftdi, Ft230x, "ConBee", ProtocolNames.Zigbee) { Words = ["conbee"] },
        new(Ftdi, Ft230x, "ZiGate", ProtocolNames.Zigbee) { Words = ["zigate"] },
        new(SiliconLabs, Cp210x, "ZiGate", ProtocolNames.Zigbee) { Words = ["zigate"] },
        new(SiliconLabs, 0x8B34, "Bitron BV 2010/10", ProtocolNames.Zigbee) { Words = ["bv 2010/10"] },
        new(SiliconLabs, Cp210x, "Texas Instruments CC2652 stick", ProtocolNames.Zigbee) { Words = ["2652"] },
    ];
}
