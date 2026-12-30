using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Catalog.Fibaro;

/// <summary>
/// Fibaro's own commands for venetian blinds (Roller Shutter 2 and 3): the position of the blind and the angle of its slats. The
/// values are <see cref="Position"/> and <see cref="Tilt"/>, which can be set and read like every other value.
/// </summary>
// Ported from zwave-js cc/manufacturerProprietary/FibaroCC.ts (MIT).
public sealed class FibaroBlinds() : ZWaveFeature("blinds")
{
    private const ushort ManufacturerId = 0x010F;
    private const byte VenetianBlind = 0x26, Set = 0x01, Get = 0x02, Report = 0x03, HasPosition = 0b10, HasTilt = 0b01;

    /// <summary>The position of the blind: 0 (closed) to 99 (open).</summary>
    public static ValueId Position { get; } = new(CommandClasses.ManufacturerProprietary, 0, "fibaro", "venetianBlindsPosition");

    /// <summary>The angle of the slats: 0 to 99.</summary>
    public static ValueId Tilt { get; } = new(CommandClasses.ManufacturerProprietary, 0, "fibaro", "venetianBlindsTilt");

    /// <inheritdoc/>
    public override IReadOnlyList<DeviceFunction> Functions =>
    [
        new DeviceFunction("setTilt", "Set the angle of the slats", async (a, ct) =>
        {
            var r = await SetTiltAsync((int)a.Number("tilt")!.Value, ct).ConfigureAwait(false);
            return r.IsFailure ? r.Error! : new DeviceFunctionResult("The slats turn.");
        }, new FunctionArgument("tilt", ArgumentKind.Number, "Angle") { Min = 0, Max = 100, Unit = "%" }),
    ];

    /// <summary>Turns the slats.</summary>
    /// <param name="percent">0 to 100.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> SetTiltAsync(int percent, CancellationToken cancellationToken = default) =>
        Driver.SetValueAsync(Node.Id, Tilt, Math.Min(percent, 99), null, cancellationToken);

    /// <inheritdoc/>
    public override CcDefinition? GetDefinition(CommandClasses cc) => cc != CommandClasses.ManufacturerProprietary ? null : ManufacturerProprietaryCc.Definition with
    {
        SetValue = (id, value, _) =>
        {
            var isPosition = id.PropertyKey == Position.PropertyKey;
            if (id.Property != Position.Property || (!isPosition && id.PropertyKey != Tilt.PropertyKey)) return null;
            var level = Convert.ToByte(value, System.Globalization.CultureInfo.InvariantCulture);
            if (level > 99) throw new ArgumentException("The value must be between 0 and 99.");
            return Command([VenetianBlind, Set, isPosition ? HasPosition : HasTilt, isPosition ? level : (byte)0, isPosition ? (byte)0 : level]);
        },
        PollValue = id => id.Property == Position.Property ? Command([VenetianBlind, Get], expectsResponse: true) : null,
    };

    /// <inheritdoc/>
    public override bool OnCommandReceived(CommandClass command)
    {
        if (command is not ManufacturerProprietaryCommand { ManufacturerId: ManufacturerId, Data: { Length: >= 5 } data }) return false;
        var bytes = data.Span;
        if (bytes[0] != VenetianBlind || bytes[1] != Report) return false;
        if ((bytes[2] & HasPosition) != 0) Store(Position, "Venetian blinds position", bytes[3]);
        if ((bytes[2] & HasTilt) != 0) Store(Tilt, "Venetian blinds tilt", bytes[4]);
        return true;
    }

    /// <inheritdoc/>
    public override async Task OnInterviewCompleteAsync(CancellationToken cancellationToken)
    {
        if (Node.Supports(CommandClasses.ManufacturerProprietary)) _ = await Driver.PollValueAsync(Node.Id, Position, cancellationToken).ConfigureAwait(false);
    }

    private void Store(ValueId id, string label, byte value) => Driver.StoreValue(Node, new ValueUpdate(id, value <= 99 ? (int)value : null,
        new ValueMetadata { Kind = ValueKind.Number, Readable = true, Writeable = true, Label = label, Min = 0, Max = 99 }));

    private static ManufacturerProprietaryCommand Command(byte[] data, bool expectsResponse = false) => new(ManufacturerId, data, expectsResponse);
}
