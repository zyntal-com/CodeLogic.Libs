using System.Numerics;

namespace CL.Data;

/// <summary>
/// SQL functions for use inside query lambdas (<c>Where</c>, <c>Select</c>, <c>GroupBy</c>, <c>OrderBy</c>, update
/// setters). Each provider renders its own SQL. Calling them outside a query throws.
/// </summary>
/// <example><c>db.Query&lt;Order&gt;().Where(o =&gt; SqlFn.Year(o.CreatedAt) == 2026 &amp;&amp; SqlFn.Lower(o.Email) == email)</c></example>
public static class SqlFn
{
    /// <summary>Year of a date.</summary>
    public static int Year(DateTimeOffset value) => throw OutsideQuery();
    /// <summary>Year of a date.</summary>
    public static int Year(DateTime value) => throw OutsideQuery();
    /// <summary>Month (1-12).</summary>
    public static int Month(DateTimeOffset value) => throw OutsideQuery();
    /// <summary>Month (1-12).</summary>
    public static int Month(DateTime value) => throw OutsideQuery();
    /// <summary>Day of month.</summary>
    public static int Day(DateTimeOffset value) => throw OutsideQuery();
    /// <summary>Day of month.</summary>
    public static int Day(DateTime value) => throw OutsideQuery();
    /// <summary>Hour (0-23).</summary>
    public static int Hour(DateTimeOffset value) => throw OutsideQuery();
    /// <summary>Hour (0-23).</summary>
    public static int Hour(DateTime value) => throw OutsideQuery();
    /// <summary>Minute.</summary>
    public static int Minute(DateTimeOffset value) => throw OutsideQuery();
    /// <summary>Minute.</summary>
    public static int Minute(DateTime value) => throw OutsideQuery();
    /// <summary>Day of week, 0 = Sunday.</summary>
    public static int DayOfWeek(DateTimeOffset value) => throw OutsideQuery();
    /// <summary>Day of week, 0 = Sunday.</summary>
    public static int DayOfWeek(DateTime value) => throw OutsideQuery();
    /// <summary>Date part (midnight UTC).</summary>
    public static DateTimeOffset Date(DateTimeOffset value) => throw OutsideQuery();
    /// <summary>Date part (midnight).</summary>
    public static DateTime Date(DateTime value) => throw OutsideQuery();
    /// <summary>Start of the UTC bucket of <paramref name="bucketSeconds"/> seconds that contains <paramref name="value"/> (time-series grouping).</summary>
    public static DateTimeOffset BucketUtc(DateTimeOffset value, int bucketSeconds) => throw OutsideQuery();
    /// <summary>Start of the UTC bucket of <paramref name="bucketSeconds"/> seconds that contains <paramref name="value"/>.</summary>
    public static DateTime BucketUtc(DateTime value, int bucketSeconds) => throw OutsideQuery();
    /// <summary>Current UTC time on the database server.</summary>
    public static DateTimeOffset UtcNow() => throw OutsideQuery();

    /// <summary>First non-null value.</summary>
    public static T Coalesce<T>(params T[] values) => throw OutsideQuery();
    /// <summary><paramref name="value"/>, or <paramref name="fallback"/> when it is null.</summary>
    public static T IfNull<T>(T value, T fallback) => throw OutsideQuery();
    /// <summary>Smallest value. NULLs are skipped on PostgreSQL and SQL Server; on MySQL and SQLite one NULL makes the result NULL.</summary>
    public static T Least<T>(params T[] values) => throw OutsideQuery();
    /// <summary>Largest value. NULLs are handled as in <see cref="Least{T}"/>.</summary>
    public static T Greatest<T>(params T[] values) => throw OutsideQuery();

    /// <summary>Lower case.</summary>
    public static string Lower(string value) => throw OutsideQuery();
    /// <summary>Upper case.</summary>
    public static string Upper(string value) => throw OutsideQuery();
    /// <summary>Trimmed.</summary>
    public static string Trim(string value) => throw OutsideQuery();
    /// <summary>Character length.</summary>
    public static int Length(string value) => throw OutsideQuery();
    /// <summary>Concatenation.</summary>
    public static string Concat(params string[] parts) => throw OutsideQuery();
    /// <summary>
    /// SQL <c>LIKE</c> with your own pattern (<c>%</c> and <c>_</c> are wildcards, escaped with <c>\</c>). Prefer
    /// <c>string.Contains</c>/<c>StartsWith</c>, which escape for you.
    /// </summary>
    public static bool Like(string value, string pattern) => throw OutsideQuery();

