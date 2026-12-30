using System.Buffers.Binary;
using System.Numerics;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

internal enum Nvm3ObjectType
{
    DataLarge = 0,
    CounterLarge = 1,
    CounterSmall = 2,
    Deleted = 3,
    DataSmall = 7,
}

internal enum Nvm3FragmentType
{
    None = 0,
    First = 1,
    Next = 2,
    Last = 3,
}

// Where an object (or a fragment of one) is. Offset is that of the header.
internal sealed record Nvm3ObjectHeader(int Offset, Nvm3ObjectType Type, int Key, Nvm3FragmentType FragmentType, int HeaderSize, int FragmentSize)
{
    public int AlignedSize => HeaderSize + Nvm3FileSystem.Align(FragmentSize);
}

internal sealed class Nvm3Page
{
    public required int Offset { get; init; }
    public required int Size { get; init; }
    public required uint EraseCount { get; set; }
    public uint Status { get; init; } = Nvm3FileSystem.PageStatusOk;
    public bool Encrypted { get; init; }
    public required int DeviceFamily { get; init; }
    public required int WriteSize { get; init; }
    public required bool MemoryMapped { get; init; }
    public List<Nvm3ObjectHeader> Objects { get; } = [];
}

// A ring buffer of pages. Files are appended to the current page; the newest copy of a file counts.
internal sealed class Nvm3Section(List<Nvm3Page> pages)
{
    public List<Nvm3Page> Pages { get; } = pages;
    public int CurrentPage { get; set; }
    public int OffsetInPage { get; set; } = Nvm3FileSystem.PageHeaderSize;
    // The newest copy of every file that is not deleted: its fragments and the pages they are in.
    public OrderedDictionary<int, List<(int Page, Nvm3ObjectHeader Header)>> Files { get; } = [];
}

/// <summary>The NVM3 file system of a 700/800-series controller, on an image in memory.</summary>
/// <remarks>
/// Ported from zwave-js <c>nvmedit/src/lib/NVM3.ts</c> and <c>nvm3/{consts,object,page,utils}.ts</c>. It differs where zwave-js
/// loses data when the ring buffer wraps: a file that is about to be written again is not preserved (zwave-js writes the
/// old copy after the new one), fragmented files are preserved completely, a last fragment that fills its page is marked
/// as the last one, and a full NVM is an error (zwave-js never returns).
/// </remarks>
internal sealed class Nvm3FileSystem
{
    public const int ApplicationSize = 0x3000;
    public const int ProtocolSize = 0xC000 - ApplicationSize;
    // The 800 series shares one area, 8 KiB smaller than the 700 series.
    public const int SharedSize = 0xA000;
    public const int PageHeaderSize = 20;
    public const uint PageStatusOk = 0xFFFFFFFF;

    private const int WordSize = 4;
    private const int MinPageSize = 512;
    private const int MaxPageSize700 = 2048;
    private const int MaxPageSize800 = 8192;
    private const int PageCounterBits = 27;
    private const uint PageCounterMask = (1u << PageCounterBits) - 1;
    private const ushort PageMagic = 0xB29A;
    private const int KeyShift = 7;
    private const uint KeyMask = (1u << 20) - 1;
    private const uint TypeMask = 0x7F;
    private const int LargeLengthBits = 26;
    private const uint LargeLengthMask = (1u << LargeLengthBits) - 1;
    private const int FragmentTypeShift = 27;
    private const int SmallCodeShift = 27;
    private const int SmallHeaderSize = 4;
    private const int LargeHeaderSize = 8;
    private const int MaxSmallSize = 120;
    private const int CounterSize = 204;

    private readonly NvmMemory _memory;
    private readonly Nvm3Section[] _sections;

    private Nvm3FileSystem(NvmMemory memory, bool shared, Nvm3Section[] sections)
    {
        _memory = memory;
        IsShared = shared;
        _sections = sections;
    }

    // Whether application and protocol share the file system (800 series).
    public bool IsShared { get; }

    // One section when shared, else application and protocol.
    public IReadOnlyList<Nvm3Section> Sections => _sections;

    public IEnumerable<int> FileIds => _sections.SelectMany(s => s.Files.Keys);

    public Nvm3Meta Meta
    {
        get
        {
            var page = _sections[^1].Pages[0];
            return new Nvm3Meta
            {
                SharedFileSystem = IsShared,
                PageSize = page.Size,
                WriteSize = page.WriteSize,
                MemoryMapped = page.MemoryMapped,
                DeviceFamily = page.DeviceFamily,
            };
        }
    }

