using System.Buffers.Binary;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

// The entries of a 500-series NVM, in the order they are stored. The comments give the names in Silicon Labs' nvm_converter,
// which zwave-js uses too.
internal enum Nvm500Entry
{
    TotalEnd,                     // nvmTotalEnd
    LibrarySize,                  // nvmZWlibrarySize
    Reserved1,                    // NVM_INTERNAL_RESERVED_1_far
    HomeId,                       // EX_NVM_HOME_ID_far
    Reserved2,                    // NVM_INTERNAL_RESERVED_2_far
    LearnedHomeId,                // NVM_HOMEID_far
    NodeId,                       // NVM_NODEID_far
    ConfigurationValid0,          // NVM_CONFIGURATION_VALID_far
    ConfigurationValid1,          // NVM_CONFIGURATION_REALLYVALID_far
    Reserved3,                    // NVM_INTERNAL_RESERVED_3_far
    PreferredRepeaters,           // NVM_PREFERRED_REPEATERS_far
    PendingDiscovery,             // NVM_PENDING_DISCOVERY_far
    RtcTimers,                    // NVM_RTC_TIMERS_far
    NodeTable,                    // EX_NVM_NODE_TABLE_START_far
    RoutingTable,                 // EX_NVM_ROUTING_TABLE_START_far
    LastUsedNodeId,               // EX_NVM_LAST_USED_NODE_ID_START_far
    StaticControllerNodeId,       // EX_NVM_STATIC_CONTROLLER_NODE_ID_START_far
    PendingUpdate,                // EX_NVM_PENDING_UPDATE_far
    SucActive,                    // EX_NVM_SUC_ACTIVE_START_far
    SucNodeList,                  // EX_NVM_SUC_NODE_LIST_START_far
    SucControllerList,            // EX_NVM_SUC_CONTROLLER_LIST_START_far
    SucLastIndex,                 // EX_NVM_SUC_LAST_INDEX_START_far
    SucRoutingSlaveList,          // EX_NVM_SUC_ROUTING_SLAVE_LIST_START_far
    ZensorTable,                  // EX_NVM_ZENSOR_TABLE_START_far
    BridgeNodePool,               // EX_NVM_BRIDGE_NODEPOOL_START_far
    ControllerConfiguration,      // EX_NVM_CONTROLLER_CONFIGURATION_far
    MaxNodeId,                    // EX_NVM_MAX_NODE_ID_far
    ReservedId,                   // EX_NVM_RESERVED_ID_far
    RouteCache,                   // EX_NVM_ROUTECACHE_START_far
    RouteCacheNlwr,               // EX_NVM_ROUTECACHE_NLWR_SR_START_far
    RouteCacheMagic,              // EX_NVM_ROUTECACHE_MAGIC_far
    RouteCacheAppLock,            // EX_NVM_ROUTECACHE_APP_LOCK_far
    Security0Key,                 // NVM_SECURITY0_KEY_far
    SystemState,                  // NVM_SYSTEM_STATE
    LibraryDescriptor,            // nvmZWlibraryDescriptor
    ApplicationSize,              // nvmApplicationSize
    ApplicationMagic,             // EEOFFSET_MAGIC_far
    CommandClassCount,            // EEOFFSET_CMDCLASS_LEN_far
    CommandClasses,               // EEOFFSET_CMDCLASS_far
    WatchdogStarted,              // EEOFFSET_WATCHDOG_STARTED_far
    PowerLevelNormal,             // EEOFFSET_POWERLEVEL_NORMAL_far
    PowerLevelLow,                // EEOFFSET_POWERLEVEL_LOW_far
    PowerModeExtintEnable,        // EEOFFSET_MODULE_POWER_MODE_EXTINT_ENABLE_far
    PowerMode,                    // EEOFFSET_MODULE_POWER_MODE_far
    PowerModeWutTimeout,          // EEOFFSET_MODULE_POWER_MODE_WUT_TIMEOUT_far
    ApplicationDescriptor,        // nvmApplicationDescriptor
    HostApplicationSize,          // nvmHostApplicationSize
    HostApplicationData,          // EEOFFSET_HOST_OFFSET_START_far
    HostApplicationDescriptor,    // nvmHostApplicationDescriptor
    DescriptorSize,               // nvmDescriptorSize
    Descriptor,                   // nvmDescriptor
    DescriptorDescriptor,         // nvmDescriptorDescriptor
    EndMarker,                    // nvmModuleSizeEndMarker
}

