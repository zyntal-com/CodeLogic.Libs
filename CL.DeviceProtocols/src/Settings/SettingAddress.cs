namespace CL.DeviceProtocols;

/// <summary>Where a setting is in the device. Each protocol has its own kind, e.g. a parameter number.</summary>
/// <param name="Protocol">The protocol, one of <see cref="ProtocolNames"/>.</param>
public abstract record SettingAddress(string Protocol)
{
    /// <summary>What tells it from others: of several settings with the same key, the first one that the device has counts.</summary>
    public abstract object Key { get; }

    /// <summary>Settings of the same group are written one after the other, e.g. the parts of one parameter.</summary>
    public virtual object Group => Key;

    /// <summary>Whether only some versions of the device have it. Several settings may then have the same name.</summary>
    public virtual bool IsConditional => false;

    /// <summary>The numbers that fit, or null when it does not take numbers: every value is then passed on as it is.</summary>
    public abstract (long Min, long Max)? Range { get; }
}
