using System.Net;
using System.Text.Json;
using CL.Domotics.Protocols.ZWave.Library;
using CodeLogic.Core.Results;

namespace CL.Domotics.Devices;

/// <summary>Asks nuget.org for the versions of this package.</summary>
internal static class NewDevicesCheck
{
    private const string Package = "CodeLogic.Domotics.Devices";
    private static readonly Uri Versions = new($"https://api.nuget.org/v3-flatcontainer/{Package.ToLowerInvariant()}/index.json");

    public static async Task<Result<NewDevices?>> RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Only the name of the package is sent.
            using var http = new HttpClient();
            using var response = await http.GetAsync(Versions, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return Result<NewDevices?>.Success(null);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return Result<NewDevices?>.Success(Newer(CL.Internal.InternalLibraryVersion.Current, json.RootElement.GetProperty("versions").EnumerateArray().Select(v => v.GetString()!)));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or OperationCanceledException or InvalidOperationException)
        {
            return Error.Unavailable("zwave.new_devices_check_failed", ex.Message);
        }
    }

    /// <summary>The newest version when it is newer than <paramref name="current"/>. Previews only count for those who use one.</summary>
    internal static NewDevices? Newer(string current, IEnumerable<string> versions)
    {
        var mine = Parse(current);
        var latest = versions.Select(v => (Text: v, Version: Parse(v))).Where(v => !v.Version.IsPreview || mine.IsPreview).DefaultIfEmpty().MaxBy(v => v.Version);
        return latest.Text is not null && latest.Version.CompareTo(mine) > 0 ? new NewDevices(Package, current.Split('+')[0], latest.Text) : null;
    }

    // "5.0.140" is newer than "5.0.140-preview".
    private static (Version Number, bool IsStable, bool IsPreview) Parse(string text)
    {
        var parts = text.Split('+')[0].Split('-', 2);
        return (Version.TryParse(parts[0], out var v) ? v : new Version(0, 0), parts.Length == 1, parts.Length > 1);
    }
}
