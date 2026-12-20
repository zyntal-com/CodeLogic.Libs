using CL.Storage.Configuration;
using CL.Storage.Models;
using CL.Storage.PublicUrls;
using Xunit;

namespace Storage.Integration.Tests;

/// <summary>
/// Against a live S3 server: Cache-Control and Content-Disposition are stored, reported and kept by copies, and the
/// server itself accepts S3Query public URLs (and refuses them altered).
/// </summary>
public sealed class S3HeadersAndLinksLiveTests
{
    [S3Fact]
    public async Task Cache_control_and_disposition_are_stored_reported_and_copied()
    {
        await using var storage = await CloudEmulators.CreateAsync(CloudEmulators.S3());
        var path = $"headers-{Guid.NewGuid():N}/a.txt";
        var uploaded = await storage.UploadBytesAsync(path, "hello"u8.ToArray(), new StorageUploadOptions
        {
            ContentType = "text/plain",
            CacheControl = "private, max-age=7200",
            ContentDisposition = "attachment; filename=\"a.txt\""
        });
        Assert.True(uploaded.IsSuccess, uploaded.Error?.ToString());

        var info = (await storage.GetInfoAsync(path)).Value!;
        AssertDirectives("private, max-age=7200", info.CacheControl);
        Assert.Equal("attachment; filename=\"a.txt\"", info.ContentDisposition);

        var copy = path.Replace("a.txt", "b.txt", StringComparison.Ordinal);
        Assert.True((await storage.CopyAsync(path, copy, new StorageTransferOptions())).IsSuccess);
        AssertDirectives("private, max-age=7200", (await storage.GetInfoAsync(copy)).Value!.CacheControl);
    }

    [Fact]
    public void A_header_value_with_a_line_break_is_refused() =>
        Assert.True(new StorageUploadOptions { CacheControl = "private\r\nX-Evil: 1" }.Validate().IsFailure);

    [S3Fact]
    public async Task The_server_checks_S3Query_links_itself()
    {
        var s3 = CloudEmulators.S3();
        await using var storage = await CloudEmulators.CreateAsync(s3);
        var path = $"links-{Guid.NewGuid():N}/a.txt";
        Assert.True((await storage.UploadBytesAsync(path, "linked"u8.ToArray(), new StorageUploadOptions { ContentType = "text/plain" })).IsSuccess);

        var policy = StoragePublicUrlPolicy.Create(new StoragePublicUrlConfig
        {
            BaseUrl = s3.ServiceUrl!.TrimEnd('/') + "/" + s3.Bucket,
            RequireHttps = false,
            Signing = new StorageUrlSigningConfig
            {
                Scheme = StorageUrlSigningScheme.S3Query,
                Keys = [new StorageUrlSigningKeyConfig { KeyId = s3.AccessKey!, Secret = s3.SecretKey! }],
                Region = s3.Region!,
                ParameterName = "session"
            }
        }, s3.Prefix ?? "").Value!;
        var url = policy.GetPublicUrl(path, new StoragePublicUrlOptions { Binding = "session-a" }).Value!.Url;
        using var http = new HttpClient();
        using var ok = await http.GetAsync(url);
        Assert.Equal(System.Net.HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("linked", await ok.Content.ReadAsStringAsync());
        using var swapped = await http.GetAsync(url.Replace("session-a", "session-b", StringComparison.Ordinal));
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, swapped.StatusCode);
        using var bare = await http.GetAsync(url[..url.IndexOf('?')]);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, bare.StatusCode);
    }

    /// <summary>The same Cache-Control directives, in any order (servers may reorder them).</summary>
    private static void AssertDirectives(string expected, string? actual)
    {
        static string[] Split(string? value) =>
            [.. (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal)];
        Assert.Equal(Split(expected), Split(actual));
    }
}
