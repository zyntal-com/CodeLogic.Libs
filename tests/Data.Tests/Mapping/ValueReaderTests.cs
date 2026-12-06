using System.Data;
using CL.Data.Mapping;

namespace Data.Tests.Mapping;

public sealed class ValueReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Decimal_materialization_preserves_source_round_trip_precision(bool singlePrecision)
    {
        using var table = new DataTable();
        table.Columns.Add("Amount", singlePrecision ? typeof(float) : typeof(double));
        table.Rows.Add(singlePrecision ? (object)0.1f : 0.1d);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        Assert.Equal(0.1m, ValueReader<decimal>.Read(reader, 0));
        Assert.Equal(0.1m, ValueReader<decimal?>.Read(reader, 0));
    }

    private static DataTableReader Row(params (Type Type, object? Value)[] columns)
    {
        var table = new DataTable();
        for (var i = 0; i < columns.Length; i++) table.Columns.Add("c" + i, columns[i].Type);
        table.Rows.Add([.. columns.Select(c => c.Value ?? DBNull.Value)]);
        var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        return reader;
    }

    /// <summary>The typed (unboxed) reads return what the general conversion returns for the same value.</summary>
    [Fact]
    public void Typed_reads_match_the_general_conversion()
    {
        using var reader = Row((typeof(long), 42L), (typeof(long), 0L), (typeof(int), 7), (typeof(short), (short)3), (typeof(byte), (byte)200),
            (typeof(bool), true), (typeof(double), 1.5d), (typeof(float), 2.5f), (typeof(decimal), 9.99m), (typeof(Guid), Guid.Empty),
            (typeof(string), "text"), (typeof(byte[]), new byte[] { 1, 2 }), (typeof(long), 5_000_000_000L), (typeof(string), "17"),
            (typeof(int), null), (typeof(string), null));

        // A 64-bit integer column read as smaller integers and booleans (every SQLite integer column).
        Assert.Equal(42, ValueReader<int>.Read(reader, 0));
        Assert.Equal(42, ValueReader<int?>.Read(reader, 0));
        Assert.Equal((short)42, ValueReader<short>.Read(reader, 0));
        Assert.Equal((byte)42, ValueReader<byte?>.Read(reader, 0));
        Assert.Equal(42L, ValueReader<long?>.Read(reader, 0));
        Assert.True(ValueReader<bool>.Read(reader, 0));
        Assert.False(ValueReader<bool>.Read(reader, 1));
        Assert.False(ValueReader<bool?>.Read(reader, 1));
        Assert.Equal((DayOfWeek)42, ValueReader<DayOfWeek>.Read(reader, 0));
        Assert.Throws<OverflowException>(() => ValueReader<int>.Read(reader, 12));
        Assert.Throws<OverflowException>(() => ValueReader<short?>.Read(reader, 12));
        Assert.Throws<OverflowException>(() => ValueReader<byte>.Read(reader, 12));
        Assert.Equal(5_000_000_000L, ValueReader<long>.Read(reader, 12));

        // A nullable target whose column has the underlying type.
        Assert.Equal(7, ValueReader<int?>.Read(reader, 2));
        Assert.Equal((short)3, ValueReader<short?>.Read(reader, 3));
        Assert.Equal((byte)200, ValueReader<byte?>.Read(reader, 4));
        Assert.Equal(true, ValueReader<bool?>.Read(reader, 5));
        Assert.Equal(1.5d, ValueReader<double?>.Read(reader, 6));
        Assert.Equal(2.5f, ValueReader<float?>.Read(reader, 7));
        Assert.Equal(9.99m, ValueReader<decimal?>.Read(reader, 8));
        Assert.Equal(Guid.Empty, ValueReader<Guid?>.Read(reader, 9));

        // Text and bytes: the value itself, converted when the column holds something else.
        Assert.Equal("text", ValueReader<string>.Read(reader, 10));
        Assert.Equal(new byte[] { 1, 2 }, ValueReader<byte[]>.Read(reader, 11));
        Assert.Equal("42", ValueReader<string>.Read(reader, 0));
        Assert.Equal("text"u8.ToArray(), ValueReader<byte[]>.Read(reader, 10));
        Assert.Equal(17, ValueReader<int>.Read(reader, 13));

        // NULL.
        Assert.Null(ValueReader<int?>.Read(reader, 14));
        Assert.Null(ValueReader<string?>.Read(reader, 15));
        Assert.Null(ValueReader<byte[]?>.Read(reader, 15));
        var failure = Assert.Throws<InvalidCastException>(() => ValueReader<int>.Read(reader, 14));
        Assert.Contains("c14 is NULL but Int32 is not nullable", failure.Message);
        Assert.False(ValueReader<int>.TryRead(reader, 14, out _));
        Assert.True(ValueReader<int>.TryRead(reader, 2, out var seven));
        Assert.Equal(7, seven);
    }
}