// Size is that of one item.
internal readonly record struct Nvm500Slot(int Offset, int Size, int Count);

// The layout of one library type and range of SDK versions. The NVM consists of modules: each starts with its size and ends
// with a descriptor. Ported from zwave-js nvmedit/src/lib/nvm500/{shared.ts,impls/*.ts}.
internal sealed class Nvm500Layout
{
    public const int ModuleDescriptorSize = 5;
    public const int DescriptorSize = 12;
    public const int HostApplicationDataSize = 2048;
    public const int MaxCommandClasses = 35;
    public const int PowerLevelChannels = 3;
    private const int RtcTimersSize = 10 * 16;

    private readonly Dictionary<Nvm500Entry, Nvm500Slot> _slots = [];

    private Nvm500Layout(string name, Nvm500Library library, bool has67Entries, bool has68Entries, int applicationOffset, string[] protocolVersions)
    {
        Name = name;
        Library = library;
        ProtocolVersions = protocolVersions;
        ApplicationOffset = applicationOffset;

        const int mask = NvmEntries.NodeMaskSize;
        const int nodes = NvmEntries.MaxNodes;
        Add(Nvm500Entry.TotalEnd, 2);
        Add(Nvm500Entry.LibrarySize, 2);
        Add(Nvm500Entry.Reserved1, 1, 4);
        Add(Nvm500Entry.HomeId, 4);
        Add(Nvm500Entry.Reserved2, 1, 4);
        Add(Nvm500Entry.LearnedHomeId, 4);
        Add(Nvm500Entry.NodeId, 1);
        Add(Nvm500Entry.ConfigurationValid0, 1);
        Add(Nvm500Entry.ConfigurationValid1, 1);
        Add(Nvm500Entry.Reserved3, 1);
        Add(Nvm500Entry.PreferredRepeaters, mask + 3);
        Add(Nvm500Entry.PendingDiscovery, mask + 3);
        Add(Nvm500Entry.RtcTimers, 1, RtcTimersSize);
        Add(Nvm500Entry.NodeTable, NvmEntries.DeviceInfoSize, nodes);
        Add(Nvm500Entry.RoutingTable, mask, nodes);
        Add(Nvm500Entry.LastUsedNodeId, 1);
        Add(Nvm500Entry.StaticControllerNodeId, 1);
        Add(Nvm500Entry.PendingUpdate, mask);
        Add(Nvm500Entry.SucActive, 1);
        Add(Nvm500Entry.SucNodeList, NvmEntries.SucUpdateEntrySize, NvmEntries.SucMaxUpdates);
        Add(Nvm500Entry.SucControllerList, 1, nodes);
        Add(Nvm500Entry.SucLastIndex, 1);
        Add(Nvm500Entry.SucRoutingSlaveList, mask);
        Add(Nvm500Entry.ZensorTable, mask);
        if (library == Nvm500Library.Bridge) Add(Nvm500Entry.BridgeNodePool, mask);
        Add(Nvm500Entry.ControllerConfiguration, 1);
        Add(Nvm500Entry.MaxNodeId, 1);
        Add(Nvm500Entry.ReservedId, 1);
        Add(Nvm500Entry.RouteCache, NvmEntries.RouteSize, nodes);
        Add(Nvm500Entry.RouteCacheNlwr, NvmEntries.RouteSize, nodes);
        Add(Nvm500Entry.RouteCacheMagic, 1);
        Add(Nvm500Entry.RouteCacheAppLock, mask);
        if (has67Entries) Add(Nvm500Entry.Security0Key, 1, 16);
        if (has68Entries) Add(Nvm500Entry.SystemState, 1);
        Add(Nvm500Entry.LibraryDescriptor, ModuleDescriptorSize);
        Add(Nvm500Entry.ApplicationSize, 2);
        Add(Nvm500Entry.ApplicationMagic, 1);
        Add(Nvm500Entry.CommandClassCount, 1);
        Add(Nvm500Entry.CommandClasses, 1, MaxCommandClasses);
        Add(Nvm500Entry.WatchdogStarted, 1);
        if (has67Entries)
        {
            Add(Nvm500Entry.PowerLevelNormal, 1, PowerLevelChannels);
            Add(Nvm500Entry.PowerLevelLow, 1, PowerLevelChannels);
        }
        if (has68Entries)
        {
            Add(Nvm500Entry.PowerModeExtintEnable, 1);
            Add(Nvm500Entry.PowerMode, 1);
            Add(Nvm500Entry.PowerModeWutTimeout, 4);
        }
        Add(Nvm500Entry.ApplicationDescriptor, ModuleDescriptorSize);
        Add(Nvm500Entry.HostApplicationSize, 2);
        Add(Nvm500Entry.HostApplicationData, 1, HostApplicationDataSize);
        Add(Nvm500Entry.HostApplicationDescriptor, ModuleDescriptorSize);
        Add(Nvm500Entry.DescriptorSize, 2);
        Add(Nvm500Entry.Descriptor, DescriptorSize);
        Add(Nvm500Entry.DescriptorDescriptor, ModuleDescriptorSize);
        Add(Nvm500Entry.EndMarker, 2);
    }

