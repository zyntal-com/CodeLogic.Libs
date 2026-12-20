using System.Net;
using CL.Storage.Abstractions;
using CL.Storage.Errors;
using CL.Storage.Models;
using CL.Storage.PublicUrls;
using CodeLogic.Core.Results;

namespace CL.Storage.Registry;

internal sealed partial class StorageServiceProxy : IStoragePublicUrlService
{
    /// <summary>
    /// The connection's current compiled settings. Each call takes the latest snapshot, so a live config change (new
    /// keys, a new base URL) applies to the next URL without a new proxy.
    /// </summary>
    internal StoragePublicUrlPolicy? CurrentPublicUrlPolicy => _library.FindPublicUrlPolicy(_connectionId);

    private const string NotConfiguredMessage = "This storage connection has no public URLs: set PublicUrl.BaseUrl in its settings.";

    public Result<StoragePublicUrl> GetPublicUrl(string path, StoragePublicUrlOptions? options = null) =>
        CurrentPublicUrlPolicy is { } policy
            ? policy.GetPublicUrl(path, options)
            : Read(backend => backend is IStoragePublicUrlService own
                ? own.GetPublicUrl(path, options)
                : Result<StoragePublicUrl>.Failure(StorageErrors.Unsupported(NotConfiguredMessage)));

    public IReadOnlyList<Result<StoragePublicUrl>> GetPublicUrls(IReadOnlyList<string> paths, StoragePublicUrlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return CurrentPublicUrlPolicy is { } policy
            ? policy.GetPublicUrls(paths, options)
            : Read(backend => backend is IStoragePublicUrlService own
                ? own.GetPublicUrls(paths, options)
                : [.. paths.Select(_ => Result<StoragePublicUrl>.Failure(StorageErrors.Unsupported(NotConfiguredMessage)))]);
    }

    public Result<string> GetCanonicalUrl(string path) =>
        CurrentPublicUrlPolicy is { } policy
            ? policy.GetCanonicalUrl(path)
            : Read(backend => backend is IStoragePublicUrlService own
                ? own.GetCanonicalUrl(path)
                : Result<string>.Failure(StorageErrors.Unsupported(NotConfiguredMessage)));

    public StoragePublicUrlVerification Verify(string pathAndQuery, DateTimeOffset? now = null, IPAddress? clientAddress = null) =>
        CurrentPublicUrlPolicy is { } policy
            ? policy.Verify(pathAndQuery, now, clientAddress)
            : Read<StoragePublicUrlVerification>(backend => backend is IStoragePublicUrlService own
                ? own.Verify(pathAndQuery, now, clientAddress)
                : new StoragePublicUrlVerification.Malformed("this connection has no public URLs"));

    public Result<StoragePublicUrlInfo> GetPublicUrlInfo() =>
        CurrentPublicUrlPolicy is { } policy
            ? policy.GetPublicUrlInfo()
            : Read(backend => backend is IStoragePublicUrlService own
                ? own.GetPublicUrlInfo()
                : Result<StoragePublicUrlInfo>.Failure(StorageErrors.Unsupported(NotConfiguredMessage)));
}
