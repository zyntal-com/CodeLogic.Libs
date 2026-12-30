using CL.DeviceProtocols.Protocols.ZWave.Nvm;

namespace DeviceProtocols.Tests;

/// <summary>The NVM3 file system itself: codes, fragments, deletions and what happens when the ring buffer of pages wraps.</summary>
public class NvmFileSystemTests
{
    private const int File1 = 0x50100;
    private const int File2 = 0x50101;

    private static (byte[] Data, Nvm3FileSystem Fs) Create(bool shared = true, int? pageSize = null)
    {
        var data = new byte[shared ? Nvm3FileSystem.SharedSize : 0xC000];
        var fs = Nvm3FileSystem.Erase(new NvmMemory(data), new Nvm3Meta { SharedFileSystem = shared, PageSize = pageSize });
        // This file shows that the file system is a shared one.
        if (shared) fs.Set(Nvm3Files.ApplicationVersion800, [0, 0, 0, 0]);
        return (data, fs);
    }

    private static Nvm3FileSystem Reopen(byte[] data) => Nvm3FileSystem.Open(new NvmMemory(data));

    private static byte[] Bytes(int length, int seed)
    {
        var ret = new byte[length];
        new Random(seed).NextBytes(ret);
        return ret;
    }

    // From zwave-js nvm3/utils.test.ts.
    [Theory]
    [InlineData(0b1111u, 4, 0u)]
    [InlineData(0b11111111_00000000_11110000_01010011u, 27, 16u)]
    [InlineData(0xFFFFFFFEu, 27, 1u)]
    [InlineData(0u, 28, 28u)]
    public void Berger_code_counts_the_unset_bits(uint word, int bits, uint expected) => Assert.Equal(expected, Nvm3FileSystem.BergerCode(word, bits));

    // From zwave-js NVM3.test.ts.
    [Fact]
    public void Deleted_files_stay_deleted_and_can_be_created_again()
    {
        var (data, fs) = Create();
        fs.Set(File1, [1, 2, 3]);
        fs.Set(File2, [4, 5, 6]);
        fs.SetMany([new(File1, null)]);

        var reader = Reopen(data);
        Assert.False(reader.Has(File1));
        Assert.Null(reader.Get(File1));
        Assert.Equal([4, 5, 6], reader.Get(File2)!);

        reader.Set(File1, [7, 8, 9]);
        Assert.Equal([7, 8, 9], Reopen(data).Get(File1)!);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(120)] // the largest small object
    [InlineData(121)]
    [InlineData(2028 - 8)] // exactly one page
    [InlineData(5000)]
    public void Files_of_any_size_are_read_back(int length)
    {
        var (data, fs) = Create(pageSize: 2048);
        var content = Bytes(length, length);
        fs.Set(File1, content);
        Assert.Equal(content, fs.Get(File1));
        Assert.Equal(content, Reopen(data).Get(File1));
    }

    [Fact]
    public void A_last_fragment_that_fills_its_page_ends_the_file()
    {
        // zwave-js marks it as "next", and the file cannot be read back.
        var (data, fs) = Create(pageSize: 1024);
        var section = fs.Sections[0];
        var first = 1024 - 20 - section.OffsetInPage - 8;
        var content = Bytes(first + 2 * (1024 - 20 - 8), 1);
        fs.Set(File1, content);
        Assert.Equal(1024, section.OffsetInPage);
        Assert.Equal(content, Reopen(data).Get(File1));
        fs.Set(File2, [1]);
        Assert.Equal([1], Reopen(data).Get(File2)!);
    }

    [Theory]
    [InlineData(true, 8192)]
    [InlineData(true, 1024)]
    [InlineData(false, 2048)]
    [InlineData(false, 512)]
    public void Nothing_is_lost_when_the_pages_are_used_again(bool shared, int pageSize)
    {
        var (data, fs) = Create(shared, pageSize);
        var rng = new Random(pageSize);
        // Files of both sections, small, large and fragmented.
        int[] ids = [102, 103, 200, File1, File2, 0x50004, 0x50200, 0x51400, 0x54000];
        var expected = new Dictionary<int, byte[]>();
        for (var i = 0; i < 2000; i++)
        {
            var changes = new Dictionary<int, byte[]?>();
            for (var n = rng.Next(1, 4); n > 0; n--)
                changes[ids[rng.Next(ids.Length)]] = rng.Next(5) == 0 ? null : Bytes(rng.Next(3) == 0 ? rng.Next(121, 1500) : rng.Next(0, 121), i * 10 + n);
            fs.SetMany(changes);
            foreach (var (id, content) in changes)
            {
                if (content is null) expected.Remove(id);
                else expected[id] = content;
            }
            if (i % 7 == 0) fs = Reopen(data); // both what is in memory and what was written must be right
            foreach (var id in ids) Assert.Equal(expected.GetValueOrDefault(id), fs.Get(id));
        }
        Assert.All(fs.Sections, s => Assert.True(s.Pages.Max(p => p.EraseCount) > 1));
    }

    [Fact]
    public void A_full_NVM_is_an_error()
    {
        var (_, fs) = Create(shared: false);
        fs.Set(200, new byte[9000]);
        var ex = Assert.Throws<NvmException>(() => fs.Set(103, new byte[9000]));
        Assert.Equal(NvmFault.NoSpace, ex.Fault);
        Assert.Equal(NvmFault.NoSpace, Assert.Throws<NvmException>(() => Create(shared: false).Fs.Set(200, new byte[20000])).Fault);
    }

    [Fact]
    public void The_page_size_is_found_when_the_header_has_none()
    {
        var (data, fs) = Create(shared: false, pageSize: 2048);
        fs.Set(File1, [1, 2, 3]);
        for (var offset = 0; offset < data.Length; offset += 2048) data[offset + 17] |= 0b1110_0000;
        var reader = Reopen(data);
        Assert.Equal(2048, reader.Meta.PageSize);
        Assert.Equal([1, 2, 3], reader.Get(File1)!);
    }
}
