using System.Linq.Expressions;
using CL.Data;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.MySql;
using CL.Data.PostgreSql;
using CL.Data.Query;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CL.Data.SqlServer;
using CL.Data.Translation;
using CodeLogic.Core.Results;

namespace Data.Tests.Translation;

[Table(Name = "jobs")]
public sealed class Job
{
    [Column(Primary = true)] public long Id { get; set; }
    public int Done { get; set; }
    public int Total { get; set; }
    public int Minutes { get; set; }
    public decimal Price { get; set; }
    public decimal Fee { get; set; }
    public double Rating { get; set; }
    public string Name { get; set; } = "";
    public DateTime At { get; set; }
    public DateTimeOffset Seen { get; set; }
}

/// <summary>SQL that must compute what .NET computes: division, casts, rounding, negation and date functions per dialect.</summary>
public sealed class QueryFixesTranslationTests
{
    private static readonly SqlDialect MySql = new MySqlSqlDialect();
    private static readonly SqlDialect Pg = new PostgreSqlSqlDialect();
    private static readonly SqlDialect Mssql = new SqlServerSqlDialect();
    private static readonly SqlDialect Lite = new SqliteSqlDialect();

    private static RenderedSql Render(LambdaExpression lambda, SqlDialect dialect, bool predicate)
    {
        var map = EntityAccessorRegistry.Get<Job>().ValueOrThrow().Map;
        var scope = new TranslationScope(dialect, NamingPolicy.AsIs).Bind(lambda.Parameters[0], map);
        var expr = (predicate ? SqlTranslator.TranslatePredicate(lambda, scope) : SqlTranslator.TranslateValue(lambda, scope)).ValueOrThrow();
        return SqlWriter.RenderExpression(expr, dialect);
    }

    private static string Where(Expression<Func<Job, bool>> predicate, SqlDialect dialect) => Render(predicate, dialect, true).Text;

    private static string Value<TValue>(Expression<Func<Job, TValue>> value, SqlDialect dialect) => Render(value, dialect, false).Text;

    private static Error Fails(Expression<Func<Job, bool>> predicate)
    {
        var map = EntityAccessorRegistry.Get<Job>().ValueOrThrow().Map;
        var result = SqlTranslator.TranslatePredicate(predicate, new TranslationScope(Pg, NamingPolicy.AsIs).Bind(predicate.Parameters[0], map));
        Assert.True(result.IsFailure);
        return result.Error!;
    }

    // ── Finding 1: division and casts ───────────────────────────────────────

    [Fact]
    public void Integer_division_discards_the_fraction_on_every_dialect()
    {
        Assert.Equal("`Done` DIV 2 = 3", Where(j => j.Done / 2 == 3, MySql));          // "/" is decimal division in MySQL
        Assert.Equal("\"Done\" / 2 = 3", Where(j => j.Done / 2 == 3, Pg));
        Assert.Equal("[Done] / 2 = 3", Where(j => j.Done / 2 == 3, Mssql));
        Assert.Equal("\"Done\" / 2 = 3", Where(j => j.Done / 2 == 3, Lite));
        Assert.Equal("`Done` DIV `Total` * 100", Value(j => j.Done / j.Total * 100, MySql));
        Assert.Equal("`Done` DIV (`Total` DIV 2)", Value(j => j.Done / (j.Total / 2), MySql));
    }

    [Fact]
    public void A_double_literal_keeps_its_fraction_so_the_division_is_not_an_integer_one()
    {
        // An integer divided by 2.0 would be a decimal division in SQL, with a few digits of scale (MySQL four, SQL Server
        // six); .NET divides doubles.
        Assert.Equal("CAST(`Done` AS DOUBLE) / 2.0", Value(j => j.Done / 2.0, MySql));
        Assert.Equal("CAST(\"Done\" AS DOUBLE PRECISION) / 2.0", Value(j => j.Done / 2.0, Pg));
        Assert.Equal("CAST([Done] AS float) / 2.0", Value(j => j.Done / 2.0, Mssql));
        Assert.Equal("CAST(\"Done\" AS REAL) / 2.0", Value(j => j.Done / 2.0, Lite));
        Assert.Equal("(\"Done\" + 1.0) / 2.0", Value(j => (j.Done + 1.0) / 2, Pg));
        Assert.Equal("\"Done\" / 2.0", Value(j => j.Done / 2m, Pg));                    // 2m is written "2"; the division needs 2.0
        Assert.Equal("\"Rating\" > 2.0", Where(j => j.Rating > 2, Pg));
        Assert.Equal("2.5", SqlWriter.FormatNumber(2.5));
        Assert.Equal("1E+20", SqlWriter.FormatNumber(1e20));
        Assert.Equal("2.0", SqlWriter.FormatNumber(2f));
        Assert.Equal("2", SqlWriter.FormatNumber(2m));
    }

