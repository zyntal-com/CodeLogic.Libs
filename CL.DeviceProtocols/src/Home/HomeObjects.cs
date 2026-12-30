using System.Collections;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Home;

/// <summary>
/// A part of the home: a building, a floor, a room, the garden, or whatever is useful. Objects form a tree
/// (<see cref="ParentId"/>), and every device can belong to one. Change one with <c>with</c> and <see cref="HomeObjects.SaveAsync"/>:
/// <c>await objects.SaveAsync(kitchen with { Icon = "kitchen" })</c>.
/// </summary>
/// <param name="Id">Its number, which stays the same when it is renamed or moved.</param>
/// <param name="Name">Its name.</param>
public sealed record HomeObject(int Id, string Name)
{
    /// <summary>The object it is in, or null at the top.</summary>
    public int? ParentId { get; init; }

    /// <summary>Its place among the objects with the same parent, lowest first; those with the same number go by name.</summary>
    public int Order { get; init; }

    /// <summary>An icon name for applications.</summary>
    public string? Icon { get; init; }

    /// <summary>A colour for applications, e.g. <c>#2a9d8f</c>.</summary>
    public string? Color { get; init; }

    /// <summary>The colour of text on <see cref="Color"/>.</summary>
    public string? TextColor { get; init; }

    /// <summary>An image for applications: an address or a path.</summary>
    public string? Image { get; init; }

    /// <summary>Whether applications show it at all.</summary>
    public bool IsVisible { get; init; } = true;

    /// <summary>Whether it is on the dashboard; when not, it is still shown when someone opens it.</summary>
    public bool OnDashboard { get; init; } = true;

    /// <summary>Whether its devices count in the summary of the objects above it and of the whole home.</summary>
    public bool InSummary { get; init; } = true;
}

/// <summary>
/// The objects of the home, as a tree. They are kept in <c>objects.json</c>. Nothing in them is about one kind
/// of network, so the devices of all networks can be in the same tree.
/// </summary>
public sealed class HomeObjects : IReadOnlyCollection<HomeObject>
{
    /// <summary>The name of the file.</summary>
    public const string FileName = "objects.json";

    /// <summary>The most characters in a name.</summary>
    public const int MaxNameLength = 100;
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly SemaphoreSlim _saving = new(1, 1);
    private volatile Tree _tree = Empty(1);
    private string? _path;

    // Never changed, only replaced: readers need no lock. Moved: where the content of a removed object went.
    private sealed record Tree(IReadOnlyDictionary<int, HomeObject> All, IReadOnlyDictionary<int, int?> Moved, int Next);

    private static Tree Empty(int next) => new(new Dictionary<int, HomeObject>(), new Dictionary<int, int?>(), next);

    /// <summary>Objects that are only kept in memory.</summary>
    public HomeObjects() { }

    /// <summary>An object was added, changed, moved or removed.</summary>
    public event Action? Changed;

    /// <inheritdoc/>
    public int Count => _tree.All.Count;

