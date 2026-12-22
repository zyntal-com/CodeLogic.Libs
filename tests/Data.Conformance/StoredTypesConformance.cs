using System.Globalization;
using System.Linq.Expressions;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Mapping.Conversion;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Xunit;

namespace Data.Conformance;

/// <summary>
/// The locked contract of stored types (docs/libs/data/stored-types.md): the column type and the exact stored value of
/// every C# type on every database, compared with <c>StoredTypes/{provider}.tsv</c>.
/// <para>
/// <b>Those files are not updated to make a failing test pass.</b> A failure means CL.Data would store something
/// else than the databases of its users already hold. Lines for new cases may be added; existing lines never change.
/// </para>
/// </summary>
public abstract class StoredTypesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private const string Locked = "Stored types are locked: fix the code, never the expected file (docs/libs/data/stored-types.md).";

    private static readonly TypeCase[] Cases =
    [
        Case<LockCell1, bool, bool?>("bool", "lock_1", v => v, [true, false]),
        Case<LockCell2, byte, byte?>("byte", "lock_2", v => v, [0, 127, 128, 255]),
        Case<LockCell3, sbyte, sbyte?>("sbyte", "lock_3", v => v, [127, -1, -128]),
        Case<LockCell4, short, short?>("short", "lock_4", v => v, [short.MinValue, 0, short.MaxValue]),
        Case<LockCell5, ushort, ushort?>("ushort", "lock_5", v => v, [1, 32767, 32768, 65535]),
        Case<LockCell6, int, int?>("int", "lock_6", v => v, [int.MinValue, 0, int.MaxValue]),
        Case<LockCell7, uint, uint?>("uint", "lock_7", v => v, [1, 2147483647, 2147483648, uint.MaxValue]),
        Case<LockCell8, long, long?>("long", "lock_8", v => v, [long.MinValue, 0, long.MaxValue]),
        Case<LockCell9, ulong, ulong?>("ulong", "lock_9", v => v, [1, long.MaxValue, ulong.MaxValue]),
        Case<LockCell10, sbyte, sbyte?>("sbyte as SmallInt", "lock_10", v => v, [-128, 127]),
        Case<LockCell11, ushort, ushort?>("ushort as Int", "lock_11", v => v, [1, 65535]),
        Case<LockCell12, uint, uint?>("uint as BigInt", "lock_12", v => v, [1, uint.MaxValue]),
        Case<LockCell13, ulong, ulong?>("ulong as Decimal(20,0)", "lock_13", v => v, [1, long.MaxValue, ulong.MaxValue]),
        Case<LockCell14, ushort, ushort?>("ushort MySQL Unsigned", "lock_14", v => v, [1, 65535], only: "mysql"),
        Case<LockCell15, uint, uint?>("uint MySQL Unsigned", "lock_15", v => v, [1, uint.MaxValue], only: "mysql"),
        Case<LockCell16, ulong, ulong?>("ulong MySQL Unsigned", "lock_16", v => v, [1, ulong.MaxValue], only: "mysql"),
        Case<LockCell17, decimal, decimal?>("decimal", "lock_17", v => v, [0m, -1.5m, 1.005m, 0.1m, 7m, 1234567890123.45m, 1234567890123456.78m, 99999999999999999m]),
        Case<LockCell18, decimal, decimal?>("decimal(38,10)", "lock_18", v => v, [0.0000000001m, -1234567890123456.7891m]),
        Case<LockCell19, decimal, decimal?>("decimal(10,0)", "lock_19", v => v, [2.5m, -3m]),
        Case<LockCell20, float, float?>("float", "lock_20", v => v, [0f, 0.1f, -1.5f, 3.4028235E+38f, float.Epsilon, float.NaN, float.PositiveInfinity]),
        Case<LockCell21, double, double?>("double", "lock_21", v => v, [0d, 0.1d, -1.5d, double.MaxValue, double.Epsilon, double.NaN, double.PositiveInfinity, 123456789.123456789d]),
        Case<LockCell22, char, char?>("char", "lock_22", v => v, ['A', ' ', '\u00f8', '\u4e2d']),
        Case<LockCell23, string, string?>("string unbounded", "lock_23", v => v, ["", new string('x', 100000)]),
        Case<LockCell24, string, string?>("string Text", "lock_24", v => v, ["t"]),
        Case<LockCell25, string, string?>("string FixedString(4)", "lock_25", v => v, ["abcd", "ab"]),
        Case<LockCell26, string, string?>("string Json", "lock_26", v => v, ["{\"b\":1,  \"a\":[1.50,null]}", "[]"]),
        Case<LockCell27, string, string?>("string Xml", "lock_27", v => v, ["<a><b>x</b></a>"], comparable: false),
        Case<LockCell28, byte[], byte[]?>("byte[]", "lock_28", v => v, [new byte[]{0, 1, 255}, new byte[0], new byte[9000]]),
        Case<LockCell29, byte[], byte[]?>("byte[] Binary(16)", "lock_29", v => v, [new byte[]{1, 2}]),
        Case<LockCell30, byte[], byte[]?>("byte[] FixedBinary(4)", "lock_30", v => v, [new byte[]{1, 2, 3, 4}, new byte[]{1, 2}]),
        Case<LockCell31, Guid, Guid?>("Guid", "lock_31", v => v, [Guid.Empty, Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff")]),
        Case<LockCell32, DateOnly, DateOnly?>("DateOnly", "lock_32", v => v, [DateOnly.MinValue, new DateOnly(1900, 1, 1), new DateOnly(2024, 2, 29), DateOnly.MaxValue]),
        Case<LockCell33, TimeOnly, TimeOnly?>("TimeOnly Precision=0", "lock_33", v => v, [new TimeOnly(1, 2, 3), new TimeOnly(1, 2, 3, 700)]),
        Case<LockCell34, TimeSpan, TimeSpan?>("TimeSpan", "lock_34", v => v, [TimeSpan.Zero, TimeSpan.FromMinutes(5), TimeSpan.FromTicks(37230000001), TimeSpan.FromHours(23), TimeSpan.FromHours(25), TimeSpan.FromMinutes(-5), TimeSpan.FromDays(34), TimeSpan.FromDays(40), TimeSpan.MaxValue]),
        Case<LockCell35, TimeSpan, TimeSpan?>("TimeSpan ticks", "lock_35", v => v, [TimeSpan.Zero, TimeSpan.FromMinutes(-5), TimeSpan.MaxValue, TimeSpan.MinValue]),
        Case<LockCell36, DateTime, DateTime?>("DateTime Precision=0", "lock_36", v => v, [Utc(2026, 3, 4, 5, 6, 7), Utc(2026, 3, 4, 5, 6, 7).AddMilliseconds(700)]),
        Case<LockCell37, DateTime, DateTime?>("DateTime Precision=3", "lock_37", v => v, [Utc(2026, 3, 4, 5, 6, 7).AddTicks(1236567)]),
        Case<LockCell38, DateTimeOffset, DateTimeOffset?>("DateTimeOffset", "lock_38", v => v, [new DateTimeOffset(Utc(2026, 3, 4, 5, 6, 7)), new DateTimeOffset(Utc(2026, 3, 4, 5, 6, 7).AddTicks(1234567)), new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)), new DateTimeOffset(2026, 3, 4, 23, 6, 7, TimeSpan.FromMinutes(-570)), DateTimeOffset.MinValue, DateTimeOffset.MaxValue]),
        Case<LockCell39, DateTimeOffset, DateTimeOffset?>("DateTimeOffset Precision=3", "lock_39", v => v, [new DateTimeOffset(Utc(2026, 3, 4, 5, 6, 7).AddTicks(1236567))]),
        Case<LockCell40, DateTimeOffset, DateTimeOffset?>("DateTimeOffset PG timestamp", "lock_40", v => v, [new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2))], only: "postgresql"),
        Case<LockCell41, LockInt, LockInt?>("enum int", "lock_41", v => v, [LockInt.A, LockInt.B, (LockInt)99]),
        Case<LockCell42, LockByte, LockByte?>("enum byte", "lock_42", v => v, [LockByte.Z]),
        Case<LockCell43, LockSByte, LockSByte?>("enum sbyte", "lock_43", v => v, [LockSByte.Neg]),
        Case<LockCell44, LockShort, LockShort?>("enum short", "lock_44", v => v, [LockShort.Neg]),
        Case<LockCell45, LockUShort, LockUShort?>("enum ushort", "lock_45", v => v, [LockUShort.Big]),
        Case<LockCell46, LockUInt, LockUInt?>("enum uint", "lock_46", v => v, [LockUInt.Big]),
        Case<LockCell47, LockLong, LockLong?>("enum long", "lock_47", v => v, [LockLong.Big]),
        Case<LockCell48, LockInt, LockInt?>("enum name", "lock_48", v => v, [LockInt.A, LockInt.B]),
        Case<LockCell49, LockFlags, LockFlags?>("flags name", "lock_49", v => v, [LockFlags.X|LockFlags.Y]),
        Case<LockCell50, LockLongId, LockLongId?>("typed id long", "lock_50", v => v, [new LockLongId(42)]),
        Case<LockCell51, LockGuidId, LockGuidId?>("typed id Guid", "lock_51", v => v, [new LockGuidId(Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"))]),
        Case<LockCell52, int[], int[]?>("int[] PG", "lock_52", v => v, [new int[]{1, 2}, new int[0]], only: "postgresql"),
        Case<LockCell53, string[], string[]?>("string[] PG", "lock_53", v => v, [new string[]{"a","b,c"}], only: "postgresql"),
        Case<LockCell54, string, string?>("string", "lock_54", v => v, ["a", "A", "", "trail  ", " lead", "\u00c6r\u00f8 \U0001F600", "it's \\ \"q\" % _", new string('x', 255), new string('x', 256)]),
        Case<LockCell55, Guid, Guid?>("Guid text converter", "lock_55", v => v, [Guid.Empty, Guid.Parse("00112233-4455-6677-8899-aabbccddeeff")]),
        Case<LockCell56, TimeOnly, TimeOnly?>("TimeOnly", "lock_56", v => v, [TimeOnly.MinValue, new TimeOnly(1, 2, 3), new TimeOnly(434071234567), TimeOnly.MaxValue]),
        Case<LockCell57, DateTime, DateTime?>("DateTime", "lock_57", v => v, [Utc(2026, 3, 4, 5, 6, 7), Utc(2026, 3, 4, 5, 6, 7).AddTicks(1234567), Utc(1900, 1, 1, 0, 0, 0), DateTime.SpecifyKind(Utc(2026, 7, 4, 5, 6, 7), DateTimeKind.Unspecified), DateTime.MinValue, DateTime.MaxValue]),
        Case<LockCell58, DateTime, DateTime?>("DateTime PG timestamp", "lock_58", v => v, [Utc(2026, 3, 4, 5, 6, 7)], only: "postgresql"),
        Case<LockCell59, TimeSpan, TimeSpan?>("TimeSpan MySQL limit", "lock_59", v => v, [new TimeSpan(838, 59, 59), new TimeSpan(839, 0, 0)], only: "mysql"),
    ];

    public static TheoryData<string> Names => [.. Cases.Select(c => c.Name)];

    private static DateTime Utc(int year, int month, int day, int hour, int minute, int second) => new(year, month, day, hour, minute, second, DateTimeKind.Utc);

    [SkippableTheory]
    [MemberData(nameof(Names))]
    public async Task Column_type_and_stored_value_are_the_locked_ones(string name)
    {
        RequireProvider();
        var test = Cases.Single(c => c.Name == name);
        Skip.If(test.Only is { } only && only != Db.Provider.Name, $"{name} is for {test.Only}.");

        var problems = new List<string>();
        var actual = await test.RunAsync(Db, problems);
        var expected = Expected(Db.Provider.Name).Where(l => l.StartsWith(name + "\t", StringComparison.Ordinal)).ToArray();
        problems.AddRange(expected.Except(actual).Select(l => "locked:  " + l));
        problems.AddRange(actual.Except(expected).Select(l => "now:     " + l));
        Assert.True(problems.Count == 0, Locked + "\n" + string.Join("\n", problems));
    }

    /// <summary>The native type of each <see cref="CL.Data.DataType"/> (length 20 where it takes one). Needs no server.</summary>
    [Fact]
    public void Native_type_of_every_DataType_is_the_locked_one()
    {
        var provider = Fixture.Provider;
        var actual = Enum.GetValues<CL.Data.DataType>().Select(type => $"DataType\t{type}\t" + provider.Types.GetStoreType(
            new ColumnMap { PropertyName = "Value", ClrType = typeof(string), DataType = type, Size = 20 }, new CL.Data.Configuration.DataConnectionConfig()));
        Assert.Equal(Expected(provider.Name).Where(l => l.StartsWith("DataType\t", StringComparison.Ordinal)).Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    /// <summary>A byte column MySQL tables got before 5.0.140 (signed), and what other programs write into a bool, Guid or time column.</summary>
    [SkippableFact]
    public async Task Values_stored_before_stay_readable()
    {
        RequireProvider();
        if (Db.Provider.Name == "mysql")
        {
            (await Db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS lock_old_byte"))).ValueOrThrow();
            (await Db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE lock_old_byte (Id INT PRIMARY KEY, Value TINYINT NOT NULL)"))).ValueOrThrow();
            (await Db.Repository<LockOldByte>().InsertAsync(new LockOldByte { Id = 1, Value = 127 })).ValueOrThrow();
            Assert.Equal(127, (await Db.Query<LockOldByte>().FirstOrDefaultAsync(r => r.Value == 127)).ValueOrThrow()!.Value);
        }
        if (Db.Provider.Name == "sqlite")
        {
            var read = (await Db.SqlQueryAsync<LockOldText>(SqlText.Raw(
                "SELECT 1 AS Flag, '00112233-4455-6677-8899-aabbccddeeff' AS Ref, '2026-03-04T05:06:07Z' AS At, '2026-03-04 05:06:07' AS Plain, 7 AS Amount"))).ValueOrThrow()[0];
            Assert.Equal((true, Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), new DateTimeOffset(Utc(2026, 3, 4, 5, 6, 7)), Utc(2026, 3, 4, 5, 6, 7), 7m),
                (read.Flag, read.Ref, read.At, read.Plain, read.Amount));
        }
    }

    [SkippableFact]
    public void Every_locked_line_is_still_tested()
    {
        RequireProvider();
        var tested = Cases.Where(c => c.Only is null || c.Only == Db.Provider.Name).Select(c => c.Name).Append("DataType").ToHashSet();
        Assert.All(Expected(Db.Provider.Name), line => Assert.Contains(line.Split('\t')[0], tested));
    }

    [SkippableFact]
    public async Task A_local_time_is_stored_as_UTC()
    {
        RequireProvider();
        var utc = Utc(2026, 7, 4, 5, 6, 7);
        var test = (TypeCase<LockTime, DateTime, DateTime?>)Case<LockTime, DateTime, DateTime?>("local", "lock_local", v => v, [utc.ToLocalTime()]);
        await test.CreateAsync(Db);
        (await Db.Repository<LockTime>().InsertAsync(new LockTime { Id = 1, Value = utc.ToLocalTime() })).ValueOrThrow();
        Assert.Equal(utc, (await Db.Query<LockTime>().FirstOrDefaultAsync(t => t.Id == 1)).ValueOrThrow()!.Value);
        Assert.Equal(1, (await Db.Query<LockTime>().Where(t => t.Value == utc).CountAsync()).ValueOrThrow());
    }

    private static string[] Expected(string provider)
    {
        using var stream = typeof(StoredTypesConformance).Assembly.GetManifestResourceStream($"StoredTypes.{provider}.tsv")
            ?? throw new InvalidOperationException($"No locked types for {provider}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
    }

    private static TypeCase Case<TEntity, TValue, TNullable>(string name, string table, Func<TValue, TNullable> optional, TValue[] values,
        string? only = null, bool comparable = true) where TEntity : class, IStoredCell<TValue, TNullable>, new() =>
        new TypeCase<TEntity, TValue, TNullable>(name, table, optional, values, only, comparable);

    private abstract record TypeCase(string Name, string Table, string? Only)
    {
        /// <summary>Returns the lines of the contract; adds what is wrong apart from them to <paramref name="problems"/>.</summary>
        public abstract Task<List<string>> RunAsync(Database db, List<string> problems);
    }

    private sealed class Box<T>(T value)
    {
        public T Value = value;
    }

    private sealed record TypeCase<TEntity, TValue, TNullable>(string Name, string Table, Func<TValue, TNullable> Optional, TValue[] Values, string? Only, bool Comparable)
        : TypeCase(Name, Table, Only) where TEntity : class, IStoredCell<TValue, TNullable>, new()
    {
        public async Task CreateAsync(Database db)
        {
            (await db.Admin.DropTableAsync<TEntity>()).ThrowIfFailure();
            (await db.Schema.SyncAsync<TEntity>()).ValueOrThrow();
        }

        public override async Task<List<string>> RunAsync(Database db, List<string> problems)
        {
            await CreateAsync(db);
            var type = await ScalarAsync(db, TypeSql(db.Provider.Name, "Value"));
            List<string> lines = [$"{Name}\tCOLUMN\t{type}"];
            void Check(bool ok, string problem) { if (!ok) problems.Add(problem); }

            Check(type == await ScalarAsync(db, TypeSql(db.Provider.Name, "Optional")), "the nullable column has another type");
            var plan = (await db.Schema.PlanAsync<TEntity>(SchemaSyncLevel.Full)).ValueOrThrow();
            Check(plan.IsEmpty, "a second sync wants to change the table: " + string.Join("; ", plan.Apply.Concat(plan.Pending).Select(c => c.Describe())));

            var repository = db.Repository<TEntity>();
            TEntity Row(int id, TValue value) => new() { Id = id, Value = value, Optional = Optional(value) };
            Task<string> StoredAsync(string column, int id) => ScalarAsync(db, ValueSql(db.Provider.Name, column, id, type));

            for (var i = 0; i < Values.Length; i++)
            {
                var (value, id) = (Values[i], i * 10 + 1);
                var shown = Show(value);
                var inserted = await repository.InsertAsync(Row(id, value));
                var stored = inserted.IsFailure ? "REFUSED " + inserted.Error!.Code : await StoredAsync("Value", id);
                lines.Add($"{Name}\t{shown}\t{Shorten(stored)}");

                // Every other way to write stores the same, or refuses the value as well.
                (string Path, Func<ValueTask<Error?>> Write)[] paths =
                [
                    ("bulk copy", async () => (await db.Bulk<TEntity>().InsertAsync([Row(id + 1, value)])).Error),
                    ("insert many", async () => (await repository.InsertManyAsync([Row(id + 2, value)])).Error),
                    ("upsert", async () => (await repository.UpsertAsync(Row(id + 3, value))).Error),
                    ("update", async () =>
                    {
                        var row = Row(id + 4, Values[0]);
                        if ((await repository.InsertAsync(row)).Error is { } first) return first;
                        (row.Value, row.Optional) = (value, Optional(value));
                        return (await repository.UpdateAsync(row)).Error;
                    }),
                ];
                for (var p = 0; p < paths.Length; p++)
                {
                    var error = await paths[p].Write();
                    if (inserted.IsFailure) Check(error is not null, $"{shown}: refused by an insert but written by {paths[p].Path}");
                    else if (error is not null) problems.Add($"{shown}: {paths[p].Path} failed: {error}");
                    else
                        foreach (var column in (string[])["Value", "Optional"])
                            if (await StoredAsync(column, id + 1 + p) is var other && other != stored)
                                problems.Add($"{shown}: {paths[p].Path} stores {Shorten(other)} in {column}, an insert stores {Shorten(stored)}");
                }
                if (inserted.IsFailure) continue;

                var read = await db.Query<TEntity>().FirstOrDefaultAsync(c => c.Id == id);
                if (read.IsFailure || read.Value is null)
                {
                    problems.Add($"{shown}: cannot be read: {read.Error}");
                    continue;
                }
                lines.Add($"{Name}\t{shown}\treads {Show(read.Value.Value)}");
                Check(Show(read.Value.Optional) == Show(read.Value.Value), $"{shown}: the nullable column reads {Show(read.Value.Optional)}");
                if (!Comparable || typeof(TValue).IsArray && typeof(TValue) != typeof(byte[])) continue;
                Check(await FindsAsync(db, id, Equal(read.Value.Value)), $"{shown}: a filter with the value read back misses the row");
                Check(await FindsAsync(db, id, In(read.Value.Value)), $"{shown}: Contains with the value read back misses the row");
            }

            if (lines.Any(l => l.Contains("\treads ", StringComparison.Ordinal)))
            {
                var none = new TEntity { Id = 9001, Value = Values[0], Optional = default! };
                (await repository.InsertAsync(none)).ValueOrThrow();
                none.Id = 9002;
                (await db.Bulk<TEntity>().InsertAsync([none])).ValueOrThrow();
                Check(await ScalarAsync(db, $"SELECT COUNT(*) FROM {Table} WHERE {Quote(db.Provider.Name, "Optional")} IS NULL") == "2", "NULL is not stored as NULL");
                Check((await db.Query<TEntity>().FirstOrDefaultAsync(c => c.Id == 9001)).ValueOrThrow()!.Optional is null, "NULL is not read as null");
            }
            return lines;
        }

        private static async Task<bool> FindsAsync(Database db, int id, Expression<Func<TEntity, bool>> filter)
        {
            var rows = await db.Query<TEntity>().Where(filter).ToListAsync();
            return !rows.IsFailure && rows.Value!.Any(r => r.Id == id);
        }

        private static Expression<Func<TEntity, bool>> Equal(TValue value)
        {
            var row = Expression.Parameter(typeof(TEntity), "row");
            return Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(Expression.Property(row, "Value"),
                Expression.Field(Expression.Constant(new Box<TValue>(value)), "Value")), row);
        }

        private static Expression<Func<TEntity, bool>> In(TValue value)
        {
            var row = Expression.Parameter(typeof(TEntity), "row");
            return Expression.Lambda<Func<TEntity, bool>>(Expression.Call(Expression.Field(Expression.Constant(new Box<List<TValue>>([value])), "Value"),
                typeof(List<TValue>).GetMethod(nameof(List<TValue>.Contains))!, Expression.Property(row, "Value")), row);
        }

        private string TypeSql(string provider, string column) => provider switch
        {
            "mysql" => $"SELECT CONCAT(COLUMN_TYPE, IFNULL(CONCAT(' ', COLLATION_NAME), '')) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{Table}' AND COLUMN_NAME = '{column}'",
            "postgresql" => $"SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = '{Table}'::regclass AND attname = '{column}'",
            "sqlserver" => "SELECT CONCAT(TYPE_NAME(user_type_id), ' length ', max_length, ', precision ', precision, ', scale ', scale) FROM sys.columns " +
                           $"WHERE object_id = OBJECT_ID('{Table}') AND name = '{column}'",
            _ => $"SELECT upper(type) FROM pragma_table_info('{Table}') WHERE name = '{column}'",
        };

        private static string Quote(string provider, string name) => provider switch { "mysql" => $"`{name}`", "sqlserver" => $"[{name}]", _ => $"\"{name}\"" };

        private string ValueSql(string provider, string name, int id, string type)
        {
            var column = Quote(provider, name);
            var value = provider switch
            {
                "mysql" => type.Contains("blob", StringComparison.Ordinal) || type.StartsWith("binary", StringComparison.Ordinal) || type.StartsWith("varbinary", StringComparison.Ordinal)
                    ? $"CONCAT('0x', HEX({column}))" : $"CONCAT('[', CAST({column} AS CHAR), ']')",
                "postgresql" => type.EndsWith("with time zone", StringComparison.Ordinal) ? $"'[' || ({column} AT TIME ZONE 'UTC')::text || ' UTC]'" : $"'[' || {column}::text || ']'",
                "sqlserver" => type.Contains("binary", StringComparison.Ordinal) || type.StartsWith("uniqueidentifier", StringComparison.Ordinal) ? $"CONVERT(varchar(max), CONVERT(varbinary(max), {column}), 1)"
                    : type.StartsWith("float", StringComparison.Ordinal) || type.StartsWith("real", StringComparison.Ordinal) ? $"CONVERT(varchar(max), CONVERT(varbinary(8), {column}), 1)"   // the exact bits
                    : $"'[' + CONVERT(nvarchar(max), {column}) + ']'",
                _ => $"typeof({column}) || ' ' || quote({column})",
            };
            return $"SELECT {value} FROM {Table} WHERE {Quote(provider, "Id")} = {id}";
        }

        private static async Task<string> ScalarAsync(Database db, string sql) => (await db.SqlScalarAsync<string>(SqlText.Raw(sql))).ValueOrThrow() ?? "NULL";

        private static string Shorten(string text) => text.Length > 120 ? $"{text[..60]}... ({text.Length} characters)" : text;

        private static string Show(object? value) => Shorten(value switch
        {
            null => "null",
            byte[] bytes => "0x" + Convert.ToHexString(bytes),
            DateTime or DateTimeOffset or DateOnly or TimeOnly => ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture),
            string or char => $"'{value}'",
            Array array => "{" + string.Join("|", array.Cast<object>()) + "}",
            Enum => value.ToString()!,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()!,
        });
    }
}

[CL.Data.Table(Name = "lock_local")]
public partial class LockTime : IStoredCell<DateTime, DateTime?>
{
    [CL.Data.Column(Primary = true)] public int Id { get; set; }
    public DateTime Value { get; set; }
    public DateTime? Optional { get; set; }
}

[CL.Data.Table(Name = "lock_old_byte")]
public partial class LockOldByte
{
    [CL.Data.Column(Primary = true)] public int Id { get; set; }
    public byte Value { get; set; }
}

[CL.Data.DataRow]
public partial class LockOldText
{
    public bool Flag { get; set; }
    public Guid Ref { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTime Plain { get; set; }
    public decimal Amount { get; set; }
}
