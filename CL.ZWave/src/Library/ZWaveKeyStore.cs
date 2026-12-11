using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.ZWave.Library;

/// <summary>
/// The network keys, kept in <c>keys.json</c> in the library's data directory and never in the config or the logs.
/// Missing keys are generated on first start. To take over an existing network, put its keys in the file (hex, 32
/// characters each) before starting.
/// </summary>
/// <example>
/// <code>
/// {
///   "S2Unauthenticated": "...", "S2Authenticated": "...", "S2AccessControl": "...", "S0Legacy": "...",
///   "LongRangeS2Authenticated": "...", "LongRangeS2AccessControl": "..."
/// }
/// </code>
/// </example>
public sealed class ZWaveKeyStore
{
    /// <summary>File name in the data directory.</summary>
    public const string FileName = "keys.json";

    private static readonly SecurityClass[] Classic = [SecurityClass.S2Unauthenticated, SecurityClass.S2Authenticated, SecurityClass.S2AccessControl, SecurityClass.S0Legacy];
    private static readonly SecurityClass[] LongRange = [SecurityClass.S2Authenticated, SecurityClass.S2AccessControl];

    /// <summary>Keys for classic nodes, by class.</summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> NetworkKeys { get; }

    /// <summary>Keys for Long Range nodes, by class.</summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> LongRangeKeys { get; }

    private ZWaveKeyStore(Dictionary<SecurityClass, byte[]> classic, Dictionary<SecurityClass, byte[]> longRange)
    {
        NetworkKeys = classic;
        LongRangeKeys = longRange;
    }

    /// <summary>Loads the key file, generating (and saving) any key that is missing.</summary>
    public static Result<ZWaveKeyStore> LoadOrCreate(string path)
    {
        try
        {
            var root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? [] : [];
            var changed = false;
            var classic = new Dictionary<SecurityClass, byte[]>();
            var longRange = new Dictionary<SecurityClass, byte[]>();
            foreach (var c in Classic) classic[c] = Read(root, c.ToString(), ref changed);
            foreach (var c in LongRange) longRange[c] = Read(root, $"LongRange{c}", ref changed);
            if (changed)
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                Write(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            RestrictPermissions(path); // also a file someone put there with looser permissions
            return new ZWaveKeyStore(classic, longRange);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return Error.Validation(ZWaveErrors.KeysInvalid, $"The key file {path} could not be read or written: {ex.Message}");
        }
        catch (FormatException ex)
        {
            return Error.Validation(ZWaveErrors.KeysInvalid, $"The key file {path} has an invalid key: {ex.Message}");
        }
    }

    private static byte[] Read(JsonObject root, string name, ref bool changed)
    {
        if (root[name] is JsonValue v && v.TryGetValue<string>(out var hex) && !string.IsNullOrWhiteSpace(hex))
        {
            var key = Convert.FromHexString(hex.Trim());
            if (key.Length != 16) throw new FormatException($"{name} must be 16 bytes (32 hex characters).");
            return key;
        }
        var generated = RandomNumberGenerator.GetBytes(16);
        root[name] = Convert.ToHexString(generated);
        changed = true;
        return generated;
    }

    // On Unix the file is created readable by its owner only, so the keys are never readable by others.
    private static void Write(string path, string json)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        using var writer = new StreamWriter(stream);
        writer.Write(json);
    }

    private static void RestrictPermissions(string path)
    {
        if (!File.Exists(path)) return;
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    }
}