    // 6.01 belongs to SDK 6.8x, but still uses the 6.7x layout (zwave-js issue 7385).
    private static readonly string[] Versions66 = ["4.33", "4.62"];
    private static readonly string[] Versions67 = ["4.60", "4.61", "5.02", "5.03", "6.01"];
    private static readonly string[] Versions68 = ["6.02", "6.03", "6.04", "6.05", "6.06", "6.07", "6.08", "6.09", "6.10"];

    public static IReadOnlyList<Nvm500Layout> All { get; } =
    [
        new("Bridge 6.6x", Nvm500Library.Bridge, false, false, 0x2FDE, Versions66),
        new("Bridge 6.7x", Nvm500Library.Bridge, true, false, 0x2FEE, Versions67),
        new("Bridge 6.8x", Nvm500Library.Bridge, true, true, 0x2FEF, Versions68),
        new("Static 6.6x", Nvm500Library.Static, false, false, 0x2FC1, Versions66),
        new("Static 6.7x", Nvm500Library.Static, true, false, 0x2FD1, Versions67),
        new("Static 6.8x", Nvm500Library.Static, true, true, 0x2FD2, Versions68),
    ];

    public string Name { get; }
    public Nvm500Library Library { get; }
    public IReadOnlyList<string> ProtocolVersions { get; }
    // Where the application module must start. It differs in every layout, which tells them apart.
    public int ApplicationOffset { get; }
    public int Size { get; private set; }

    // Null when the layout does not have the entry.
    public Nvm500Slot? this[Nvm500Entry entry] => _slots.TryGetValue(entry, out var slot) ? slot : null;

    private Nvm500Layout(Nvm500Layout other)
    {
        Name = other.Name;
        Library = other.Library;
        ProtocolVersions = other.ProtocolVersions;
        ApplicationOffset = other.ApplicationOffset;
        Size = other.Size;
        _slots = new Dictionary<Nvm500Entry, Nvm500Slot>(other._slots);
    }

    // The layout as it is in an NVM, or null when the NVM does not have it. A module can be larger than its entries: its
    // descriptor is always at its end, and the next module follows.
    public Nvm500Layout? Resolve(NvmMemory memory)
    {
        var ret = new Nvm500Layout(this);
        var start = _slots[Nvm500Entry.LibrarySize].Offset;
        foreach (var (sizeEntry, descriptorEntry, _) in Modules)
        {
            if (sizeEntry == Nvm500Entry.ApplicationSize && start != ApplicationOffset) return null;
            var size = memory.ReadUInt16BigEndian(start);
            var descriptorOffset = start + size - ModuleDescriptorSize;
            if (descriptorOffset < start || memory.ReadUInt16BigEndian(descriptorOffset) != size) return null;
            var shift = start - _slots[sizeEntry].Offset;
            for (var entry = sizeEntry; entry < descriptorEntry; entry++)
                if (_slots.TryGetValue(entry, out var slot)) ret._slots[entry] = slot with { Offset = slot.Offset + shift };
            ret._slots[descriptorEntry] = _slots[descriptorEntry] with { Offset = descriptorOffset };
            start += size;
        }
        if (start >= memory.ReadUInt16BigEndian(0)) return null;
        ret._slots[Nvm500Entry.EndMarker] = _slots[Nvm500Entry.EndMarker] with { Offset = start };
        ret.Size = start + _slots[Nvm500Entry.EndMarker].Size;
        return ret;
    }

