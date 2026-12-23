using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.Domotics.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Library;

/// <summary>
/// The network keys, kept in <c>keys.json</c> in the library's data directory and never in the config or the logs.
/// Missing keys are generated on first start. To take over an existing network, put its keys in the file (hex, 32
/// characters each) before starting.
/// </summary>
/// <example>
/// <code>
/// {
///   "S2Unauthenticated": "...", "S2Authenticated": "...", "S2AccessControl": "...", "S0Legacy": "...",
///   "LongRangeS2Authenticated": "...", "LongRangeS2AccessControl": "...",
///   "LearnModePrivateKey": "..." (64 characters)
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

    /// <summary>
    /// The private key behind the DSK of this controller (see <see cref="CL.Domotics.Protocols.ZWave.Driver.ZWaveDriver.LearnModeDsk"/>). Null for the keys of a
    /// joined network.
    /// </summary>
    public byte[]? LearnModePrivateKey { get; private init; }

    /// <summary>The file with the keys of a network this controller joined. It is separate, so <c>keys.json</c> is never overwritten.</summary>
    /// <param name="homeId">The home ID of that network.</param>
    public static string JoinedFileName(uint homeId) => $"keys-{homeId:x8}.json";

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
            var learnMode = Read(root, nameof(LearnModePrivateKey), ref changed, 32);
            if (changed)
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                Write(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            RestrictPermissions(path); // also a file someone put there with looser permissions
            return new ZWaveKeyStore(classic, longRange) { LearnModePrivateKey = learnMode };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return Error.Validation(DomoticsErrors.FileInvalid, $"The key file {path} could not be read or written: {ex.Message}");
        }
        catch (FormatException ex)
        {
            return Error.Validation(DomoticsErrors.FileInvalid, $"The key file {path} has an invalid key: {ex.Message}");
        }
    }

    /// <summary>
    /// Loads the keys of a network this controller joined. Only the classes it was granted are in the file; nothing is generated.
    /// Null when there is no such file: the controller did not join that network.
    /// </summary>
    /// <param name="path">The file (see <see cref="JoinedFileName"/>).</param>
    public static Result<ZWaveKeyStore?> LoadJoined(string path)
    {
        try
        {
            if (!File.Exists(path)) return Result<ZWaveKeyStore?>.Success(null);
            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? [];
            var classic = new Dictionary<SecurityClass, byte[]>();
            var longRange = new Dictionary<SecurityClass, byte[]>();
            foreach (var c in Classic)
                if (ReadExisting(root, c.ToString(), 16) is { } key) classic[c] = key;
            foreach (var c in LongRange)
                if (ReadExisting(root, $"LongRange{c}", 16) is { } key) longRange[c] = key;
            return new ZWaveKeyStore(classic, longRange);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return Error.Validation(DomoticsErrors.FileInvalid, $"The key file {path} could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Saves the keys of a network this controller joined. Without security the file has no keys, which tells that those of
    /// <c>keys.json</c> do not belong to this network.
    /// </summary>
    /// <param name="path">The file (see <see cref="JoinedFileName"/>).</param>
    /// <param name="networkKeys">Keys for classic nodes, by class.</param>
    /// <param name="longRangeKeys">Keys for Long Range nodes, by class.</param>
    public static Result SaveJoined(string path, IReadOnlyDictionary<SecurityClass, byte[]> networkKeys, IReadOnlyDictionary<SecurityClass, byte[]> longRangeKeys)
    {
        try
        {
            JsonObject root = [];
            foreach (var (c, key) in networkKeys) root[c.ToString()] = Convert.ToHexString(key);
            foreach (var (c, key) in longRangeKeys) root[$"LongRange{c}"] = Convert.ToHexString(key);
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            Write(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            RestrictPermissions(path);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(DomoticsErrors.FileInvalid, $"The key file {path} could not be written: {ex.Message}");
        }
    }

    /// <summary>
    /// Writes keys that someone brings along, before the network is made for the first time. Those that are missing are generated then. A key file that is there
    /// already is never overwritten.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="keys">Keys by their name in the file.</param>
    public static Result Import(string path, IReadOnlyDictionary<string, byte[]> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            if (File.Exists(path)) return Error.Conflict(DomoticsErrors.Refused, $"There are keys in {path} already. They are not overwritten.");
            JsonObject root = [];
            foreach (var (name, key) in keys) root[name] = Convert.ToHexString(key);
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            Write(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(DomoticsErrors.FileInvalid, $"The key file {path} could not be written: {ex.Message}");
        }
    }

    // Takes back an Import when its network was never made.
    internal static void Forget(string path)
    {
        try
        {
            File.Delete(path);
            if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static byte[]? ReadExisting(JsonObject root, string name, int length)
    {
        if (root[name] is not JsonValue v || !v.TryGetValue<string>(out var hex) || string.IsNullOrWhiteSpace(hex)) return null;
        var key = Convert.FromHexString(hex.Trim());
        return key.Length == length ? key : throw new FormatException($"{name} must be {length} bytes ({length * 2} hex characters).");
    }

    private static byte[] Read(JsonObject root, string name, ref bool changed, int length = 16)
    {
        if (ReadExisting(root, name, length) is { } key) return key;
        var generated = RandomNumberGenerator.GetBytes(length);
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
