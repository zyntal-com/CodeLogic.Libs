using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

/// <summary>Which controllers an NVM belongs to.</summary>
public enum NvmSeries
{
    /// <summary>500 series: entries at fixed places.</summary>
    Series500,
    /// <summary>700 series: NVM3 files, with separate areas for application and protocol.</summary>
    Series700,
    /// <summary>800 series (and 700-series controllers with the shared file system): NVM3 files in one area.</summary>
    Series800,
}

/// <summary>
/// Reads and changes single values or files in an NVM image, e.g. a backup from <c>ZWaveDriver.BackupNvmRawAsync</c>. It works
/// on a copy; <see cref="ToArray"/> returns the changed image. To change the NVM of a connected controller, use
/// <c>ZWaveDriver.EditNvmAsync</c>. Not thread-safe.
/// </summary>
/// <remarks>Ported from zwave-js <c>NVM3Adapter</c> and <c>NVM500Adapter</c> (<c>nvmedit/src/lib/nvm3/adapter.ts</c>, <c>nvm500/adapter.ts</c>).</remarks>
public sealed class NvmEditor
{
    private byte[] _data;
    private NvmAdapter _adapter;
    private readonly List<(int Offset, byte[] Data)> _writes = [];

    private NvmEditor(byte[] data)
    {
        _data = data;
        (_adapter, Series, PageSize) = Load(new NvmMemory(data));
    }

    /// <summary>Which controllers the NVM belongs to.</summary>
    public NvmSeries Series { get; }

    /// <summary>Whether there are changes that <see cref="Commit"/> has not put into the image yet.</summary>
    public bool HasPendingChanges { get; private set; }

    // Of the NVM3 file system; 0 on the 500 series.
    internal int PageSize { get; }

    // What Commit wrote, in order, so the same can be written to a controller.
    internal IReadOnlyList<(int Offset, byte[] Data)> Writes => _writes;

    /// <summary>
    /// Opens an NVM image of any series. Fails with <see cref="ZWaveErrors.NvmInvalid"/> or <see cref="ZWaveErrors.NvmNotSupported"/>.
    /// </summary>
    /// <param name="nvm">The raw NVM. It is copied.</param>
    public static Result<NvmEditor> Open(ReadOnlyMemory<byte> nvm) => NvmException.Guard(() => new NvmEditor(nvm.ToArray()));

    private static (NvmAdapter Adapter, NvmSeries Series, int PageSize) Load(NvmMemory memory)
    {
        try
        {
            var fs = Nvm3FileSystem.Open(memory);
            return (new Nvm3Adapter(fs), fs.IsShared ? NvmSeries.Series800 : NvmSeries.Series700, fs.Meta.PageSize!.Value);
        }
        catch (NvmException ex) when (ex.Fault == NvmFault.InvalidFormat)
        {
            return (new Nvm500Adapter(Nvm500Image.Open(memory)), NvmSeries.Series500, 0);
        }
    }

    // ── Values ──────────────────────────────────────────────────────────────

