using System.Collections;

namespace CL.DeviceProtocols;

/// <summary>
/// The settings of a device. A device class has a class derived from this one, with a property for each setting that it adds in
/// its constructor with <see cref="Add"/>.
/// </summary>
/// <remarks>Going through them gives the settings that this version of the device has, and then those that only the device itself told about.</remarks>
public class DeviceSettings : DeviceSection, IEnumerable<DeviceSetting>
{
    private readonly List<DeviceSetting> _all = [];

    /// <summary>Populated sections ordered by group order, then by first appearance on this product.</summary>
    public IReadOnlyList<DeviceSettingGroup> Groups =>
        [.. this.GroupBy(s => s.Group.Key, StringComparer.Ordinal)
            .OrderBy(g => g.First().Group.Order)
            .Select(g => new DeviceSettingGroup(g.First().Group, [.. g]))];

    /// <summary>Every setting of the class, for all versions of the device.</summary>
    public IReadOnlyList<DeviceSetting> Defined => _all;

    /// <summary>The settings of the class that this version of the device has.</summary>
    public IReadOnlyList<DeviceSetting> Known
    {
        get
        {
            if (!IsAttached) return _all;
            var seen = new HashSet<object>(); // the first one that applies counts
            return [.. _all.Where(s => s.Address is { } a && seen.Add(a.Key))];
        }
    }

    /// <summary>Whether the class has every setting of the device, so that the device need not be asked which ones it has.</summary>
    public virtual bool IsComplete => false;

    /// <summary>Adds a setting.</summary>
    /// <exception cref="ArgumentException">There is one with this name for the same versions of the device.</exception>
    protected DeviceSetting Add(DeviceSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (_all.Any(s => s.Name.Equals(setting.Name, StringComparison.OrdinalIgnoreCase) && !s.Addresses.Any(a => a.IsConditional) && !setting.Addresses.Any(a => a.IsConditional)))
            throw new ArgumentException($"The setting {setting.Name} is defined twice.");
        _all.Add(setting);
        return setting;
    }

    /// <summary>
    /// The setting with a name that this version of the device has, for the properties of settings that differ between versions. When it
    /// has none of them, the last one: setting that fails.
    /// </summary>
    protected DeviceSetting Variant(string name) => Known.FirstOrDefault(s => s.Name == name) ?? _all.Last(s => s.Name == name);

    /// <summary>
    /// The settings for a purpose, which are the same for every device: <c>For(SettingPurpose.AutoOff)</c>. A purpose with parts, such
    /// as <see cref="SettingPurpose.ReportingInterval"/>, gives all of them.
    /// </summary>
    /// <param name="purpose">One of <see cref="SettingPurpose"/>, maybe with a part after a dot.</param>
    public IReadOnlyList<DeviceSetting> For(string purpose) =>
        [.. this.Where(s => s.Purpose is { } p && (p == purpose || p.StartsWith(purpose + ".", StringComparison.Ordinal)))];

    /// <summary>A setting by name, in any case.</summary>
    /// <exception cref="KeyNotFoundException">The device has no such setting.</exception>
    public DeviceSetting this[string name] => Find(name) ?? throw new KeyNotFoundException($"The device has no setting \"{name}\".");

    /// <summary>A setting by name, in any case; null when the device has none.</summary>
    public DeviceSetting? Find(string name) => this.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc/>
    public IEnumerator<DeviceSetting> GetEnumerator()
    {
        var known = Known;
        if (!IsAttached) return known.GetEnumerator();
        var discovered = Device.Link.Discover(known).ToList();
        foreach (var s in discovered) s.Attach(Device);
        return known.Concat(discovered).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    protected override void OnAttached()
    {
        foreach (var s in _all) s.Attach(Device);
    }
}
