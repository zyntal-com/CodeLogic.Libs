namespace CL.DeviceProtocols.Protocols.ZWave.Controller;

/// <summary>
/// Maps a 500-series (and older) protocol version to its Z-Wave SDK version. From SDK 7 on the protocol version is
/// the SDK version.
/// </summary>
/// <remarks>Ported from zwave-js <c>controller/ZWaveSDKVersions.ts</c> (INS13954-13, chapter 7). Table generated from it.</remarks>
public static class ZWaveSdkVersions
{
    // zwave-js looks entries up with find(): the first match wins ("6.01" appears twice).
    private static readonly (string Protocol, string Sdk)[] Table =
    [
        ("6.10", "6.84.0"),
        ("6.09", "6.82.1"),
        ("6.08", "6.82.0"),
        ("6.07", "6.81.6"),
        ("6.06", "6.81.5"),
        ("6.05", "6.81.4"),
        ("6.04", "6.81.3"),
        ("6.03", "6.81.2"),
        ("6.02", "6.81.1"),
        ("6.01", "6.81.0"),
        ("6.01", "6.80.0-beta"),
        ("5.03", "6.71.3"),
        ("5.02", "6.71.2"),
        ("4.61", "6.71.1"),
        ("4.60", "6.71.0"),
        ("4.45", "6.70.1-beta"),
        ("4.28", "6.70.0-beta"),
        ("4.62", "6.61.1"),
        ("4.33", "6.61.0"),
        ("4.12", "6.60.0-beta"),
        ("4.54", "6.51.10"),
        ("4.38", "6.51.9"),
        ("4.34", "6.51.8"),
        ("4.24", "6.51.7"),
        ("4.05", "6.51.6"),
        ("4.01", "6.51.4"),
        ("3.99", "6.51.3"),
        ("3.95", "6.51.2"),
        ("3.92", "6.51.1"),
        ("3.83", "6.51.0"),
        ("3.79", "6.50.1"),
        ("3.71", "6.50.0"),
        ("3.35", "6.10.0"),
        ("3.41", "6.2.0"),
        ("3.37", "6.1.3"),
        ("3.33", "6.1.2"),
        ("3.10", "6.1.0"),
        ("3.07", "6.0.5-beta"),
        ("3.06", "6.0.4-beta"),
        ("3.04", "6.0.3-beta"),
        ("3.03", "6.0.2-beta"),
        ("2.99", "6.0.1-beta"),
        ("2.96", "6.0.0-beta"),
        ("3.28", "5.3.0"),
        ("2.78", "5.2.3"),
        ("2.64", "5.2.2"),
        ("2.51", "5.2.1"),
        ("2.48", "5.2.0"),
        ("2.36", "5.1.0"),
        ("2.22", "5.0.1-beta"),
        ("2.16", "5.0.0-beta"),
        ("3.67", "4.55.0"),
        ("3.52", "4.54.2"),
        ("3.42", "4.54.1"),
        ("3.40", "4.54.0"),
        ("3.36", "4.53.1"),
        ("3.34", "4.53.0"),
        ("3.22", "4.52.1"),
        ("3.20", "4.52.0"),
        ("2.97", "4.51.0"),
    ];

    private static readonly Dictionary<string, string> ProtocolToSdk = BuildLookup();

    private static Dictionary<string, string> BuildLookup()
    {
        var ret = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (protocol, sdk) in Table) ret.TryAdd(protocol, sdk);
        return ret;
    }

    /// <summary>
    /// The SDK version for a protocol version such as <c>"Z-Wave 6.09"</c> (from GetControllerVersion) or
    /// <c>"6.9.0"</c> (from GetProtocolVersion). Unknown versions map to themselves without leading zeros.
    /// </summary>
    public static Version ToSdkVersion(string protocolVersion)
    {
        var v = protocolVersion.StartsWith("Z-Wave ", StringComparison.Ordinal) ? protocolVersion[7..] : protocolVersion;
        var parts = v.Split(".");
        var legacy = parts.Length >= 2 ? $"{parts[0]}.{parts[1].PadLeft(2, '0')}" : v;
        if (ProtocolToSdk.TryGetValue(legacy, out var sdk)) return Version.Parse(sdk.Split('-')[0]);
        var numbers = parts.Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        return numbers.Length switch
        {
            0 or 1 => new Version(numbers.FirstOrDefault(), 0),
            2 => new Version(numbers[0], numbers[1]),
            _ => new Version(numbers[0], numbers[1], numbers[2]),
        };
    }
}
