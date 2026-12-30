using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols.Home;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

// names-<network ID>.json: what the user called the devices, and where they are. People may edit it.
internal sealed class DeviceNamesFile(string directory, ILogger log)
{
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly SemaphoreSlim _lock = new(1, 1);

    private string PathOf(string networkId) => Path.Combine(directory, $"names-{networkId}.json");

    /// <summary>Changes the names of one device and saves all. Nothing is changed when that fails.</summary>
    public async Task<Result> ChangeAsync(string networkId, IReadOnlyList<DeviceLink> all, DeviceLink? link, Func<DeviceNames, DeviceNames> change, HomeObjects objects, CancellationToken ct)
    {
        try { await _lock.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled."); }
        try
        {
            var changed = link is null ? null : change(link.Names);
            var root = new JsonObject();
            foreach (var l in all)
            {
                var n = ReferenceEquals(l, link) ? changed! : l.Names;
                var o = new JsonObject();
                if (n.Name is { } name) o["name"] = name;
                // After an objects file that was not valid nothing resolves: the numbers stay, for when the file is repaired.
                if ((objects.Resolve(n.ObjectId)?.Id ?? (objects.FileWasInvalid ? n.ObjectId : null)) is { } place) o["object"] = place;
                if (n.Endpoints.Count > 0) o["endpoints"] = new JsonObject(n.Endpoints.OrderBy(e => e.Key).Select(e => KeyValuePair.Create(e.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)e.Value)));
                if (o.Count > 0) root[l.Address] = o;
            }
            Directory.CreateDirectory(directory);
            var path = PathOf(networkId);
            await File.WriteAllTextAsync(path + ".tmp", root.ToJsonString(Readable), CancellationToken.None).ConfigureAwait(false);
            File.Move(path + ".tmp", path, overwrite: true);
            link?.Names = changed!;
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error($"The names could not be saved in {directory}", ex);
            return Error.Unavailable(DeviceProtocolsErrors.NotSaved, $"The names could not be saved: {ex.Message}");
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Load(string networkId, IEnumerable<DeviceLink> links)
    {
        var path = PathOf(networkId);
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return;
            foreach (var link in links)
            {
                if (root[link.Address] is not JsonObject o) continue;
                link.Names = new DeviceNames
                {
                    Name = (string?)o["name"] is { } n && !string.IsNullOrWhiteSpace(n) ? n.Trim() : null,
                    ObjectId = (int?)o["object"],
                    Endpoints = (o["endpoints"] as JsonObject ?? []).Where(e => byte.TryParse(e.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _) && e.Value is not null)
                        .ToDictionary(e => byte.Parse(e.Key, CultureInfo.InvariantCulture), e => (string)e.Value!),
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            // Kept, so that the next change does not overwrite what may only have a comma too many.
            log.Error($"The names in {path} could not be read; the file is kept as {Path.GetFileName(path)}.bad", ex);
            try { File.Copy(path, path + ".bad", overwrite: true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { log.Error(copy.Message, copy); }
        }
    }
}
