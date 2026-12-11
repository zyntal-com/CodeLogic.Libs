namespace CL.ZWave.Devices.Files;

/// <summary>A device file and its app file (if any).</summary>
/// <param name="Device">The driver-side file.</param>
/// <param name="App">The application-side file, or null.</param>
public sealed record DeviceEntry(DeviceFile Device, DeviceAppFile? App);

/// <summary>
/// The device files an application uses. CL.ZWave ships no device files itself: the application adds folders laid out
/// as <c>&lt;folder&gt;/&lt;manufacturer&gt;/&lt;device&gt;.json</c> (+ <c>&lt;device&gt;.app.json</c>), such as the
/// collection in the repository's <c>CL.ZWave/devices</c>.
/// </summary>
/// <remarks>
/// Folders added first win: a file whose ID is already loaded is skipped, and <see cref="Find"/> prefers files from
/// earlier folders (then the most specific match). Put the application's own folder before a shared one to
/// override it. A bad file is recorded in <see cref="Errors"/> and skipped; it never stops loading.
/// Files in the folder root (README, <c>manufacturers.json</c>) and in <c>schema</c> folders are ignored.
/// </remarks>
public sealed class DeviceRepository
{
    private const string AppSuffix = ".app.json";
    private readonly Lock _lock = new();
    private readonly List<(DeviceFile File, int Order)> _devices = [];
    private readonly Dictionary<string, DeviceAppFile> _apps = new(StringComparer.Ordinal);
    private readonly List<DeviceFileError> _errors = [];
    private int _folder; // files of the same folder (or Add call) share an order

    /// <summary>An empty repository.</summary>
    public static DeviceRepository Empty => new();

    /// <summary>Creates a repository from folders (first wins).</summary>
    public static DeviceRepository Load(params IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var repo = new DeviceRepository();
        foreach (var folder in folders) repo.AddFolder(folder);
        return repo;
    }

    /// <summary>The loaded device files.</summary>
    public IReadOnlyList<DeviceFile> Devices
    {
        get
        {
            lock (_lock) return [.. _devices.Select(d => d.File)];
        }
    }

    /// <summary>Problems found while loading.</summary>
    public IReadOnlyList<DeviceFileError> Errors
    {
        get
        {
            lock (_lock) return [.. _errors];
        }
    }

    /// <summary>Adds every device file under <paramref name="folder"/>.</summary>
    /// <returns>The number of device files added.</returns>
    public int AddFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var root = Path.GetFullPath(folder);
        if (!Directory.Exists(root))
        {
            lock (_lock) _errors.Add(new DeviceFileError(root, "", "The folder does not exist."));
            return 0;
        }
        var files = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
            .Select(f => (Full: f, Relative: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => f.Relative.Contains('/', StringComparison.Ordinal)
                && !f.Relative.Split('/').Contains("schema", StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f.Relative, StringComparer.Ordinal)
            .ToList();
        var added = 0;
        var apps = new List<(string Json, string Source, string ExpectedId)>();
        foreach (var (full, relative) in files)
        {
            var isApp = relative.EndsWith(AppSuffix, StringComparison.OrdinalIgnoreCase);
            var expectedId = relative[..^(isApp ? AppSuffix.Length : ".json".Length)];
            string json;
            try
            {
                json = File.ReadAllText(full);
            }
            catch (IOException ex)
            {
                lock (_lock) _errors.Add(new DeviceFileError(full, "", ex.Message));
                continue;
            }
            if (isApp) apps.Add((json, full, expectedId));
            else if (AddDevice(json, full, expectedId)) added++;
        }
        // Apps after devices, so the partner check sees the whole folder.
        foreach (var (json, source, expectedId) in apps) AddApp(json, source, expectedId);
        lock (_lock) _folder++;
        return added;
    }

    /// <summary>Adds one device file and, optionally, its app file (from text, e.g. embedded by an application).</summary>
    /// <param name="deviceJson">The <c>.json</c> content.</param>
    /// <param name="appJson">The <c>.app.json</c> content, or null.</param>
    /// <param name="source">Name for messages.</param>
    /// <returns>Whether the device file was added.</returns>
    public bool Add(string deviceJson, string? appJson = null, string source = "(text)")
    {
        ArgumentNullException.ThrowIfNull(deviceJson);
        var added = AddDevice(deviceJson, source, null);
        if (added && appJson is not null) AddApp(appJson, source + " (app)", null);
        lock (_lock) _folder++;
        return added;
    }

    private bool AddDevice(string json, string source, string? expectedId)
    {
        var errors = new List<DeviceFileError>();
        var file = DeviceFileReader.ReadDevice(json, source, errors);
        lock (_lock)
        {
            _errors.AddRange(errors);
            if (file is null) return false;
            if (expectedId is not null && !string.Equals(file.Id, expectedId, StringComparison.Ordinal))
            {
                _errors.Add(new DeviceFileError(source, "$.id", $"The ID must match the file's place: \"{expectedId}\"."));
                return false;
            }
            if (_devices.Any(d => d.File.Id == file.Id)) return false; // an earlier folder has it
            _devices.Add((file, _folder));
            return true;
        }
    }

    private void AddApp(string json, string source, string? expectedId)
    {
        var errors = new List<DeviceFileError>();
        var file = DeviceFileReader.ReadApp(json, source, errors);
        lock (_lock)
        {
            _errors.AddRange(errors);
            if (file is null) return;
            if (expectedId is not null && !string.Equals(file.Device, expectedId, StringComparison.Ordinal))
            {
                _errors.Add(new DeviceFileError(source, "$.device", $"The device must match the file's place: \"{expectedId}\"."));
                return;
            }
            if (!_devices.Any(d => d.File.Id == file.Device))
            {
                _errors.Add(new DeviceFileError(source, "$.device", $"There is no device file \"{file.Device}\" for this app file."));
                return;
            }
            _apps.TryAdd(file.Device, file);
        }
    }

    /// <summary>The device file with this ID, with its app file.</summary>
    public DeviceEntry? Get(string id)
    {
        lock (_lock)
        {
            var file = _devices.FirstOrDefault(d => d.File.Id == id).File;
            return file is null ? null : new DeviceEntry(file, _apps.GetValueOrDefault(file.Id));
        }
    }

    /// <summary>
    /// The file for a device: from the earliest folder, then the most specific match (product ID, then product type).
    /// An unknown <paramref name="firmware"/> matches any firmware range.
    /// </summary>
    public DeviceEntry? Find(DeviceId id, Version? firmware = null)
    {
        lock (_lock)
        {
            var best = _devices
                .SelectMany(d => d.File.Match.Where(m => m.Matches(id, firmware)).Select(m => (d.File, d.Order, Specific: Specificity(m))))
                .OrderBy(x => x.Order).ThenByDescending(x => x.Specific)
                .Select(x => x.File)
                .FirstOrDefault();
            return best is null ? null : new DeviceEntry(best, _apps.GetValueOrDefault(best.Id));
        }
    }

    private static int Specificity(DeviceFileMatch m) =>
        (m.ProductId is null ? 0 : 2) + (m.ProductType is null ? 0 : 1) + (m.FirmwareMin is null && m.FirmwareMax is null ? 0 : 4);
}
