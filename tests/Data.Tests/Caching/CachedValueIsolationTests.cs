using System.Data;
using System.Text;
using CL.Data.Caching;
using CL.Data.Execution;
using Xunit;

namespace Data.Tests.Caching;

public sealed class CachedValueIsolationTests
{
    [Fact]
    public async Task Each_replay_of_a_cached_row_gets_its_own_copy_of_a_byte_array()
    {
        var table = new DataTable();
        table.Columns.Add("data", typeof(byte[]));
        table.Rows.Add([new byte[] { 1, 2, 3 }]);
        var set = await BufferedResultSet.CaptureAsync(table.CreateDataReader(), CancellationToken.None);

        var first = set.CreateReader();
        Assert.True(await first.ReadAsync());
        var bytes = (byte[])first.GetValue(0);
        bytes[0] = 99;
        first.GetFieldValue<byte[]>(0)[1] = 99;

        var second = set.CreateReader();
        Assert.True(await second.ReadAsync());
        Assert.Equal(new byte[] { 1, 2, 3 }, second.GetFieldValue<byte[]>(0));
        Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])second[0]);
    }

    [Fact]
    public void Cache_keys_tell_times_apart_that_differ_below_the_minute()
    {
        static string Key(object value)
        {
            var sb = new StringBuilder();
            Database.AppendKeyValue(sb, value, 0);
            return sb.ToString();
        }

        Assert.NotEqual(Key(new TimeOnly(10, 0, 0)), Key(new TimeOnly(10, 0, 1)));
        Assert.NotEqual(Key(new TimeOnly(10, 0, 0, 100)), Key(new TimeOnly(10, 0, 0, 200)));
        Assert.Equal(Key(new TimeOnly(10, 0, 5)), Key(new TimeOnly(10, 0, 5)));
        Assert.NotEqual(Key(TimeSpan.FromTicks(1)), Key(TimeSpan.FromTicks(2)));
        Assert.NotEqual(Key(new DateOnly(2026, 1, 1)), Key(new DateOnly(2026, 1, 2)));
    }
}