    public static int Align(int size) => (size + WordSize - 1) & ~(WordSize - 1);

    // ── Reading ─────────────────────────────────────────────────────────────

    public static Nvm3FileSystem Open(NvmMemory memory)
    {
        List<Nvm3Page> pages = [];
        for (var offset = 0; offset < memory.Size;)
        {
            var page = ReadPageHeader(memory, offset);
            pages.Add(page);
            offset += page.Size;
        }

        var shared = false;
        foreach (var page in pages)
        {
            var offset = page.Offset + PageHeaderSize;
            while (offset < page.Offset + page.Size && ReadObjectHeader(memory, offset) is { } header)
            {
                page.Objects.Add(header);
                offset += header.AlignedSize;
                // Only the 800 series has this file.
                if (header.Key == Nvm3Files.ApplicationVersion800) shared = true;
            }
        }

        if (shared) return new Nvm3FileSystem(memory, true, [ToSection(pages)]);
        var application = pages.Where(p => p.Offset < ApplicationSize).ToList();
        var protocol = pages.Where(p => p.Offset >= ApplicationSize).ToList();
        if (application.Count == 0 || protocol.Count == 0)
            throw new NvmException(NvmFault.InvalidFormat, "The NVM is too small for an application and a protocol section.");
        return new Nvm3FileSystem(memory, false, [ToSection(application), ToSection(protocol)]);
    }

    private static Nvm3Section ToSection(List<Nvm3Page> pages)
    {
        // Pages are written front to back, then erased and written again, so pages at the start can have an erase count
        // one higher than those at the end. The current page is the last one with the highest erase count that has an
        // object, else the last one with an object, else the first.
        var maxEraseCount = pages.Max(p => p.EraseCount);
        var current = pages.FindLastIndex(p => p.EraseCount == maxEraseCount && p.Objects.Count > 0);
        if (current == -1) current = pages.FindLastIndex(p => p.Objects.Count > 0);
        if (current == -1) current = 0;

        var section = new Nvm3Section(pages)
        {
            CurrentPage = current,
            OffsetInPage = PageHeaderSize + pages[current].Objects.Sum(o => o.AlignedSize),
        };

        // Scan backwards from the newest object. The first complete copy or deletion marker of a file counts; fragments
        // only belong together when no other file is between them.
        HashSet<int> seen = [];
        List<(int Page, Nvm3ObjectHeader Header)> parts = [];
        for (var i = 0; i < pages.Count; i++)
        {
            var index = (current - i + pages.Count) % pages.Count;
            for (var j = pages[index].Objects.Count - 1; j >= 0; j--)
            {
                var o = pages[index].Objects[j];
                if (parts.Count > 0 && (parts[0].Header.Key != o.Key || parts[0].Header.Type != o.Type)) parts = [];
                if (seen.Contains(o.Key)) continue;
                if (o.Type == Nvm3ObjectType.Deleted)
                {
                    parts = [];
                    seen.Add(o.Key);
                    continue;
                }
                switch (o.FragmentType)
                {
                    case Nvm3FragmentType.None:
                    case Nvm3FragmentType.Last:
                        parts = [(index, o)];
                        break;
                    default:
                        if (parts.Count > 0) parts.Insert(0, (index, o));
                        break;
                }
                if (parts.Count > 0 && o.FragmentType is Nvm3FragmentType.None or Nvm3FragmentType.First)
                {
                    section.Files[o.Key] = parts;
                    seen.Add(o.Key);
                    parts = [];
                }
            }
        }
        return section;
    }

    private static Nvm3Page ReadPageHeader(NvmMemory memory, int offset)
    {
        if (offset > memory.Size - PageHeaderSize) throw new NvmException(NvmFault.InvalidFormat, "The NVM ends within a page.");
        var header = memory.Read(offset, PageHeaderSize);
        var eraseCount = ReadEraseCount(header);
        var status = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        var devInfo = BinaryPrimitives.ReadUInt16LittleEndian(header[16..]);
        var encrypted = (BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) & 1) == 0;

        var bits = (devInfo >> 13) & 0b111;
        if (bits == 0b111)
        {
            // Some controllers have no valid page size here. Look for the next page (or the end of the NVM) instead.
            bits = 0;
            while (bits < 0b111)
            {
                var next = offset + (MinPageSize << bits);
                if (next == memory.Size || IsPageHeader(memory, next)) break;
                bits++;
            }
            if (bits == 0b111) throw new NvmException(NvmFault.InvalidFormat, "Could not determine the NVM page size.");
        }
        var size = MinPageSize << bits;
        if (memory.Size < offset + size) throw new NvmException(NvmFault.InvalidFormat, $"The NVM has an incomplete page at offset 0x{offset:x}.");

