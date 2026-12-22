# Locked: how types are stored

This page is a contract. The column type and the stored value of every C# type below **do not change**: not in a later 5.x version, and not for speed, security or tidiness. Your tables and the data in them keep their meaning.

The exact values are pinned by tests on MySQL, PostgreSQL, SQL Server and SQLite. A change to any of them fails the build.

## The rules

1. A default column type never changes.
2. A stored value never gets another form.
3. Every value CL.Data has ever written stays readable.
4. Something better gets a **new name** you choose yourself (a `DataType`, a converter or an attribute). The default stays.

## Column types

| C# type | MySQL | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|---|
| `bool` | `TINYINT(1)` | `boolean` | `bit` | `INTEGER` 0/1 |
| `byte` | `TINYINT UNSIGNED` | `smallint` | `tinyint` | `INTEGER` |
| `sbyte` | `TINYINT` | `smallint` | `tinyint` | `INTEGER` |
| `short`, `ushort` | `SMALLINT` | `smallint` | `smallint` | `INTEGER` |
| `int`, `uint` | `INT` | `integer` | `int` | `INTEGER` |
| `long`, `ulong` | `BIGINT` | `bigint` | `bigint` | `INTEGER` |
| `decimal` | `DECIMAL(18,2)` | `numeric(18,2)` | `decimal(18,2)` | `NUMERIC` |
| `float` | `FLOAT` | `real` | `real` | `REAL` |
| `double` | `DOUBLE` | `double precision` | `float` | `REAL` |
| `char` | `CHAR(1)` | `char(1)` | `nchar(1)` | `TEXT` |
| `string` | `VARCHAR(255)` | `varchar(255)` | `nvarchar(255)` | `TEXT` |
| `string` with `Size = -1` | `LONGTEXT` | `text` | `nvarchar(max)` | `TEXT` |
| `byte[]` | `LONGBLOB` | `bytea` | `varbinary(max)` | `BLOB` |
| `Guid` | `BINARY(16)`, RFC byte order | `uuid` | `uniqueidentifier` | `BLOB`, .NET byte order |
| `DateOnly` | `DATE` | `date` | `date` | `TEXT` `yyyy-MM-dd` |
| `TimeOnly` | `TIME(6)` | `time(6)` | `time(7)` | `TEXT` `HH:mm:ss.FFFFFFF` |
| `TimeSpan` | `TIME(6)` | `interval` | `time(7)` | `TEXT` `[-][d.]hh:mm:ss[.fffffff]` |
| `DateTime` | `DATETIME(6)` | `timestamptz(6)` | `datetime2(7)` | `TEXT` `yyyy-MM-dd HH:mm:ss.FFFFFFF` |
| `DateTimeOffset` | `DATETIME(6)` | `timestamptz(6)` | `datetimeoffset(7)` | `TEXT`, as `DateTime` plus `+00:00` |
| `enum` | its number type | its number type | its number type | `INTEGER` |

`Size`, `Precision` and `Scale` on `[Column]` set the length and digits (SQLite ignores them).

MySQL tables created before 5.0.140 have a signed `TINYINT` for a `byte`. They stay readable and hold 0 to 127.

### Chosen with `DataType`

| `DataType` | MySQL | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|---|
| `FixedString` | `CHAR(n)` | `char(n)` | `nchar(n)` | `TEXT` |
| `Text` | `LONGTEXT` | `text` | `nvarchar(max)` | `TEXT` |
| `Binary` with a size | `VARBINARY(n)` | `bytea` | `varbinary(n)` | `BLOB` |
| `FixedBinary` | `BINARY(n)` | `bytea` | `binary(n)` | `BLOB` |
| `Json` | `JSON` | `jsonb` | `nvarchar(max)` with an `ISJSON` check | `TEXT` |
| `Xml` | `LONGTEXT` | `xml` | `xml` | `TEXT` |
| `RowVersion` | `BIGINT` | `bigint` | `rowversion` | `BLOB` |

`Geometry` and `Geography` have a column type but no value conversion, so their values are not part of this contract.

### Chosen with a converter

| Converter | Stored as |
|---|---|
| `EnumToStringConverter<T>` | the member's name; read without regard to case |
| `TimeSpanTicksConverter` | ticks in a 64-bit integer |
| `GuidToStringConverter` | lower-case text with hyphens |
| `JsonValueConverter<T>` | a JSON document |
| `IDataValue<TSelf, TStore>` | whatever `TStore` is stored as |

## How values are converted

**Written**

- `DateTime`: UTC is kept, local time is converted to UTC, and a value without a kind is taken as UTC.
- `DateTimeOffset` is converted to UTC; the original offset is not kept.
- MySQL and PostgreSQL keep microseconds and drop the seventh digit. SQL Server and SQLite keep all seven.
- With a smaller `Precision` or `Scale` the value is rounded, in single inserts and in bulk copies alike. SQLite does not round.
- A Guid with a text `DataType` is refused (`data.validation`): use `GuidToStringConverter`.

**Read**

| Read as | Also accepts |
|---|---|
| `bool` | a number (not 0 is true), `"1"`, `"true"`, `"false"` |
| `Guid` | 16 bytes in .NET byte order, or text |
| `DateTime`, `DateTimeOffset` | each other and text; without a time zone it is UTC, and the result always is |
| `DateOnly`, `TimeOnly` | date and time values, and text |
| `TimeSpan` | text and ticks |
| `enum` | its number or its name |
| `decimal` from a floating-point number | through its shortest text, so 0.1 stays 0.1 |

**Raw SQL** does not know which column a value is for. It is stored by its C# type, without the column's own converter: an enum stored by name is written as its number, and a time written to a hand-declared PostgreSQL `timestamp` column shifts with the session's time zone. Convert such a value yourself, or register the converter for the type.

## Limits that are part of the contract

A value that does not fit is refused with `data.value_out_of_range`; it is never stored as something else, except where noted.

| Type | Limit | For the full range |
|---|---|---|
| `ushort`, `uint` | half the range on the server databases | `DataType.Int`, `DataType.BigInt`, or `[MySqlColumn(Unsigned = true)]` |
| `ulong` | up to 9,223,372,036,854,775,807 | `DataType.Decimal` with `Precision = 20, Scale = 0` (not on SQLite) |
| `sbyte` | no negative values on SQL Server | `DataType.SmallInt` |
| `TimeSpan` | 0 to 24 hours on SQL Server, 838:59:59 either way on MySQL | `TimeSpanTicksConverter` |
| `decimal` on SQLite | about 15 digits; more are **rounded without an error** | store a `string` or a scaled `long` |
| `float`, `double` | NaN only on PostgreSQL; infinity on PostgreSQL and SQLite | |
| JSON | MySQL and PostgreSQL reformat the document | |
| Fixed-length text and bytes | padded, depending on the database | |
| XML | cannot be compared in a filter on PostgreSQL and SQL Server | |