    [Fact]
    public void A_cast_to_double_or_decimal_makes_the_division_fractional()
    {
        Expression<Func<Job, double>> ratio = j => (double)j.Done / j.Total;
        Assert.Equal("CAST(`Done` AS DOUBLE) / `Total`", Value(ratio, MySql));
        Assert.Equal("CAST(\"Done\" AS DOUBLE PRECISION) / \"Total\"", Value(ratio, Pg));
        Assert.Equal("CAST([Done] AS float) / [Total]", Value(ratio, Mssql));
        Assert.Equal("CAST(\"Done\" AS REAL) / \"Total\"", Value(ratio, Lite));

        Expression<Func<Job, decimal>> share = j => (decimal)j.Done / j.Total;
        Assert.Equal("CAST(`Done` AS DECIMAL(29, 10)) / `Total`", Value(share, MySql));
        Assert.Equal("CAST(\"Done\" AS numeric) / \"Total\"", Value(share, Pg));
        Assert.Equal("CAST([Done] AS DECIMAL(29, 10)) / [Total]", Value(share, Mssql));
        Assert.Equal("CAST(\"Done\" AS REAL) / \"Total\"", Value(share, Lite));

        // The cast is found through arithmetic, and a captured double is a fractional parameter already.
        Assert.Equal("CAST(\"Done\" * \"Total\" AS DOUBLE PRECISION) / (\"Minutes\" * \"Total\")", Value(j => (double)j.Done * j.Total / ((double)j.Minutes * j.Total), Pg));
        Assert.Equal("\"Done\" * \"Total\" / (\"Minutes\" + 1.0)", Value(j => (double)j.Done * j.Total / ((double)j.Minutes + 1), Pg));
        var half = 2.0;
        Assert.Equal("\"Done\" / @p0", Value(j => j.Done / half, Pg));
    }

    [Fact]
    public void Casts_that_do_not_change_the_division_stay_out_of_the_sql()
    {
        Assert.Equal("\"Price\" / \"Fee\"", Value(j => j.Price / j.Fee, Pg));
        Assert.Equal("\"Rating\" / \"Done\"", Value(j => j.Rating / j.Done, Pg));
        Assert.Equal("\"Price\" / \"Done\"", Value(j => j.Price / j.Done, Pg));
        Assert.Equal("\"Done\" > 2.5", Where(j => j.Done > 2.5, Pg));                   // widening for a comparison
        Assert.Equal("\"Id\" > \"Done\"", Where(j => j.Id > j.Done, Pg));                // int to long
        long big = 5;
        Assert.Equal("\"Done\" + @p0", Value(j => j.Done + big, Pg));
    }

    [Fact]
    public void Sqlite_decimals_can_be_integers_so_decimal_division_always_converts()
    {
        Assert.Equal("CAST(\"Price\" AS REAL) / \"Fee\"", Value(j => j.Price / j.Fee, Lite));
        Assert.Equal("\"Price\" / 4.0", Value(j => j.Price / 4, Lite));
        var divisor = 2m;
        Assert.Equal("CAST(\"Price\" AS REAL) / @p0", Value(j => j.Price / divisor, Lite));
        Assert.Equal("\"Rating\" / \"Done\"", Value(j => j.Rating / j.Done, Lite));     // a REAL column is never an integer
    }

