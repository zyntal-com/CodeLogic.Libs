using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;

namespace CL.DeviceProtocols.Catalog.IKEA;

/// <summary>What the remotes of IKEA do in their own way: the arrows to the left and right have commands of their own.</summary>
/// <remarks>Ported from zigbee-herdsman-converters <c>lib/ikea.ts</c>.</remarks>
public sealed class IkeaManufacturer : ZigbeeManufacturer
{
    private const ushort Code = 0x117C, Scenes = 0x0005;

    /// <summary>The number of the arrow to the left.</summary>
    public const int Left = 11;

    /// <summary>The number of the arrow to the right.</summary>
    public const int Right = 12;

    // Which arrow is held: letting go does not say it.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ZigbeeNode, StrongBox> _held = [];
    private sealed class StrongBox { public int Button; }

    /// <inheritdoc/>
    public override bool Includes(ZigbeeNode node) => node?.ManufacturerCode == Code;

    /// <inheritdoc/>
    public override IReadOnlyList<DeviceButton> ButtonsOf(ZigbeeNode node, IReadOnlyList<DeviceButton> usual)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(usual);
        return usual.Count > 0 && node.Endpoints.Any(e => e.Outputs.Contains(Scenes)) ? [.. usual, new DeviceButton(Left, "Left"), new DeviceButton(Right, "Right")] : usual;
    }

    /// <inheritdoc/>
    public override (int Button, ButtonAction Action, int Presses)? ButtonOf(ZigbeeCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command is not { Cluster: Scenes, Header: { IsGeneral: false, Manufacturer: Code } }) return null;
        var value = command.Payload.Length >= 2 ? command.Payload[0] | command.Payload[1] << 8 : 0;
        var held = _held.GetOrCreateValue(command.Node);
        switch (command.Header.Command)
        {
            // 2 comes when the button in the middle is held, which says that itself.
            case 0x07 when value != 2: return (value == 257 ? Left : Right, ButtonAction.Pressed, 1);
            case 0x08: return (held.Button = value == 3329 ? Left : Right, ButtonAction.Held, 0);
            case 0x09 when held.Button != 0:
                var button = held.Button;
                held.Button = 0;
                return (button, ButtonAction.Released, 0);
            default: return null;
        }
    }
}
