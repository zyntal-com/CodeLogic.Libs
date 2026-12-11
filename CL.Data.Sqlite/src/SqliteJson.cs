using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace CL.Data.Sqlite;

internal static class SqliteJson
{
    // Register on the native handle once so opening a pooled connection for ordinary queries stays cheap.
    internal static void Register(sqlite3 handle)
    {
        var result = raw.sqlite3_create_function(handle, "cl_json_contains", 2, raw.SQLITE_DETERMINISTIC, null,
            static (context, _, args) =>
            {
                try
                {
                    if (raw.sqlite3_value_type(args[0]) == raw.SQLITE_NULL || raw.sqlite3_value_type(args[1]) == raw.SQLITE_NULL)
                    {
                        raw.sqlite3_result_null(context);
                        return;
                    }
                    using var target = JsonDocument.Parse(raw.sqlite3_value_text(args[0]).utf8_to_string());
                    using var candidate = JsonDocument.Parse(raw.sqlite3_value_text(args[1]).utf8_to_string());
                    raw.sqlite3_result_int(context, Contains(target.RootElement, candidate.RootElement) ? 1 : 0);
                }
                catch (Exception ex)
                {
                    // Report failures through SQLite. A managed exception cannot cross the native callback.
                    raw.sqlite3_result_error(context, ex.Message);
                }
            });
        SqliteException.ThrowExceptionForRC(result, handle);
    }

    private static bool Contains(JsonElement target, JsonElement candidate)
    {
        if (target.ValueKind == JsonValueKind.Array)
        {
            bool HasElement(JsonElement item) => target.EnumerateArray().Any(element => Contains(element, item));
            return candidate.ValueKind == JsonValueKind.Array ? candidate.EnumerateArray().All(HasElement) : HasElement(candidate);
        }
        if (candidate.ValueKind == JsonValueKind.Object && target.ValueKind == JsonValueKind.Object)
            return candidate.EnumerateObject().All(p => target.TryGetProperty(p.Name, out var value) && Contains(value, p.Value));
        return JsonElement.DeepEquals(target, candidate);
    }
}