    [Fact]
    public void A_narrowing_cast_to_an_integer_truncates_toward_zero()
    {
        Assert.Equal("CAST(TRUNCATE(`Price`, 0) AS SIGNED) = 10", Where(j => (int)j.Price == 10, MySql));
        Assert.Equal("CAST(TRUNC(\"Price\") AS integer) = 10", Where(j => (int)j.Price == 10, Pg));
        Assert.Equal("CAST([Price] AS INTEGER) = 10", Where(j => (int)j.Price == 10, Mssql));
        Assert.Equal("CAST(\"Price\" AS INTEGER) = 10", Where(j => (int)j.Price == 10, Lite));
        Assert.Equal("CAST(TRUNC(\"Rating\" * 100.0) AS bigint)", Value(j => (long)(j.Rating * 100), Pg));
        Assert.Equal("CAST([Rating] AS BIGINT)", Value(j => (long)j.Rating, Mssql));
        Assert.Equal("CAST(TRUNC(\"Price\") AS integer) / 3", Value(j => (int)j.Price / 3, Pg));
    }

    // ── Finding 6: Math.Round ───────────────────────────────────────────────

    [Fact]
    public void Math_round_is_half_to_even_and_away_from_zero_is_plain_round()
    {
        Assert.Equal(
            "CASE WHEN ROUND(`Price` * 2, 0) = `Price` * 2 AND ROUND(`Price`, 0) <> `Price` THEN ROUND(`Price` / 2, 0) * 2 ELSE ROUND(`Price`, 0) END = 2",
            Where(j => Math.Round(j.Price) == 2m, MySql));
        Assert.Equal(
            "CASE WHEN ROUND([Price] * 2, 1) = [Price] * 2 AND ROUND([Price], 1) <> [Price] THEN ROUND([Price] / 2, 1) * 2 ELSE ROUND([Price], 1) END",
            Value(j => Math.Round(j.Price, 1), Mssql));
        Assert.Equal(Value(j => Math.Round(j.Price, 1), Lite), Value(j => Math.Round(j.Price, 1, MidpointRounding.ToEven), Lite));

        Assert.Equal("ROUND(`Price`, 0)", Value(j => Math.Round(j.Price, MidpointRounding.AwayFromZero), MySql));
        Assert.Equal("ROUND([Price], 2)", Value(j => Math.Round(j.Price, 2, MidpointRounding.AwayFromZero), Mssql));
        var mode = MidpointRounding.AwayFromZero;
        Assert.Equal("ROUND(\"Price\", 2)", Value(j => Math.Round(j.Price, 2, mode), Lite));
        Assert.Equal("ROUND(\"Price\", 2)", Value(j => SqlFn.Round(j.Price, 2), Lite));
    }

    [Fact]
    public void A_double_is_rounded_as_an_exact_decimal_where_the_database_would_round_it_differently()
    {
        Assert.Equal("ROUND(\"Price\", 2)", Value(j => SqlFn.Round(j.Price, 2), Pg));          // decimals round exactly as they are
        Assert.Equal("ROUND(`Price`, 2)", Value(j => SqlFn.Round(j.Price, 2), MySql));
        Assert.Equal("ROUND(CAST(`Rating` AS DECIMAL(65, 30)), 2)", Value(j => SqlFn.Round(j.Rating, 2), MySql));
        Assert.Equal("ROUND([Rating], 2)", Value(j => SqlFn.Round(j.Rating, 2), Mssql));
        Assert.Equal("ROUND(\"Rating\", 2)", Value(j => SqlFn.Round(j.Rating, 2), Lite));
        Assert.Equal("ROUND(CAST(\"Rating\" AS numeric), 0)", Value(j => Math.Round(j.Rating, MidpointRounding.AwayFromZero), Pg));
        Assert.Equal("ROUND(CAST(\"Rating\" AS numeric), 2)", Value(j => SqlFn.Round(j.Rating, 2), Pg));
        Assert.StartsWith("CASE WHEN ROUND(CAST(\"Rating\" * 2 AS numeric), 0) = \"Rating\" * 2 AND ", Value(j => Math.Round(j.Rating), Pg));
    }

    [Fact]
    public void Other_rounding_modes_are_not_translated()
    {
        Assert.Equal(DataErrors.TranslationFailedCode, Fails(j => Math.Round(j.Price, MidpointRounding.ToZero) == 2m).Code);
        var mode = MidpointRounding.ToPositiveInfinity;
        Assert.Equal(DataErrors.TranslationFailedCode, Fails(j => Math.Round(j.Price, 1, mode) == 2m).Code);
    }

