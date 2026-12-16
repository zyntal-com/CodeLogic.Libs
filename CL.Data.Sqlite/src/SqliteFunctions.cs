using System.Globalization;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace CL.Data.Sqlite;

/// <summary>The collation that orders <see cref="TimeSpan"/> columns by duration.</summary>
internal static class SqliteFunctions
{
    /// <summary>
    /// Used in queries only, never in a table or index definition: other programs can open the database without it.
    /// </summary>
    public const string DurationCollation = "cl_duration";

    internal static void Register(sqlite3 handle) =>
        SqliteException.ThrowExceptionForRC(
            raw.sqlite3_create_collation(handle, DurationCollation, null, static (_, left, right) => Compare(left, right)), handle);

    /// <summary>
    /// Compares two durations in the constant format. Texts that are none sort before all durations, so the order stays
    /// total. Never throws: an exception cannot cross the native callback.
    /// </summary>
    internal static int Compare(string? left, string? right)
    {
        var isLeft = TimeSpan.TryParse(left, CultureInfo.InvariantCulture, out var l);
        var isRight = TimeSpan.TryParse(right, CultureInfo.InvariantCulture, out var r);
        return isLeft && isRight ? l.CompareTo(r) : isLeft ? 1 : isRight ? -1 : string.CompareOrdinal(left, right);
    }
}