    /// <summary>
    /// Rounded to <paramref name="digits"/> decimals with SQL <c>ROUND</c>: midpoints go away from zero.
    /// <c>Math.Round</c> rounds them to even, as in .NET.
    /// </summary>
    public static T Round<T>(T value, int digits) where T : INumber<T> => throw OutsideQuery();
    /// <summary>Rounded down.</summary>
    public static T Floor<T>(T value) where T : INumber<T> => throw OutsideQuery();
    /// <summary>Rounded up.</summary>
    public static T Ceiling<T>(T value) where T : INumber<T> => throw OutsideQuery();
    /// <summary>Absolute value.</summary>
    public static T Abs<T>(T value) where T : INumber<T> => throw OutsideQuery();

    /// <summary>JSON functions on JSON columns (native JSON where available).</summary>
    public static class Json
    {
        /// <summary>The scalar at <paramref name="path"/> (<c>$.a.b</c>) as <typeparamref name="T"/>.</summary>
        public static T Value<T>(object? document, string path) => throw OutsideQuery();
        /// <summary>True when <paramref name="path"/> exists in the document.</summary>
        public static bool Exists(object? document, string path) => throw OutsideQuery();
        /// <summary>True when the document contains <paramref name="value"/> (a JSON fragment).</summary>
        public static bool Contains(object? document, string value) => throw OutsideQuery();
    }

    /// <summary>Full-text search (needs a full-text index on the column where the provider requires one).</summary>
    public static class FullText
    {
        /// <summary>True when <paramref name="column"/> matches <paramref name="terms"/> in the provider's full-text syntax.</summary>
        public static bool Match(string column, string terms) => throw OutsideQuery();
    }

    /// <summary>Native SQL array operations (currently PostgreSQL; requires an array-typed column).</summary>
    public static class Array
    {
        /// <summary>True when a one-dimensional array contains the value, including NULL elements.</summary>
        public static bool Contains<T>(T[]? array, T value) => throw OutsideQuery();
        /// <summary>True when the array contains all values in the other array (duplicates do not matter).</summary>
        public static bool ContainsAll<T>(T[]? array, T[]? values) => throw OutsideQuery();
        /// <summary>True when all elements of the array occur in the other array.</summary>
        public static bool ContainedBy<T>(T[]? array, T[]? values) => throw OutsideQuery();
        /// <summary>True when the arrays have elements in common.</summary>
        public static bool Overlaps<T>(T[]? array, T[]? values) => throw OutsideQuery();
        /// <summary>Number of elements, zero for an empty array, NULL for a NULL array.</summary>
        public static int? Length<T>(T[]? array) => throw OutsideQuery();
    }

    /// <summary>Native SQL range operations (currently PostgreSQL; use matching NpgsqlRange&lt;T&gt; values).</summary>
    public static class Range
    {
        /// <summary>True when a range contains an element of its subtype.</summary>
        public static bool Contains<TRange, TValue>(TRange range, TValue value) => throw OutsideQuery();
        /// <summary>True when the range contains the other range.</summary>
        public static bool ContainsRange<TRange>(TRange range, TRange other) => throw OutsideQuery();
        /// <summary>True when the range is contained by the other range.</summary>
        public static bool ContainedBy<TRange>(TRange range, TRange other) => throw OutsideQuery();
        /// <summary>True when two ranges share at least one element.</summary>
        public static bool Overlaps<TRange>(TRange range, TRange other) => throw OutsideQuery();
        /// <summary>True when two ranges are adjacent without overlapping.</summary>
        public static bool Adjacent<TRange>(TRange range, TRange other) => throw OutsideQuery();
        /// <summary>True when the range is empty.</summary>
        public static bool IsEmpty<TRange>(TRange range) => throw OutsideQuery();
    }

    private static InvalidOperationException OutsideQuery() =>
        new("SqlFn functions can only be used inside CL.Data query expressions.");
}
