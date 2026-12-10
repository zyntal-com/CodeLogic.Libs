namespace CL.Zwave.Devices;

/// <summary>
/// The device handlers that ship with CL.Zwave. Applications add their own through
/// <c>ZwaveDriverOptions.Devices</c> (or <c>ZwaveLibrary.Devices</c>); those are checked first, so they can also
/// replace a built-in one.
/// </summary>
public static class DeviceDefinitions
{
    /// <summary>All built-in definitions.</summary>
    public static IReadOnlyList<DeviceDefinition> BuiltIn { get; } =
    [
        Wintop.MiniKeypadRfid.Device,
    ];

    /// <summary>The first definition (from <paramref name="custom"/>, then the built-in ones) that matches.</summary>
    public static DeviceDefinition? Find(DeviceId id, IEnumerable<DeviceDefinition>? custom = null) =>
        (custom ?? []).Concat(BuiltIn).FirstOrDefault(d => d.Matches(id));
}
