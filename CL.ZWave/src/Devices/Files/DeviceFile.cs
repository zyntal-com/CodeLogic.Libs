using System.Text.Json;
using CL.ZWave.Cc;

namespace CL.ZWave.Devices.Files;

/// <summary>
/// A <c>&lt;device&gt;.json</c> file: how the driver treats one product family. Read with
/// <see cref="DeviceFileReader"/>; the format is described in <c>CL.ZWave/devices/README.md</c>.
/// </summary>
public sealed record DeviceFile
{
    /// <summary>Unique ID, <c>&lt;manufacturer-folder&gt;/&lt;file-base&gt;</c>, e.g. <c>wintop/mini-keypad-rfid</c>.</summary>
    public required string Id { get; init; }

    /// <summary>Manufacturer name.</summary>
    public required string Manufacturer { get; init; }

    /// <summary>Product name.</summary>
    public required string Name { get; init; }

    /// <summary>Short description.</summary>
    public string? Description { get; init; }

    /// <summary>Where the data comes from (attribution).</summary>
    public string? Credits { get; init; }

    /// <summary>Notes for people (quirks, how to wake the device, ...); not used by the driver.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The products the file applies to (at least one).</summary>
    public required IReadOnlyList<DeviceFileMatch> Match { get; init; }

    /// <summary>Interview adjustments.</summary>
    public DeviceInterviewOptions Interview { get; init; } = new();

    /// <summary>Association groups (the lifeline among them).</summary>
    public IReadOnlyList<DeviceAssociation> Associations { get; init; } = [];

    /// <summary>Configuration parameters.</summary>
    public IReadOnlyList<DeviceParameter> Parameters { get; init; } = [];

    /// <summary>Metadata overrides and preset values.</summary>
    public IReadOnlyList<DeviceValueOverride> Values { get; init; } = [];

    /// <summary>Values to refresh every time the device wakes up.</summary>
    public IReadOnlyList<ValueId> QueryOnWakeup { get; init; } = [];

    /// <summary>Values to read every so often for devices that do not report them (used only when polling is on).</summary>
    public IReadOnlyList<DevicePoll> Poll { get; init; } = [];

    /// <summary>Fixes for a device that does not follow the specification.</summary>
    public Compat.DeviceCompat Compat { get; init; } = Devices.Compat.DeviceCompat.None;

    /// <summary>Device workflows, each a generic feature type (see <see cref="Features.FeatureRegistry"/>).</summary>
    public IReadOnlyList<DeviceFeatureConfig> Features { get; init; } = [];

    /// <summary>Where the file came from (resource name or path), for messages.</summary>
    public string Source { get; init; } = "";

    /// <summary>The parameters that apply to a firmware version (all without a range when it is unknown).</summary>
    public IEnumerable<DeviceParameter> ParametersFor(Version? firmware) => Parameters.Where(p => p.AppliesTo(firmware));

    /// <summary>The parameter with this number (whole parameter, not a partial) for a firmware version, or null.</summary>
    public DeviceParameter? Parameter(int number, Version? firmware = null) =>
        ParametersFor(firmware).FirstOrDefault(p => p.Number == number && p.BitMask is null);
}

/// <summary>A product the file applies to; product type, product ID and firmware are optional.</summary>
/// <param name="ManufacturerId">Manufacturer ID.</param>
/// <param name="ProductType">Product type, or null for any.</param>
/// <param name="ProductId">Product ID, or null for any.</param>
/// <param name="FirmwareMin">Lowest firmware (inclusive), or null.</param>
/// <param name="FirmwareMax">Highest firmware (inclusive), or null.</param>
public sealed record DeviceFileMatch(ushort ManufacturerId, ushort? ProductType, ushort? ProductId, Version? FirmwareMin = null, Version? FirmwareMax = null)
{
    /// <summary>
    /// Whether the node matches. An unknown <paramref name="firmware"/> matches any range, because the firmware
    /// version is not always known when the file is chosen.
    /// </summary>
    public bool Matches(DeviceId id, Version? firmware) =>
        id.ManufacturerId == ManufacturerId
        && (ProductType is null || ProductType == id.ProductType)
        && (ProductId is null || ProductId == id.ProductId)
        && (firmware is null || ((FirmwareMin is null || firmware >= FirmwareMin) && (FirmwareMax is null || firmware <= FirmwareMax)));
}

/// <summary>Interview adjustments.</summary>
public sealed record DeviceInterviewOptions
{
    /// <summary>CCs left out of the interview.</summary>
    public IReadOnlyList<CL.ZWave.Core.CommandClasses> Skip { get; init; } = [];

    /// <summary>User code handling on a first interview, or null for the global setting.</summary>
    public UserCodeAction? UserCodes { get; init; }

    /// <summary>Read the listed parameters after the interview (needed for Configuration CC V1/V2). Default true.</summary>
    public bool ReadParameters { get; init; } = true;
}

/// <summary>A value that is read at an interval, for devices that do not report it by themselves.</summary>
/// <param name="Value">The value to read.</param>
/// <param name="Seconds">Interval, at least <see cref="MinSeconds"/>.</param>
public sealed record DevicePoll(ValueId Value, int Seconds)
{
    /// <summary>The shortest interval allowed; it protects the radio.</summary>
    public const int MinSeconds = 60;
}

