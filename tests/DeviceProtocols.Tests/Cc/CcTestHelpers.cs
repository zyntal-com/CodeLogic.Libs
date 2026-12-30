using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

/// <summary>Helpers for CC tests: serialize with a given version, parse bytes back.</summary>
internal static class CcTest
{
    /// <summary>A context where every CC of node 2 has <paramref name="version"/>.</summary>
    public static CcContext Context(byte version = 1) => new()
    {
        OwnNodeId = 1,
        HomeId = 0xC0FFEE01,
        GetSupportedVersion = (_, _, _) => version,
    };

    /// <summary>Serializes for node 2 and returns uppercase hex.</summary>
    public static string Hex(CommandClass cc, byte version = 1)
    {
        if (cc.NodeId == 0) cc.NodeId = 2;
        return Convert.ToHexString(cc.Serialize(Context(version)));
    }

    /// <summary>Parses hex as a command from node 2 and asserts the type.</summary>
    public static T Parse<T>(string hex, byte version = 1) where T : CommandClass
    {
        var cc = CcRegistry.Parse(Convert.FromHexString(hex), 2, Context(version));
        if (cc is UnknownCommand u && typeof(T) != typeof(UnknownCommand))
            Assert.Fail($"Parsed as unknown command{(u.Reason is null ? "" : $": {u.Reason}")}.");
        return Assert.IsType<T>(cc);
    }

    /// <summary>The values a command reports, as a dictionary.</summary>
    public static Dictionary<ValueId, object?> Values(CommandClass cc) => cc.GetValues().ToDictionary(v => v.Id, v => v.Value);
}
