using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceProtocols.Demo.Rules;

/// <summary>Keeps the rules in <c>rules.json</c>, which people may edit.</summary>
public sealed class RuleStore(string path, RuleEngine engine)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, RespectNullableAnnotations = true };
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Reads the file. One that is not valid is kept as <c>rules.json.bad</c>.</summary>
    /// <returns>What was wrong, or null.</returns>
    public string? Load()
    {
        if (!File.Exists(path)) return null;
        try
        {
            engine.Use(JsonSerializer.Deserialize<List<Rule>>(File.ReadAllText(path), Json) ?? []);
            return null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            try { File.Copy(path, path + ".bad", true); }
            catch (IOException) { }
            return $"{path} could not be read ({ex.Message}); it is kept as rules.json.bad.";
        }
    }

    /// <summary>Changes the list of rules, saves it and uses it.</summary>
    public async Task ChangeAsync(Func<List<Rule>, List<Rule>> change)
    {
        await _lock.WaitAsync();
        try
        {
            var rules = change([.. engine.Rules]);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(rules, Json));
            File.Move(path + ".tmp", path, true);
            engine.Use(rules);
        }
        finally { _lock.Release(); }
    }
}
