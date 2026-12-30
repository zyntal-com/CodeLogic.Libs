using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>
/// What tells one version of a product from another: its IDs and its firmware. Settings, fixes and texts that not every version has
/// ask it. With an unknown firmware every question about it is answered with no.
/// </summary>
/// <param name="Id">Manufacturer, product type and product ID, or null when they are not known.</param>
/// <param name="Firmware">The firmware version, or null when it is not known.</param>
/// <param name="Sdk">The version of the Z-Wave SDK it was built with, or null when it is not known.</param>
public readonly record struct DeviceTraits(DeviceId? Id, Version? Firmware, Version? Sdk = null)
{
    /// <summary>The traits of a node, as far as they are known.</summary>
    public static DeviceTraits Of(ZWaveNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var firmware = node.GetValue(new ValueId(CommandClasses.Version, 0, "firmwareVersions")) is IEnumerable<string> all ? Parse(all.FirstOrDefault()) : null;
        // The Version report has no patch number. The application version of newer devices has one, and is the firmware version
        // when it starts with the same numbers (as zwave-js takes it).
        if (firmware is not null && Parse(node.GetValue(new ValueId(CommandClasses.Version, 0, "applicationVersion")) as string) is { Build: >= 0 } application
            && application.Major == firmware.Major && application.Minor == firmware.Minor)
        {
            firmware = application;
        }
        return new DeviceTraits(DeviceId.Of(node), firmware, Parse(node.GetValue(new ValueId(CommandClasses.Version, 0, "sdkVersion")) as string));
    }

    /// <summary>The traits of the device that an info belongs to, for texts that not every version has; none for a product in a catalogue.</summary>
    public static DeviceTraits Of(DeviceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.IsAttached && info.Device is { IsLinked: true, Link: ZWaveLink link } ? Of(link.Node) : default;
    }

    /// <summary>Whether the product type is this one.</summary>
    public bool HasProductType(int type) => Id?.ProductType == type;

    /// <summary>Whether the product ID is this one.</summary>
    public bool HasProductId(int id) => Id?.ProductId == id;

    /// <summary>Whether the firmware is this version or a later one.</summary>
    public bool FirmwareAtLeast(int major, int minor, int patch = 0) => Compare(Firmware, major, minor, patch) >= 0;

    /// <summary>Whether the firmware is later than this version.</summary>
    public bool FirmwareAbove(int major, int minor, int patch = 0) => Compare(Firmware, major, minor, patch) > 0;

    /// <summary>Whether the firmware is this version or an earlier one.</summary>
    public bool FirmwareAtMost(int major, int minor, int patch = 0) => Compare(Firmware, major, minor, patch) <= 0;

    /// <summary>Whether the firmware is earlier than this version.</summary>
    public bool FirmwareBelow(int major, int minor, int patch = 0) => Compare(Firmware, major, minor, patch) < 0;

    /// <summary>Whether the firmware is exactly this version.</summary>
    public bool FirmwareIs(int major, int minor, int patch = 0) => Compare(Firmware, major, minor, patch) == 0;

    /// <summary>Whether the firmware is known, and another version than this one.</summary>
    public bool FirmwareIsNot(int major, int minor, int patch = 0) => Compare(Firmware, major, minor, patch) is not (null or 0);

    /// <summary>Whether the SDK is this version or a later one.</summary>
    public bool SdkAtLeast(int major, int minor, int patch = 0) => Compare(Sdk, major, minor, patch) >= 0;

    /// <summary>Whether the SDK is this version or an earlier one.</summary>
    public bool SdkAtMost(int major, int minor, int patch = 0) => Compare(Sdk, major, minor, patch) <= 0;

    /// <summary>Whether the SDK is earlier than this version.</summary>
    public bool SdkBelow(int major, int minor, int patch = 0) => Compare(Sdk, major, minor, patch) < 0;

    /// <summary>Whether the SDK is exactly this version.</summary>
    public bool SdkIs(int major, int minor, int patch = 0) => Compare(Sdk, major, minor, patch) == 0;

    // "1.2" and "1.2.0" are the same version here; System.Version sees a difference.
    internal static int? Compare(Version? version, int major, int minor, int patch) =>
        version is null ? null : new Version(version.Major, version.Minor, Math.Max(version.Build, 0)).CompareTo(new Version(major, minor, patch));

    internal static int Compare(Version a, Version b) => Compare(a, b.Major, b.Minor, Math.Max(b.Build, 0))!.Value;

    private static Version? Parse(string? text) => Version.TryParse(text, out var v) ? v : null;
}