    private void Add(Nvm500Entry entry, int size, int count = 1)
    {
        _slots[entry] = new Nvm500Slot(Size, size, count);
        Size += size * count;
    }

    // Each module's first and last entry, and the type in its descriptor.
    public static IReadOnlyList<(Nvm500Entry Size, Nvm500Entry Descriptor, byte Type)> Modules { get; } =
    [
        (Nvm500Entry.LibrarySize, Nvm500Entry.LibraryDescriptor, 0x02),
        (Nvm500Entry.ApplicationSize, Nvm500Entry.ApplicationDescriptor, 0x04),
        (Nvm500Entry.HostApplicationSize, Nvm500Entry.HostApplicationDescriptor, 0x05),
        (Nvm500Entry.DescriptorSize, Nvm500Entry.DescriptorDescriptor, 0xFF),
    ];
}

// Product and versions, in the NVM's own descriptor.
internal sealed record Nvm500Descriptor(ushort ManufacturerId, ushort FirmwareId, ushort ProductType, ushort ProductId, string FirmwareVersion, string ProtocolVersion)
{
    public static Nvm500Descriptor Parse(ReadOnlySpan<byte> data) => new(
        BinaryPrimitives.ReadUInt16BigEndian(data),
        BinaryPrimitives.ReadUInt16BigEndian(data[2..]),
        BinaryPrimitives.ReadUInt16BigEndian(data[4..]),
        BinaryPrimitives.ReadUInt16BigEndian(data[6..]),
        $"{data[8]}.{data[9]}",
        // Protocol versions are written as "6.07".
        $"{data[10]}.{data[11]:00}");

    public byte[] Encode()
    {
        var ret = new byte[Nvm500Layout.DescriptorSize];
        BinaryPrimitives.WriteUInt16BigEndian(ret, ManufacturerId);
        BinaryPrimitives.WriteUInt16BigEndian(ret.AsSpan(2), FirmwareId);
        BinaryPrimitives.WriteUInt16BigEndian(ret.AsSpan(4), ProductType);
        BinaryPrimitives.WriteUInt16BigEndian(ret.AsSpan(6), ProductId);
        (ret[8], ret[9]) = NvmEntries.ParseShortVersion(FirmwareVersion);
        (ret[10], ret[11]) = NvmEntries.ParseShortVersion(ProtocolVersion);
        return ret;
    }
}

/// <summary>A 500-series NVM image in memory: entries at fixed places.</summary>
/// <remarks>Ported from zwave-js <c>nvmedit/src/lib/NVM500.ts</c>.</remarks>
internal sealed class Nvm500Image
{
    private const byte ConfigurationValid0 = 0x54;
    private const byte ConfigurationValid1 = 0xA5;
    private const byte RouteCacheValid = 0x4A;
    private const byte ApplicationMagic = 0x42;

    private readonly NvmMemory _memory;

    private Nvm500Image(NvmMemory memory, Nvm500Layout layout, Nvm500Descriptor descriptor)
    {
        _memory = memory;
        Layout = layout;
        Descriptor = descriptor;
    }

    public Nvm500Layout Layout { get; }
    public Nvm500Descriptor Descriptor { get; }

    public static Nvm500Image Open(NvmMemory memory)
    {
        foreach (var known in Nvm500Layout.All)
        {
            try
            {
                if (known.Resolve(memory) is not { } layout) continue;
                var descriptor = Nvm500Descriptor.Parse(memory.Read(layout[Nvm500Entry.Descriptor]!.Value.Offset, Nvm500Layout.DescriptorSize));
                var image = new Nvm500Image(memory, layout, descriptor);
                if (image.GetByte(Nvm500Entry.ApplicationMagic) == ApplicationMagic
                    && image.GetByte(Nvm500Entry.ConfigurationValid0) == ConfigurationValid0
                    && image.GetByte(Nvm500Entry.ConfigurationValid1) == ConfigurationValid1
                    && image.GetByte(Nvm500Entry.RouteCacheMagic) == RouteCacheValid
                    && layout.ProtocolVersions.Contains(descriptor.ProtocolVersion)
                    && NvmEntries.IsFilledWith(image.Get(Nvm500Entry.EndMarker), 0))
                    return image;
            }
            catch (NvmException)
            {
                // The NVM ends before the layout does.
            }
        }
        throw new NvmException(NvmFault.NotSupported,
            "No known 500-series NVM layout matches. The NVM must belong to a controller with Z-Wave SDK 6.61 or newer.");
    }