    /// <summary>Reads a value. Fails with <see cref="ZWaveErrors.NvmObjectNotFound"/> when the NVM does not have it.</summary>
    /// <typeparam name="T">The value's type.</typeparam>
    /// <param name="property">The value, from <see cref="NvmProperties"/>.</param>
    public Result<T> Get<T>(NvmProperty<T> property) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(property);
        return NvmException.Guard(() => Current500 is { } pending ? pending.Get(property) : _adapter.Get(property));
    }

    /// <summary>
    /// Changes a value; <see cref="Commit"/> puts it into the image. Fails with <see cref="ZWaveErrors.NvmNotSupported"/> when
    /// this NVM cannot store it, <see cref="ZWaveErrors.NvmObjectNotFound"/> when the file it is part of does not exist, and
    /// <see cref="ZWaveErrors.NvmModelInvalid"/> when the value is out of range.
    /// </summary>
    /// <typeparam name="T">The value's type.</typeparam>
    /// <param name="property">The value, from <see cref="NvmProperties"/>.</param>
    /// <param name="value">The new value.</param>
    public Result Set<T>(NvmProperty<T> property, T value) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        return Change(a => a.Set(property, value), property);
    }

    /// <summary>
    /// Deletes a value. Values that share a file (the controller information, the device class, ...) are deleted together.
    /// The 500 series has no files: there only values with an empty form can be deleted (node information, routes, node
    /// lists, update entries, application data), and others fail with <see cref="ZWaveErrors.NvmNotSupported"/>.
    /// </summary>
    /// <typeparam name="T">The value's type.</typeparam>
    /// <param name="property">The value, from <see cref="NvmProperties"/>.</param>
    public Result Delete<T>(NvmProperty<T> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Change(a => a.SetValue(property.Kind, property.Node, null), property);
    }

    private Result Change(Func<NvmAdapter, bool> change, object what)
    {
        var r = NvmException.Guard(() => change(Changing())
            ? true
            : throw new NvmException(NvmFault.NotSupported, $"The NVM of this controller cannot store {what}."));
        if (r.IsFailure) return r.Error!;
        HasPendingChanges = true;
        return Result.Success();
    }

    // ── Files (700/800 series) ──────────────────────────────────────────────

    /// <summary>The IDs of all files, in ascending order; empty on the 500 series.</summary>
    public IReadOnlyList<int> FileIds => _adapter is Nvm3Adapter a ? [.. a.FileIds] : [];

    /// <summary>Reads a file. Fails with <see cref="ZWaveErrors.NvmObjectNotFound"/> when it does not exist. Not on the 500 series.</summary>
    /// <param name="fileId">The NVM3 object key.</param>
    public Result<byte[]> GetFile(int fileId) => NvmException.Guard(() => (byte[])Files().ExpectFile(fileId).Clone());

    /// <summary>
    /// Changes or creates a file; <see cref="Commit"/> puts it into the image. The content is not checked. A new file must have a
    /// known ID on the 700 series, because the ID decides the area it belongs to. Not on the 500 series.
    /// </summary>
    /// <param name="fileId">The NVM3 object key.</param>
    /// <param name="data">The content.</param>
    public Result SetFile(int fileId, ReadOnlyMemory<byte> data) => ChangeFile(fileId, data.ToArray());

    /// <summary>Deletes a file. Fails with <see cref="ZWaveErrors.NvmObjectNotFound"/> when it does not exist. Not on the 500 series.</summary>
    /// <param name="fileId">The NVM3 object key.</param>
    public Result DeleteFile(int fileId)
    {
        var existing = GetFile(fileId);
        return existing.IsFailure ? existing.Error! : ChangeFile(fileId, null);
    }

    private Result ChangeFile(int fileId, byte[]? data)
    {
        var r = NvmException.Guard(() =>
        {
            Files().SetFile(fileId, data);
            return true;
        });
        if (r.IsFailure) return r.Error!;
        HasPendingChanges = true;
        return Result.Success();
    }

    private Nvm3Adapter Files() =>
        _adapter as Nvm3Adapter ?? throw new NvmException(NvmFault.NotSupported, "The NVM of the 500 series has no files.");

    // ── Commit ──────────────────────────────────────────────────────────────

    // The 500-series adapter writes at once, so it gets its own copy until Commit.
    private (NvmMemory Memory, Nvm500Adapter Adapter)? _pending500;

    private Nvm500Adapter? Current500 => _pending500?.Adapter;

    private NvmAdapter Changing()
    {
        if (_adapter is not Nvm500Adapter) return _adapter;
        if (_pending500 is null)
        {
            var memory = new NvmMemory((byte[])_data.Clone(), recordWrites: true);
            _pending500 = (memory, new Nvm500Adapter(Nvm500Image.Open(memory)));
        }
        return _pending500.Value.Adapter;
    }

    /// <summary>
    /// Puts the changes into the image. When it fails (<see cref="ZWaveErrors.NvmNoSpace"/>, or a file ID that is not known),
    /// the image stays as it was and the changes stay pending.
    /// </summary>
    public Result Commit()
    {
        if (!HasPendingChanges) return Result.Success();
        if (_pending500 is { } pending)
        {
            _writes.AddRange(pending.Memory.Writes);
            _data = pending.Memory.Data;
            _adapter = pending.Adapter;
            _pending500 = null;
        }
        else
        {
            var r = NvmException.Guard(() =>
            {
                var memory = new NvmMemory((byte[])_data.Clone(), recordWrites: true);
                var fs = Nvm3FileSystem.Open(memory);
                fs.SetMany(Files().PendingFiles);
                return (memory, new Nvm3Adapter(fs));
            });
            if (r.IsFailure) return r.Error!;
            _writes.AddRange(r.Value.memory.Writes);
            _data = r.Value.memory.Data;
            _adapter = r.Value.Item2;
        }
        HasPendingChanges = false;
        return Result.Success();
    }

    /// <summary>Returns a copy of the image with all committed changes.</summary>
    public byte[] ToArray() => (byte[])_data.Clone();
}