        return new Nvm3Page
        {
            Offset = offset,
            Size = size,
            EraseCount = eraseCount,
            Status = status,
            Encrypted = encrypted,
            DeviceFamily = devInfo & 0x7FF,
            WriteSize = (devInfo >> 11) & 1,
            MemoryMapped = ((devInfo >> 12) & 1) != 0,
        };
    }

    private static uint ReadEraseCount(ReadOnlySpan<byte> header)
    {
        var version = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) != PageMagic)
            throw new NvmException(NvmFault.InvalidFormat, "Not a valid NVM3 page.");
        if (version != 1) throw new NvmException(NvmFault.NotSupported, $"Unsupported NVM3 page version {version}.");

        // The erase counter is saved twice, once inverted, each with its own code.
        var count = ReadCounter(header[4..]);
        var inverted = ReadCounter(header[8..]);
        return count == (~inverted & PageCounterMask) ? count : throw new NvmException(NvmFault.InvalidFormat, "An NVM3 page has an invalid erase count.");

        static uint ReadCounter(ReadOnlySpan<byte> data)
        {
            var word = BinaryPrimitives.ReadUInt32LittleEndian(data);
            CheckCode(BergerCode(word, PageCounterBits), word >> PageCounterBits);
            return word & PageCounterMask;
        }
    }

    private static bool IsPageHeader(NvmMemory memory, int offset)
    {
        if (offset > memory.Size - PageHeaderSize) return false;
        try
        {
            ReadEraseCount(memory.Read(offset, PageHeaderSize));
            return true;
        }
        catch (NvmException)
        {
            return false;
        }
    }

    // Null at the end of the data in a page.
    private static Nvm3ObjectHeader? ReadObjectHeader(NvmMemory memory, int offset)
    {
        var hdr1 = memory.ReadUInt32LittleEndian(offset);
        if (hdr1 == 0xFFFFFFFF) return null;

        var key = (int)((hdr1 >> KeyShift) & KeyMask);
        var typeAndLength = (int)(hdr1 & TypeMask);
        var type = (Nvm3ObjectType)typeAndLength;
        var fragmentType = Nvm3FragmentType.None;
        var headerSize = SmallHeaderSize;
        var size = 0;
        if (type is Nvm3ObjectType.DataLarge or Nvm3ObjectType.CounterLarge)
        {
            var hdr2 = memory.ReadUInt32LittleEndian(offset + 4);
            headerSize = LargeHeaderSize;
            size = (int)(hdr2 & LargeLengthMask);
            fragmentType = (Nvm3FragmentType)((hdr1 >> FragmentTypeShift) & 0b11);
            CheckCode(BergerCode(hdr1, 32) + BergerCode(hdr2, LargeLengthBits), hdr2 >> LargeLengthBits);
        }
        else
        {
            if (typeAndLength > (int)Nvm3ObjectType.DataSmall)
            {
                // Small objects store their length in the type.
                size = typeAndLength - (int)Nvm3ObjectType.DataSmall;
                type = Nvm3ObjectType.DataSmall;
            }
            else if (type == Nvm3ObjectType.CounterSmall)
            {
                size = CounterSize;
            }
            CheckCode(BergerCode(hdr1, SmallCodeShift), hdr1 >> SmallCodeShift);
        }

        if (memory.Size < offset + headerSize + size)
            throw new NvmException(NvmFault.InvalidFormat, $"The NVM has an incomplete object at offset 0x{offset:x}.");
        return new Nvm3ObjectHeader(offset, type, key, fragmentType, headerSize, size);
    }

    public bool Has(int fileId) => Find(fileId) is not null;

    public byte[]? Get(int fileId) => Find(fileId) is { } file ? ReadFile(file) : null;

    private List<(int Page, Nvm3ObjectHeader Header)>? Find(int fileId)
    {
        foreach (var section in _sections)
            if (section.Files.TryGetValue(fileId, out var file)) return file;
        return null;
    }

    private byte[] ReadFile(List<(int Page, Nvm3ObjectHeader Header)> parts)
    {
        var ret = new byte[parts.Sum(p => p.Header.FragmentSize)];
        var position = 0;
        foreach (var (_, header) in parts)
        {
            _memory.Read(header.Offset + header.HeaderSize, header.FragmentSize).CopyTo(ret.AsSpan(position));
            position += header.FragmentSize;
        }
        return ret;
    }

    // ── Writing ─────────────────────────────────────────────────────────────

    // Writes empty pages over the whole memory.
    public static Nvm3FileSystem Erase(NvmMemory memory, Nvm3Meta? meta)
    {
        meta ??= new Nvm3Meta();
        var shared = meta.SharedFileSystem;
        var maxPageSize = shared ? MaxPageSize800 : MaxPageSize700;
        var pageSize = Math.Min(meta.PageSize ?? maxPageSize, maxPageSize);
        if (pageSize < MinPageSize || !BitOperations.IsPow2(pageSize)
            || memory.Size % pageSize != 0 || (!shared && ApplicationSize % pageSize != 0))
            throw new NvmException(NvmFault.InvalidModel, $"Invalid page size {pageSize}: the NVM must consist of whole pages of 512 bytes or a power of two of that.");

        List<Nvm3Page> application = [], protocol = [];
        for (var offset = 0; offset < memory.Size; offset += pageSize)
        {
            var page = new Nvm3Page
            {
                Offset = offset,
                Size = pageSize,
                EraseCount = 0,
                DeviceFamily = meta.DeviceFamily & 0x7FF,
                WriteSize = meta.WriteSize & 1,
                MemoryMapped = meta.MemoryMapped,
            };
            WriteEmptyPage(memory, page);
            (shared || offset < ApplicationSize ? application : protocol).Add(page);
        }
        return new Nvm3FileSystem(memory, shared, shared ? [new(application)] : [new(application), new(protocol)]);
    }

    public void Set(int fileId, byte[] data) => SetMany([new(fileId, data)]);

    // Null deletes a file.
    public void SetMany(IEnumerable<KeyValuePair<int, byte[]?>> files)
    {
        foreach (var group in files.GroupBy(f => SectionFor(f.Key)))
        {
            WriteObjects(group.Key, [.. group.Select(f => new PendingObject(f.Key, f.Value switch
            {
                null => Nvm3ObjectType.Deleted,
                { Length: <= MaxSmallSize } => Nvm3ObjectType.DataSmall,
                _ => Nvm3ObjectType.DataLarge,
            }, f.Value ?? []))]);
        }
    }

    private Nvm3Section SectionFor(int fileId)
    {
        if (IsShared) return _sections[0];
        // Files we do not know keep their section.
        foreach (var section in _sections)
            if (section.Files.ContainsKey(fileId)) return section;
        return Nvm3Files.IsApplicationFile(fileId) switch
        {
            true => _sections[0],
            false => _sections[1],
            null => throw new NvmException(NvmFault.InvalidModel, $"The NVM section of file 0x{fileId:x} is not known."),
        };
    }

    private sealed record PendingObject(int Key, Nvm3ObjectType Type, byte[] Data)
    {
        public bool IsLarge => Type is Nvm3ObjectType.DataLarge or Nvm3ObjectType.CounterLarge;
    }

    private void WriteObjects(Nvm3Section section, List<PendingObject> objects)
    {
        var page = section.Pages[section.CurrentPage];
        // zwave-js subtracts the page header twice here. It only wastes a few bytes, and keeps the output the same.
        var remaining = page.Size - PageHeaderSize - section.OffsetInPage;
        // Everything written once, plus several rounds through the whole section: more only happens when it is full.
        List<(int Page, Nvm3ObjectHeader Header)> parts = [];
        var pagesLeft = 4 * section.Pages.Count + objects.Sum(o => o.Data.Length + LargeHeaderSize) / (page.Size / 4);

        for (var i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            if (obj.Key is < 0 or > (int)KeyMask) throw new NvmException(NvmFault.InvalidModel, $"0x{obj.Key:x} is not a valid file ID.");
            parts = [];
            if (obj.IsLarge ? remaining <= LargeHeaderSize : SmallHeaderSize + Align(obj.Data.Length) > remaining) NextPage(i);

            var position = 0;
            do
            {
                // Large objects are split; every fragment but the first starts a new page. Small ones always fit now.
                if (position > 0) NextPage(i);
                var headerSize = obj.IsLarge ? LargeHeaderSize : SmallHeaderSize;
                var length = Math.Min(obj.Data.Length - position, remaining - headerSize);
                var isLast = position + length == obj.Data.Length;
                var fragmentType = position == 0
                    ? isLast ? Nvm3FragmentType.None : Nvm3FragmentType.First
                    : isLast ? Nvm3FragmentType.Last : Nvm3FragmentType.Next;

                var header = new Nvm3ObjectHeader(page.Offset + section.OffsetInPage, obj.Type, obj.Key, fragmentType, headerSize, length);
                _memory.Write(header.Offset, SerializeObject(header, obj.Data.AsSpan(position, length)));
                page.Objects.Add(header);
                parts.Add((section.CurrentPage, header));
                section.OffsetInPage += header.AlignedSize;
                remaining -= header.AlignedSize;
                position += length;
            } while (position < obj.Data.Length);

            if (obj.Type == Nvm3ObjectType.Deleted) section.Files.Remove(obj.Key);
            else section.Files[obj.Key] = parts;
        }

        // Moves on to the next page. Files in it that are still needed are written again after the others.
        void NextPage(int currentObject)
        {
            section.CurrentPage = (section.CurrentPage + 1) % section.Pages.Count;
            if (pagesLeft-- <= 0 || parts.Exists(p => p.Page == section.CurrentPage))
                throw new NvmException(NvmFault.NoSpace, "The NVM has not enough space for all files.");
            page = section.Pages[section.CurrentPage];

            foreach (var (key, file) in section.Files)
            {
                if (!file.Exists(p => p.Page == section.CurrentPage)) continue;
                if (objects.FindIndex(currentObject, o => o.Key == key) >= 0) continue;
                objects.Add(new PendingObject(key, file[0].Header.Type, ReadFile(file)));
            }

            if (page.Objects.Count > 0)
            {
                page.EraseCount = (page.EraseCount + 1) & PageCounterMask;
                page.Objects.Clear();
                WriteEmptyPage(_memory, page);
            }
            section.OffsetInPage = PageHeaderSize;
            remaining = page.Size - PageHeaderSize;
        }
    }

    private static void WriteEmptyPage(NvmMemory memory, Nvm3Page page)
    {
        var data = new byte[page.Size];
        data.AsSpan().Fill(0xFF);
        BinaryPrimitives.WriteUInt16LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), PageMagic);
        WriteCounter(data.AsSpan(4), page.EraseCount);
        WriteCounter(data.AsSpan(8), ~page.EraseCount);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), page.Status);
        var pageSizeBits = BitOperations.Log2((uint)(page.Size / MinPageSize));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16),
            (ushort)(page.DeviceFamily | (page.WriteSize << 11) | (page.MemoryMapped ? 1 << 12 : 0) | (pageSizeBits << 13)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), page.Encrypted ? (ushort)0xFFFE : (ushort)0xFFFF);
        memory.Write(page.Offset, data);

        static void WriteCounter(Span<byte> target, uint value)
        {
            value &= PageCounterMask;
            BinaryPrimitives.WriteUInt32LittleEndian(target, value | (BergerCode(value, PageCounterBits) << PageCounterBits));
        }
    }

    internal static byte[] SerializeObject(Nvm3ObjectHeader header, ReadOnlySpan<byte> data)
    {
        var ret = new byte[header.HeaderSize + data.Length];
        var hdr1 = ((uint)header.Key & KeyMask) << KeyShift;
        if (header.HeaderSize == LargeHeaderSize)
        {
            hdr1 |= (uint)header.Type | ((uint)header.FragmentType << FragmentTypeShift);
            var hdr2 = (uint)data.Length & LargeLengthMask;
            hdr2 |= (BergerCode(hdr1, 32) + BergerCode(hdr2, LargeLengthBits)) << LargeLengthBits;
            BinaryPrimitives.WriteUInt32LittleEndian(ret.AsSpan(4), hdr2);
        }
        else
        {
            hdr1 |= header.Type == Nvm3ObjectType.DataSmall ? (uint)(header.Type + data.Length) : (uint)header.Type;
            hdr1 |= BergerCode(hdr1, SmallCodeShift) << SmallCodeShift;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(ret, hdr1);
        data.CopyTo(ret.AsSpan(header.HeaderSize));
        return ret;
    }

    // The number of unset bits in the lowest numBits bits.
    internal static uint BergerCode(uint word, int numBits) =>
        (uint)(numBits - BitOperations.PopCount(numBits < 32 ? word & ((1u << numBits) - 1) : word));

    private static void CheckCode(uint actual, uint expected)
    {
        if (actual != expected) throw new NvmException(NvmFault.InvalidFormat, "The NVM is damaged: a Berger code is wrong.");
    }
}
