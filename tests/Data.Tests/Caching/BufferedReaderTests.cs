using CL.Data.Caching;
using Microsoft.Data.Sqlite;

namespace Data.Tests.Caching;

/// <summary>A replayed result behaves like the driver's reader for NULL and for reads past the end.</summary>
public sealed class BufferedReaderTests
{
    [Fact]
    public async Task Null_is_not_converted_to_a_default_value()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT NULL, 5, x'0102', 'abc'";
        await using var live = await command.ExecuteReaderAsync();
        await using var reader = (await BufferedResultSet.CaptureAsync(live, default)).CreateReader();
        Assert.True(reader.Read());

        Assert.Throws<InvalidCastException>(() => reader.GetInt32(0));
        Assert.Throws<InvalidCastException>(() => reader.GetInt64(0));
        Assert.Throws<InvalidCastException>(() => reader.GetBoolean(0));
        Assert.Throws<InvalidCastException>(() => reader.GetString(0));
        Assert.Throws<InvalidCastException>(() => reader.GetFieldValue<int>(0));
        Assert.Throws<InvalidCastException>(() => reader.GetBytes(0, 0, new byte[1], 0, 1));
        Assert.Null(reader.GetFieldValue<int?>(0));
        Assert.Same(DBNull.Value, reader.GetFieldValue<object>(0));
        Assert.Equal(5, reader.GetFieldValue<int?>(1));
        Assert.Equal(0, reader.GetBytes(2, 5, new byte[4], 0, 4));
        Assert.Equal(0, reader.GetChars(3, 9, new char[4], 0, 4));
    }
}