    [Fact]
    public void The_rounding_mode_is_part_of_a_cached_plan()
    {
        static string Rounded(MidpointRounding mode) => Value(j => Math.Round(j.Price, 2, mode), Lite);
        Assert.Equal("ROUND(\"Price\", 2)", Rounded(MidpointRounding.AwayFromZero));
        Assert.StartsWith("CASE WHEN", Rounded(MidpointRounding.ToEven));
        Assert.Equal("ROUND(\"Price\", 2)", Rounded(MidpointRounding.AwayFromZero));
    }

    // ── Findings 7 and 8: date parts and buckets ────────────────────────────

    [Fact]
    public void Postgres_date_parts_are_taken_in_utc_whatever_the_column_type()
    {
        const string utc = "to_timestamp(floor(extract(epoch FROM \"Seen\"))) AT TIME ZONE 'UTC'";
        Assert.Equal($"CAST(EXTRACT(YEAR FROM {utc}) AS integer) = 2026", Where(j => j.Seen.Year == 2026, Pg));
        Assert.Equal($"CAST(EXTRACT(HOUR FROM {utc}) AS integer)", Value(j => j.Seen.Hour, Pg));
        Assert.Equal($"CAST(EXTRACT(SECOND FROM {utc}) AS integer)", Value(j => j.Seen.Second, Pg));
        Assert.Equal($"CAST(EXTRACT(DOW FROM {utc}) AS integer)", Value(j => SqlFn.DayOfWeek(j.Seen), Pg));
        Assert.Equal("to_timestamp(floor(extract(epoch FROM \"At\") / 86400) * 86400)", Value(j => j.At.Date, Pg));
    }

    [Fact]
    public void Bucket_seconds_are_one_operand_and_mysql_does_not_use_the_session_time_zone()
    {
        Assert.Equal(
            "TIMESTAMPADD(SECOND, FLOOR(TIMESTAMPDIFF(SECOND, '1970-01-01', `At`) / (`Minutes` * 60)) * (`Minutes` * 60), CAST('1970-01-01' AS DATETIME))",
            Value(j => SqlFn.BucketUtc(j.At, j.Minutes * 60), MySql));
        Assert.Equal(
            "TIMESTAMPADD(SECOND, FLOOR(TIMESTAMPDIFF(SECOND, '1970-01-01', `At`) / 3600) * 3600, CAST('1970-01-01' AS DATETIME))",
            Value(j => SqlFn.BucketUtc(j.At, 3600), MySql));
        Assert.Equal("to_timestamp(floor(extract(epoch FROM \"At\") / (\"Minutes\" * 60)) * (\"Minutes\" * 60))",
            Value(j => SqlFn.BucketUtc(j.At, j.Minutes * 60), Pg));
        Assert.Equal("to_timestamp(floor(extract(epoch FROM \"At\") / 3600) * 3600)", Value(j => SqlFn.BucketUtc(j.At, 3600), Pg));
        Assert.Contains("(DATEDIFF_BIG(second, '1970-01-01', [At]) - ((DATEDIFF_BIG(second, '1970-01-01', [At]) % ([Minutes] * 60) + ([Minutes] * 60)) % ([Minutes] * 60)))", Value(j => SqlFn.BucketUtc(j.At, j.Minutes * 60), Mssql));
        Assert.Equal("datetime(unixepoch(\"At\") - ((unixepoch(\"At\") % (\"Minutes\" * 60) + (\"Minutes\" * 60)) % (\"Minutes\" * 60)), 'unixepoch')",
            Value(j => SqlFn.BucketUtc(j.At, j.Minutes * 60), Lite));
    }

    // ── Finding 3: SQLite date values look like the bound values ────────────