/// <summary>An association group.</summary>
/// <param name="Group">Group number (1–255).</param>
/// <param name="Label">Label.</param>
/// <param name="MaxNodes">Maximum number of nodes, or null.</param>
/// <param name="Lifeline">Whether the controller must be in this group.</param>
public sealed record DeviceAssociation(int Group, string Label, int? MaxNodes, bool Lifeline);

/// <summary>One choice of a parameter.</summary>
/// <param name="Value">The value.</param>
/// <param name="Label">The label.</param>
public sealed record ParameterOption(long Value, string Label);

/// <summary>A configuration parameter.</summary>
public sealed record DeviceParameter
{
    /// <summary>Parameter number.</summary>
    public required int Number { get; init; }

    /// <summary>Bit mask of a partial parameter, or null for the whole parameter.</summary>
    public long? BitMask { get; init; }

    /// <summary>Label.</summary>
    public required string Label { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>Size in bytes: 1, 2 or 4 (3 for the few devices that use it).</summary>
    public int Size { get; init; } = 1;

    /// <summary>Lowest value.</summary>
    public long? Min { get; init; }

    /// <summary>Highest value.</summary>
    public long? Max { get; init; }

    /// <summary>Factory default.</summary>
    public long? Default { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Whether the value is unsigned.</summary>
    public bool Unsigned { get; init; }

    /// <summary>Read-only.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Write-only (cannot be read back).</summary>
    public bool WriteOnly { get; init; }

    /// <summary>Only for experts.</summary>
    public bool Advanced { get; init; }

    /// <summary>Whether values other than the options may be entered.</summary>
    public bool AllowManualEntry { get; init; } = true;

    /// <summary>Named values.</summary>
    public IReadOnlyList<ParameterOption> Options { get; init; } = [];

    /// <summary>The value recommended with CL.ZWave, and why; null when the default is fine.</summary>
    public Recommendation? Recommended { get; init; }

    /// <summary>Lowest firmware the definition applies to, or null.</summary>
    public Version? FirmwareMin { get; init; }

    /// <summary>Highest firmware the definition applies to, or null.</summary>
    public Version? FirmwareMax { get; init; }

    /// <summary>
    /// Whether the definition applies to <paramref name="firmware"/>. With an unknown firmware only definitions
    /// without a range apply.
    /// </summary>
    public bool AppliesTo(Version? firmware) => firmware is null
        ? FirmwareMin is null && FirmwareMax is null
        : (FirmwareMin is null || firmware >= FirmwareMin) && (FirmwareMax is null || firmware <= FirmwareMax);

    /// <summary>The value ID of the parameter.</summary>
    public ValueId ValueId => Cc.Application.ConfigurationCc.ParamValue(Number, BitMask);
}

/// <summary>A metadata override, preset or recommendation for one value.</summary>
/// <param name="Value">The value.</param>
/// <param name="Metadata">Fields to override (null fields keep the interview's metadata).</param>
/// <param name="Preset">A value set before the interview; the interviewer then trusts it instead of probing.</param>
/// <param name="Recommended">The value recommended with CL.ZWave (e.g. a wake-up interval), and why.</param>
public sealed record DeviceValueOverride(ValueId Value, ValueMetadataOverride? Metadata, JsonElement? Preset, Recommendation? Recommended = null);

/// <summary>A setting recommended for a device with CL.ZWave.</summary>
/// <param name="Value">The recommended value.</param>
/// <param name="Reason">Why, for people (shown next to the setting).</param>
public sealed record Recommendation(JsonElement Value, string Reason);

/// <summary>Metadata fields a device file can override.</summary>
public sealed record ValueMetadataOverride
{
    /// <summary>Label.</summary>
    public string? Label { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>Lowest value.</summary>
    public double? Min { get; init; }

    /// <summary>Highest value.</summary>
    public double? Max { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Whether the value can be written.</summary>
    public bool? Writeable { get; init; }

    /// <summary>Named states.</summary>
    public IReadOnlyDictionary<long, string>? States { get; init; }

    /// <summary>Applies the overrides to <paramref name="metadata"/>.</summary>
    public ValueMetadata ApplyTo(ValueMetadata? metadata)
    {
        var m = metadata ?? new ValueMetadata();
        return m with
        {
            Label = Label ?? m.Label,
            Description = Description ?? m.Description,
            Min = Min ?? m.Min,
            Max = Max ?? m.Max,
            Unit = Unit ?? m.Unit,
            Writeable = Writeable ?? m.Writeable,
            States = States ?? m.States,
        };
    }
}

/// <summary>A feature entry: its type, its ID within the file and its settings (validated by the feature type).</summary>
/// <param name="Type">Feature type name, e.g. <c>credentialSlots</c>.</param>
/// <param name="Id">ID used by the app file (<c>"feature": "slots"</c>).</param>
/// <param name="Settings">The whole entry as JSON.</param>
public sealed record DeviceFeatureConfig(string Type, string Id, JsonElement Settings);
