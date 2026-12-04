using NpgsqlTypes;

namespace CL.Data.PostgreSql;

/// <summary>Strongly typed PostgreSQL range-bound functions for CL.Data LINQ queries.</summary>
[SqlQueryMarker]
public static class PostgresRange
{
    /// <summary>Lower bound, or null for an empty, unbounded or null range.</summary>
    public static T? Lower<T>(NpgsqlRange<T> range) where T : struct => throw OutsideQuery();
    /// <summary>Lower bound, or null for an empty, unbounded or null range.</summary>
    public static T? Lower<T>(NpgsqlRange<T>? range) where T : struct => throw OutsideQuery();
    /// <summary>Upper bound, or null for an empty, unbounded or null range.</summary>
    public static T? Upper<T>(NpgsqlRange<T> range) where T : struct => throw OutsideQuery();
    /// <summary>Upper bound, or null for an empty, unbounded or null range.</summary>
    public static T? Upper<T>(NpgsqlRange<T>? range) where T : struct => throw OutsideQuery();

    private static InvalidOperationException OutsideQuery() => new("PostgresRange functions can only be used inside CL.Data query expressions.");
}