    [Fact]
    public void Sqlite_dates_and_buckets_have_the_form_of_the_value_they_are_compared_with()
    {
        var day = new DateTime(2026, 12, 4);
        var offsetDay = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("strftime('%Y-%m-%d 00:00:00', \"Seen\") = @p0", Where(j => j.Seen.Date == day, Lite));
        Assert.Equal("strftime('%Y-%m-%d 00:00:00', \"At\") = @p0", Where(j => SqlFn.Date(j.At) == day, Lite));
        Assert.Equal("(strftime('%Y-%m-%d 00:00:00', \"Seen\") || '+00:00') = @p0", Where(j => SqlFn.Date(j.Seen) == offsetDay, Lite));
        Assert.Equal("(datetime(unixepoch(\"Seen\") - ((unixepoch(\"Seen\") % 3600 + 3600) % 3600), 'unixepoch') || '+00:00') = @p0",
            Where(j => SqlFn.BucketUtc(j.Seen, 3600) == offsetDay, Lite));
        // Other dialects have typed date values and write nothing for the marker.
        Assert.Equal("CAST([Seen] AS date) = @p0", Where(j => SqlFn.Date(j.Seen) == offsetDay, Mssql));
    }

    // ── Findings 9 and 10 ───────────────────────────────────────────────────

    [Fact]
    public void Sql_server_length_counts_trailing_spaces()
    {
        Assert.Equal("CAST(DATALENGTH(CAST([Name] AS nvarchar(max))) / 2 AS int) = 3", Where(j => j.Name.Length == 3, Mssql));
        Assert.Equal("CHAR_LENGTH(`Name`) = 3", Where(j => j.Name.Length == 3, MySql));
    }

    [Fact]
    public void A_double_negation_is_not_a_comment()
    {
        Assert.Equal("-(-\"Done\")", Value(j => -(-j.Done), Pg));
        Assert.Equal("-(-(-\"Done\"))", Value(j => -(-(-j.Done)), Pg));
        Assert.Equal("-(-2)", SqlWriter.RenderExpression(new UnaryExpr(SqlUnaryOperator.Negate, new LiteralExpr(-2)), Pg).Text);
        Assert.Equal("-\"Done\" - -\"Total\"", Value(j => -j.Done - -j.Total, Pg));
        Assert.Equal("-(\"Done\" + 1)", Value(j => -(j.Done + 1), Pg));
    }

    // ── Finding 2: cursor tokens ────────────────────────────────────────────

    private enum UnsignedKey : ulong { Last = ulong.MaxValue }

    [Fact]
    public void Cursor_tokens_preserve_the_full_unsigned_enum_range()
    {
        var token = CursorToken.Encode("f", [UnsignedKey.Last]);
        Assert.Equal(UnsignedKey.Last, CursorToken.Decode(token, "f", [typeof(UnsignedKey)]).ValueOrThrow()[0]);
    }

    [Fact]
    public void Cursor_tokens_round_trip_dates_times_and_spans()
    {
        object?[] values = [new DateOnly(2026, 12, 4), new TimeOnly(13, 45, 10, 123), TimeSpan.FromTicks(-1234567), 2.5m, 42L, null, "a"];
        Type[] types = [typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(decimal), typeof(long), typeof(DateOnly?), typeof(string)];
        var decoded = CursorToken.Decode(CursorToken.Encode("f", values), "f", types).ValueOrThrow();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Cursor_tokens_round_trip_binary_and_char_keys()
    {
        byte[] rowVersion = [0, 0, 0, 0, 0, 0, 0x07, 0xD1];
        object?[] values = [rowVersion, 'Ø', "plain"];
        Type[] types = [typeof(byte[]), typeof(char), typeof(string)];

        var decoded = CursorToken.Decode(CursorToken.Encode("f", values), "f", types).ValueOrThrow();

        Assert.Equal(rowVersion, Assert.IsType<byte[]>(decoded[0]));   // not the text "System.Byte[]"
        Assert.Equal('Ø', decoded[1]);
        Assert.Equal("plain", decoded[2]);
    }

    [Fact]
    public void A_text_cursor_value_for_a_binary_key_is_rejected_not_used_as_a_string()
    {
        // The token shape earlier versions produced for a byte[] key.
        var old = CursorToken.Encode("f", ["System.Byte[]"]);

        Assert.True(CursorToken.Decode(old, "f", [typeof(byte[])]).IsFailure);
    }
}