    // Writes an empty NVM. The memory must have the size of the layout.
    public static Nvm500Image Erase(NvmMemory memory, Nvm500Layout layout, Nvm500Descriptor descriptor)
    {
        var blank = new byte[layout.Size];
        blank.AsSpan().Fill(0xFF);
        memory.Write(0, blank);

        var image = new Nvm500Image(memory, layout, descriptor);
        foreach (var (sizeEntry, descriptorEntry, type) in Nvm500Layout.Modules)
        {
            var start = layout[sizeEntry]!.Value.Offset;
            var end = layout[descriptorEntry]!.Value.Offset + Nvm500Layout.ModuleDescriptorSize;
            byte[] size = [(byte)((end - start) >> 8), (byte)(end - start)];
            var (major, minor) = NvmEntries.ParseShortVersion(
                descriptorEntry == Nvm500Entry.LibraryDescriptor ? descriptor.ProtocolVersion : descriptor.FirmwareVersion);
            image.Set(sizeEntry, size);
            image.Set(descriptorEntry, [.. size, type, major, minor]);
        }

        // Points to the last byte.
        var last = layout.Size - 1;
        image.Set(Nvm500Entry.TotalEnd, [(byte)(last >> 8), (byte)last]);
        image.Set(Nvm500Entry.ConfigurationValid0, [ConfigurationValid0]);
        image.Set(Nvm500Entry.ConfigurationValid1, [ConfigurationValid1]);
        image.Set(Nvm500Entry.ApplicationMagic, [ApplicationMagic]);
        image.Set(Nvm500Entry.RouteCacheMagic, [RouteCacheValid]);
        image.Set(Nvm500Entry.Descriptor, descriptor.Encode());

        foreach (var entry in (Nvm500Entry[])[Nvm500Entry.EndMarker, Nvm500Entry.Reserved1, Nvm500Entry.Reserved3, Nvm500Entry.RtcTimers,
            Nvm500Entry.SucActive, Nvm500Entry.ZensorTable, Nvm500Entry.Security0Key, Nvm500Entry.NodeTable, Nvm500Entry.RoutingTable,
            Nvm500Entry.RouteCache, Nvm500Entry.RouteCacheNlwr])
            image.Fill(entry, 0x00);
        image.Fill(Nvm500Entry.SucControllerList, 0xFE);
        return image;
    }

    private void Fill(Nvm500Entry entry, byte value)
    {
        if (Layout[entry] is not { } slot) return;
        var data = new byte[slot.Size * slot.Count];
        data.AsSpan().Fill(value);
        _memory.Write(slot.Offset, data);
    }

    // The bytes of all items; null when the layout does not have the entry.
    public byte[]? Get(Nvm500Entry entry) => Layout[entry] is { } slot ? _memory.Read(slot.Offset, slot.Size * slot.Count).ToArray() : null;

    // The bytes of one item.
    public byte[]? Get(Nvm500Entry entry, int index) =>
        Layout[entry] is { } slot && index >= 0 && index < slot.Count ? _memory.Read(slot.Offset + index * slot.Size, slot.Size).ToArray() : null;

    public byte? GetByte(Nvm500Entry entry) => Layout[entry] is { } slot ? _memory.Read(slot.Offset, 1)[0] : null;

    public uint? GetUInt32(Nvm500Entry entry) => Get(entry) is { } data ? BinaryPrimitives.ReadUInt32BigEndian(data) : null;

    // Writes from the first item on; what the data does not reach stays. False when the layout does not have the entry.
    public bool Set(Nvm500Entry entry, byte[] data)
    {
        if (Layout[entry] is not { } slot) return false;
        if (data.Length > slot.Size * slot.Count)
            throw new NvmException(NvmFault.InvalidModel, $"{entry} has {data.Length} bytes, but the NVM only has room for {slot.Size * slot.Count}.");
        _memory.Write(slot.Offset, data);
        return true;
    }

    public bool Set(Nvm500Entry entry, int index, byte[] data)
    {
        if (Layout[entry] is not { } slot || index < 0 || index >= slot.Count) return false;
        _memory.Write(slot.Offset + index * slot.Size, data);
        return true;
    }

    public bool SetUInt32(Nvm500Entry entry, uint value)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(data, value);
        return Set(entry, data);
    }
}
