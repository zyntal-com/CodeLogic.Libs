using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>A setting that is a configuration parameter, or a part of one.</summary>
/// <param name="Number">The parameter number.</param>
/// <param name="Size">Bytes of the parameter: 1, 2 or 4 (3 for the few devices that use it).</param>
/// <param name="BitMask">The bits of a part, or null for the whole parameter.</param>
/// <param name="Endpoint">The endpoint that has the parameter.</param>
public sealed record ZWaveParameter(int Number, int Size = 1, long? BitMask = null, byte Endpoint = 0) : SettingAddress(ProtocolNames.ZWave)
{
    /// <summary>Whether it is unsigned. A part with more than one bit has a sign unless this is set.</summary>
    public bool IsUnsigned { get; init; }

    /// <summary>The versions of the device that have it, or null for all.</summary>
    public Func<DeviceTraits, bool>? When { get; init; }

    /// <summary>The first firmware that has it, or null.</summary>
    public Version? FirmwareMin { get; init; }

    /// <summary>The last firmware that has it, or null.</summary>
    public Version? FirmwareMax { get; init; }

    /// <summary>The value it stands for.</summary>
    public ValueId Id => ConfigurationCc.ParamValue(Number, BitMask, Endpoint);

    /// <inheritdoc/>
    public override object Key => Id;

    /// <inheritdoc/>
    public override object Group => (Number, Endpoint);

    /// <inheritdoc/>
    public override (long Min, long Max)? Range => BitMask is { } mask ? ConfigurationCc.PartialLimits(mask, IsSignedPart) : RangeOf(Size, IsUnsigned);

    /// <inheritdoc/>
    public override bool IsConditional => When is not null || FirmwareMin is not null || FirmwareMax is not null;

    /// <summary>Whether a version of the device has it. With an unknown firmware only settings of every version count.</summary>
    public bool AppliesTo(DeviceTraits traits) => (When is null || When(traits)) && (traits.Firmware is not { } firmware
        ? FirmwareMin is null && FirmwareMax is null
        : (FirmwareMin is null || DeviceTraits.Compare(firmware, FirmwareMin) >= 0) && (FirmwareMax is null || DeviceTraits.Compare(firmware, FirmwareMax) <= 0));

    internal bool IsSignedPart => BitMask is { } mask && ConfigurationCc.IsSignedPartial(mask, IsUnsigned);

    /// <summary>The numbers that fit in a parameter of this size.</summary>
    internal static (long Min, long Max) RangeOf(int size, bool unsigned) => unsigned
        ? (0, (1L << (8 * size)) - 1)
        : (-(1L << (8 * size - 1)), (1L << (8 * size - 1)) - 1);
}

/// <summary>A setting that is another value of the node, e.g. the wake-up interval.</summary>
/// <param name="Id">The value.</param>
public sealed record ZWaveValue(ValueId Id) : SettingAddress(ProtocolNames.ZWave)
{
    /// <inheritdoc/>
    public override object Key => Id;

    /// <inheritdoc/>
    public override (long Min, long Max)? Range => null;
}
