using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;

namespace CL.DeviceProtocols.Catalog.Philips;

/// <summary>What the switches of Philips Hue do in their own way: they say which button it was, and how it was pressed.</summary>
/// <remarks>Ported from zigbee-herdsman-converters <c>lib/philips.ts</c>.</remarks>
public sealed class HueManufacturer : ZigbeeManufacturer
{
    private const ushort Code = 0x100B, Buttons = 0xFC00;

    /// <inheritdoc/>
    public override bool Includes(ZigbeeNode node) => node?.ManufacturerCode == Code;

    /// <inheritdoc/>
    // The number of the button, three bytes, and how: 0 pressed, 1 held, 2 let go after a short press, 3 after a long one.
    public override (int Button, ButtonAction Action, int Presses)? ButtonOf(ZigbeeCommand command) =>
        command is not { Cluster: Buttons, Header: { IsGeneral: false, Command: 0 }, Payload: [var button, _, _, _, var how, ..] } ? null
        : how switch { 1 => (button, ButtonAction.Held, 0), 2 => (button, ButtonAction.Pressed, 1), 3 => (button, ButtonAction.Released, 0), _ => null };
}
