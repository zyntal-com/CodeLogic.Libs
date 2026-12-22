namespace CL.Data.SqlServer;

/// <summary>Rounds time values to a column's fractional digits the way SQL Server does when it converts them.</summary>
internal static class SqlServerTimeRounding
{
    public static bool Applies(Type type) =>
        type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeOnly) || type == typeof(TimeSpan);

    public static object Round(object value, int scale) => value switch
    {
        DateTime d => new DateTime(Ticks(d.Ticks, scale, DateTime.MaxValue.Ticks), d.Kind),
        DateTimeOffset d => new DateTimeOffset(Ticks(d.Ticks, scale, DateTime.MaxValue.Ticks), d.Offset),
        TimeOnly t => new TimeOnly(Ticks(t.Ticks, scale, TimeSpan.TicksPerDay - 1)),
        TimeSpan t when t.Ticks is >= 0 and < TimeSpan.TicksPerDay => new TimeSpan(Ticks(t.Ticks, scale, TimeSpan.TicksPerDay - 1)),
        _ => value,
    };

    // Half a unit rounds up. A value that would pass the end of the day or of the calendar is cut instead.
    private static long Ticks(long ticks, int scale, long max)
    {
        var unit = 1L;
        for (var i = scale; i < 7; i++) unit *= 10;
        var cut = ticks - ticks % unit;
        return ticks % unit * 2 < unit || cut > max - unit ? cut : cut + unit;
    }
}
