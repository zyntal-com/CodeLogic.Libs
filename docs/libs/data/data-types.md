# Supported C# types

You choose the C# type, and CL.Data finds the right column for it on MySQL, PostgreSQL, SQL Server and SQLite. The same class works on all four, and a value means the same on each.

```csharp
[Table]
public partial class Shop
{
    [Column(Primary = true)] public Guid Id { get; set; }
    [Column(Size = 100)] public string Name { get; set; } = "";
    public decimal Balance { get; set; }
    public DateTimeOffset Opened { get; set; }
    public Uri? Website { get; set; }
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
    public List<string> Tags { get; set; } = [];                                  // JSON
    [Column(DataType = DataType.Json)] public Address Address { get; set; } = new();   // your own class, JSON
}
```

## What you can use

| Kind | Types |
|---|---|
| Whole numbers | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `nint`, `nuint`, `Int128`, `UInt128`, `BigInteger` |
| Other numbers | `decimal`, `double`, `float`, `Half`, `Complex` |
| Yes/no and choices | `bool`, every `enum` |
| Text | `string`, `char`, `char[]`, `Rune`, `StringBuilder`, `Memory<char>`, `ReadOnlyMemory<char>` |
| Date and time | `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `TimeZoneInfo` |
| Identity and names | `Guid`, `Uri`, `Version`, `CultureInfo`, `Encoding`, `MailAddress` |
| Bytes and bits | `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, `ArraySegment<byte>`, `ImmutableArray<byte>`, `BitArray`, `BitVector32` |
| Network | `IPAddress`, `IPNetwork`, `IPEndPoint`, `PhysicalAddress` |
| Positions and shapes | `Index`, `Range`, `Point`, `Size`, `Rectangle`, their `F` versions, `Color`, `Vector2`, `Vector3`, `Vector4`, `Quaternion` |
| Collections (as JSON) | arrays, `List<T>`, `HashSet<T>`, `Queue<T>`, `Dictionary<TKey, TValue>` and similar, their interfaces, immutable collections, tuples |
| Documents | `JsonDocument`, `JsonElement`, `JsonNode`, `XDocument`, `XElement`, `XmlDocument` |
| Your own | a class or record with `DataType.Json`, a typed id with `IDataValue`, anything with a [value converter](index.md#value-converters) |

Add `?` to any of them for a column that allows `NULL`.

**Not supported:** `object`, `Type`, streams, delegates, `Stack<T>` and arrays such as `int[,]`. Using one is an error (`data.validation`) that says what to do: mark the property `[Ignore]`, store it as JSON, or give it a converter.

## Filtering, sorting and calculating

Filters and sorting work as in C#, also for `BigInteger`, `Int128` and `Version` (1.10 comes after 1.9). `Sum`, `Average` and arithmetic need a type the database can calculate with; on `Int128`, `UInt128`, `BigInteger` and `Complex` they are refused, never wrong.

## Dates, time zones and culture

**Every time is stored and returned in UTC.** Convert it when you show it:

```csharp
order.Created = DateTime.UtcNow;                                              // save

var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");           // which time to show
var local = TimeZoneInfo.ConvertTimeFromUtc(order.Created, zone);
var text = local.ToString("g", CultureInfo.GetCultureInfo("en-US"));          // how it looks
```

- **`DateTime.Now` is converted to UTC** when it is saved. You get the same moment back, in UTC.
- **A `DateTime` without a kind is taken as UTC**, for example `new DateTime(2026, 12, 22, 14, 30, 0)` or a date typed into a form. If it is a local time, convert it first with `TimeZoneInfo.ConvertTimeToUtc(value, zone)`.
- **Use `DateOnly` for a day** such as a birthday. It has no time zone and never shifts.
- **Culture only decides how a value looks as text.** It never changes what is stored: a Danish and an American server write the same values and can share a database.
- **How text sorts and compares** is up to the database's collation, not the application's culture. Set one per column with `[MySqlColumn(Collation = ...)]` and its siblings.

## Moving data between databases

Read rows from one database and write them to another through CL.Data. Each value is stored the right way for its new database.

```csharp
var copied = (await sqlServer.Bulk<Shop>().InsertAsync(
    mysql.Query<Shop>().AsAsyncEnumerable(), new BulkOptions { KeepIdentity = true })).ValueOrThrow();
```

A value the new database cannot hold is refused with `data.value_out_of_range`, not changed. The differences to know:

| Value | Moving to | What happens |
|---|---|---|
| `TimeSpan` below zero or of 24 hours and more | SQL Server | refused; use `TimeSpanTicksConverter` |
| negative `sbyte` | SQL Server | refused; use `DataType.SmallInt` |
| the seventh decimal of a second | MySQL, PostgreSQL | dropped |
| `decimal` with more than about 15 digits | SQLite | **rounded without an error** |
| text longer than its `Size`, more decimals than `Scale` | from SQLite, which ignores both | text is refused, decimals are rounded |
| NaN and infinity | databases without them | refused |

Do not copy raw rows from one database to another: a `Guid`, for example, has another byte order on MySQL. A [backup](schema-migrations.md) can only be restored to the same kind of database.

## What each type is stored as

[Stored types](stored-types.md) lists the exact column and stored value of every type. It is a contract: they never change.