    /// <summary>All of them in the order of the tree: each one before what is in it.</summary>
    public IEnumerator<HomeObject> GetEnumerator()
    {
        var tree = _tree;
        return Below(tree, null).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The objects at the top.</summary>
    public IReadOnlyList<HomeObject> Roots => ChildrenOf(null);

    /// <summary>An object by its number, or null.</summary>
    public HomeObject? Get(int id) => _tree.All.GetValueOrDefault(id);

    /// <summary>
    /// An object by its name, in any case: "Kitchen", or with those above it when several have the name: "Cottage/Kitchen".
    /// </summary>
    public Result<HomeObject> Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var found = this.Where(o => EndsWith(PathOf(o), name)).ToList();
        // "Kitchen" at the top is meant, not the one in the cottage.
        if (found.Count > 1 && found.Where(o => Same(PathOf(o), name)).ToList() is [var exact]) return exact;
        return found.Count switch
        {
            1 => found[0],
            0 => Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, $"There is no object \"{name}\"."),
            _ => Error.Conflict(DeviceProtocolsErrors.Ambiguous, $"Several objects are called \"{name}\": {string.Join(", ", found.Select(PathOf))}."),
        };
    }

    /// <summary>The object that an object is in, or null at the top.</summary>
    public HomeObject? ParentOf(HomeObject item) => item?.ParentId is { } id ? Get(id) : null;

    /// <summary>What is directly in an object.</summary>
    /// <param name="item">The object, or null for the top.</param>
    public IReadOnlyList<HomeObject> ChildrenOf(HomeObject? item) => [.. ChildrenOf(_tree, item?.Id)];

    /// <summary>An object and everything in it, at any depth.</summary>
    public IReadOnlyList<HomeObject> Within(HomeObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return [item, .. Below(_tree, item.Id)];
    }

    /// <summary>Its name with those above it, e.g. "House/First floor/Kitchen".</summary>
    public string PathOf(HomeObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var path = item.Name;
        for (var o = ParentOf(item); o is not null; o = ParentOf(o)) path = $"{o.Name}/{path}";
        return path;
    }

    // ── Changing ────────────────────────────────────────────────────────────

    /// <summary>Adds an object.</summary>
    /// <param name="name">Its name. Objects with the same parent have different ones, and "/" is not allowed.</param>
    /// <param name="parent">The object it is in, or null for the top.</param>
    /// <param name="cancellationToken">Cancels waiting for another change.</param>
    public Task<Result<HomeObject>> AddAsync(string name, HomeObject? parent = null, CancellationToken cancellationToken = default) => ChangeAsync(tree =>
    {
        var added = new HomeObject(tree.Next, name?.Trim() ?? "") { ParentId = parent?.Id, Order = ChildrenOf(tree, parent?.Id).Select(o => o.Order + 1).DefaultIfEmpty(0).Max() };
        return Check(tree, added) is { } wrong ? wrong : Done(tree with { All = With(tree.All, added), Next = tree.Next + 1 }, added);
    }, cancellationToken);

    /// <summary>
    /// Saves a changed object: another name, icon or colour, or another <see cref="HomeObject.ParentId"/>, which moves it with everything in it.
    /// </summary>
    /// <param name="item">The object, changed with <c>with</c>.</param>
    /// <param name="cancellationToken">Cancels waiting for another change.</param>
    public Task<Result<HomeObject>> SaveAsync(HomeObject item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ChangeAsync(tree =>
        {
            if (!tree.All.ContainsKey(item.Id)) return Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, $"There is no object {item.Id}. Add new ones with AddAsync.");
            var changed = item with { Name = item.Name?.Trim() ?? "" };
            return Check(tree, changed) is { } wrong ? wrong : Done(tree with { All = With(tree.All, changed) }, changed);
        }, cancellationToken);
    }

    /// <summary>
    /// Removes an object. What is in it, objects and devices, goes to the object above it, or to the top.
    /// </summary>
    /// <param name="item">The object.</param>
    /// <param name="cancellationToken">Cancels waiting for another change.</param>
    public async Task<Result> RemoveAsync(HomeObject item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var r = await ChangeAsync(tree =>
        {
            if (!tree.All.TryGetValue(item.Id, out var known)) return Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, $"There is no object {item.Id}.");
            var all = tree.All.Values.Where(o => o.Id != known.Id).ToDictionary(o => o.Id);
            foreach (var child in ChildrenOf(tree, known.Id))
            {
                // Two may have the same name now.
                var name = child.Name;
                for (var i = 2; all.Values.Any(o => o.Id != child.Id && o.ParentId == known.ParentId && Same(o.Name, name)); i++) name = $"{child.Name} {i}";
                all[child.Id] = child with { ParentId = known.ParentId, Name = name };
            }
            return Done(new Tree(all, new Dictionary<int, int?>(tree.Moved) { [known.Id] = known.ParentId }, tree.Next), known);
        }, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>The object a device was put in; when that was removed, the one that took over its content, or null.</summary>
    public HomeObject? Resolve(int? id)
    {
        var tree = _tree;
        while (id is { } i)
        {
            if (tree.All.TryGetValue(i, out var o)) return o;
            if (!tree.Moved.TryGetValue(i, out id)) return null;
        }
        return null;
    }

    private static Result<(Tree, HomeObject)> Done(Tree tree, HomeObject item) => (tree, item);

    private static Error? Check(Tree tree, HomeObject o)
    {
        static Error Invalid(string what) => Error.Validation(DeviceProtocolsErrors.Invalid, what);
        if (!IsName(o.Name)) return Invalid($"A name has 1 to {MaxNameLength} characters, on one line and without \"/\".");
        if (o.ParentId is { } parent)
        {
            if (!tree.All.ContainsKey(parent)) return Error.NotFound(DeviceProtocolsErrors.ObjectNotFound, $"There is no object {parent} to put it in.");
            // A file that someone edited can have a circle further up, which this object is not part of: that ends here too.
            var steps = 0;
            for (int? above = parent; above is { } a; above = tree.All.GetValueOrDefault(a)?.ParentId)
                if (a == o.Id || ++steps > tree.All.Count) return Invalid($"\"{o.Name}\" cannot be in itself, or in something that is in it.");
        }
        return ChildrenOf(tree, o.ParentId).Any(other => other.Id != o.Id && Same(other.Name, o.Name)) ? Error.Conflict(DeviceProtocolsErrors.NameTaken, $"There is a \"{o.Name}\" there already.") : null;
    }

    private async Task<Result<HomeObject>> ChangeAsync(Func<Tree, Result<(Tree Tree, HomeObject Item)>> change, CancellationToken ct)
    {
        await _saving.WaitAsync(ct).ConfigureAwait(false);
        HomeObject item;
        try
        {
            var r = change(_tree);
            if (r.IsFailure) return r.Error!;
            if (_path is { } path)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                await File.WriteAllTextAsync(path + ".tmp", Write(r.Value.Tree), ct).ConfigureAwait(false);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            (_tree, item) = r.Value; // only what is saved counts
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.NotSaved, $"The objects could not be saved: {ex.Message}");
        }
        finally
        {
            _saving.Release();
        }
        Changed?.Invoke();
        return item;
    }

    private static Dictionary<int, HomeObject> With(IReadOnlyDictionary<int, HomeObject> all, HomeObject o) => new(all) { [o.Id] = o };

    private static IEnumerable<HomeObject> ChildrenOf(Tree tree, int? parent) =>
        tree.All.Values.Where(o => o.ParentId == parent).OrderBy(o => o.Order).ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(o => o.Id);

    private static IEnumerable<HomeObject> Below(Tree tree, int? parent)
    {
        foreach (var o in ChildrenOf(tree, parent))
        {
            yield return o;
            foreach (var inside in Below(tree, o.Id)) yield return inside;
        }
    }

    /// <summary>Whether a text can be the name of an object or a device: 1 to 100 characters, on one line and without "/".</summary>
    public static bool IsName(string text) => text is { Length: > 0 and <= MaxNameLength } && !text.Contains('/') && !text.Any(char.IsControl);

    private static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a path is <paramref name="name"/>, or ends with it: "House/Kitchen/Lamp" for "kitchen/lamp".</summary>
    public static bool EndsWith(string path, string name)
    {
        name = name.Trim().Trim('/');
        return path.EndsWith(name, StringComparison.OrdinalIgnoreCase) && (path.Length == name.Length || path[^(name.Length + 1)] == '/');
    }

    // ── The file ────────────────────────────────────────────────────────────

    /// <summary>Reads the file, and keeps changes in it from now on.</summary>
    /// <returns>An error when the file is there but not valid: it is kept as <c>objects.json.bad</c>, and the tree starts empty.</returns>
    public Result Load(string path) => LoadCore(path);

    /// <summary>
    /// Whether the file was there but not valid at the last <see cref="Load"/>. The devices then keep the numbers of their objects, so
    /// that they are in their places again once the file is repaired.
    /// </summary>
    public bool FileWasInvalid { get; private set; }

    private Result LoadCore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _tree = Empty(1);
        FileWasInvalid = false;
        if (!File.Exists(path)) return Result.Success();
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var all = new Dictionary<int, HomeObject>();
            foreach (var node in root["objects"]!.AsArray())
            {
                var o = node!.AsObject();
                var item = new HomeObject((int)o["id"]!, ((string)o["name"]!).Trim())
                {
                    ParentId = (int?)o["parent"], Order = (int?)o["order"] ?? 0, Icon = (string?)o["icon"], Color = (string?)o["color"], TextColor = (string?)o["textColor"],
                    Image = (string?)o["image"], IsVisible = (bool?)o["visible"] ?? true, OnDashboard = (bool?)o["onDashboard"] ?? true, InSummary = (bool?)o["inSummary"] ?? true,
                };
                if (!all.TryAdd(item.Id, item)) throw new FormatException($"the number {item.Id} is there twice");
            }
            var moved = (root["removed"] as JsonObject ?? []).ToDictionary(m => int.Parse(m.Key, CultureInfo.InvariantCulture), m => (int?)m.Value);
            var tree = new Tree(all, moved, Math.Max((int?)root["next"] ?? 1, all.Keys.Concat(moved.Keys).DefaultIfEmpty(0).Max() + 1));
            // People may edit it, so it is checked like any other change.
            foreach (var o in all.Values)
                if (Check(tree, o) is { } wrong) throw new FormatException(wrong.Message);
            _tree = tree;
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException or NullReferenceException or OverflowException or ArgumentException)
        {
            FileWasInvalid = true;
            // New numbers far from the old ones: devices still have those, and must not end up somewhere else.
            _tree = Empty((int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1_700_000_000));
            try { File.Copy(path, path + ".bad", overwrite: true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
            return Error.Validation(DeviceProtocolsErrors.FileInvalid, $"{path} is not valid ({ex.Message}); it is kept as {FileName}.bad.");
        }
    }

    private static string Write(Tree tree)
    {
        var objects = new JsonArray();
        foreach (var o in Below(tree, null))
        {
            var j = new JsonObject { ["id"] = o.Id, ["name"] = o.Name };
            if (o.ParentId is { } p) j["parent"] = p;
            if (o.Order != 0) j["order"] = o.Order;
            if (o.Icon is not null) j["icon"] = o.Icon;
            if (o.Color is not null) j["color"] = o.Color;
            if (o.TextColor is not null) j["textColor"] = o.TextColor;
            if (o.Image is not null) j["image"] = o.Image;
            if (!o.IsVisible) j["visible"] = false;
            if (!o.OnDashboard) j["onDashboard"] = false;
            if (!o.InSummary) j["inSummary"] = false;
            objects.Add((JsonNode)j);
        }
        var root = new JsonObject { ["next"] = tree.Next, ["objects"] = objects };
        if (tree.Moved.Count > 0) root["removed"] = new JsonObject(tree.Moved.Select(m => KeyValuePair.Create(m.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)m.Value)));
        return root.ToJsonString(Readable);
    }
}
