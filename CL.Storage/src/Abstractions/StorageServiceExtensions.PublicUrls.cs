using System.Net;
using CL.Storage.Errors;
using CL.Storage.Models;
using CodeLogic.Core.Results;

namespace CL.Storage.Abstractions;

public static partial class StorageServiceExtensions
{
    private const string NoPublicUrls = "This storage connection does not support public URLs.";

    /// <summary>Returns an object's public URL, signed where the connection's settings say so.</summary>
    /// <param name="storage">Storage connection.</param>
    /// <param name="path">Connection-relative object path.</param>
    /// <param name="options">Signed extras (Hmac scheme only).</param>
    /// <returns>The URL, or <c>storage.unsupported</c> / <c>storage.invalid_path</c>.</returns>
    /// <seealso cref="IStoragePublicUrlService.GetPublicUrl"/>
    public static Result<StoragePublicUrl> GetPublicUrl(this IStorageService storage, string path, StoragePublicUrlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return storage is IStoragePublicUrlService urls
            ? urls.GetPublicUrl(path, options)
            : Result<StoragePublicUrl>.Failure(StorageErrors.Unsupported(NoPublicUrls));
    }

    /// <summary>Returns the public URLs of many objects with one clock reading, in order.</summary>
    /// <param name="storage">Storage connection.</param>
    /// <param name="paths">Connection-relative object paths.</param>
    /// <param name="options">Signed extras applied to every URL.</param>
    /// <returns>One result per path.</returns>
    /// <seealso cref="IStoragePublicUrlService.GetPublicUrls"/>
    public static IReadOnlyList<Result<StoragePublicUrl>> GetPublicUrls(this IStorageService storage, IReadOnlyList<string> paths, StoragePublicUrlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(paths);
        return storage is IStoragePublicUrlService urls
            ? urls.GetPublicUrls(paths, options)
            : [.. paths.Select(_ => Result<StoragePublicUrl>.Failure(StorageErrors.Unsupported(NoPublicUrls)))];
    }

    /// <summary>Returns an object's URL without a token, for CDN purges and logs.</summary>
    /// <param name="storage">Storage connection.</param>
    /// <param name="path">Connection-relative object path.</param>
    /// <returns>The URL, or <c>storage.unsupported</c> / <c>storage.invalid_path</c>.</returns>
    public static Result<string> GetCanonicalUrl(this IStorageService storage, string path)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return storage is IStoragePublicUrlService urls
            ? urls.GetCanonicalUrl(path)
            : Result<string>.Failure(StorageErrors.Unsupported(NoPublicUrls));
    }

    /// <summary>Checks a request for one of the connection's public URLs.</summary>
    /// <param name="storage">Storage connection.</param>
    /// <param name="pathAndQuery">The raw request target, as the client sent it.</param>
    /// <param name="now">The time to check against; the connection's clock when omitted.</param>
    /// <param name="clientAddress">The client's address, for tokens bound to one.</param>
    /// <returns>The outcome; serve only when <see cref="StoragePublicUrlVerification.IsAllowed"/>.</returns>
    /// <seealso cref="IStoragePublicUrlService.Verify"/>
    public static StoragePublicUrlVerification VerifyPublicUrl(this IStorageService storage, string pathAndQuery, DateTimeOffset? now = null, IPAddress? clientAddress = null)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return storage is IStoragePublicUrlService urls
            ? urls.Verify(pathAndQuery, now, clientAddress)
            : new StoragePublicUrlVerification.Malformed("this connection has no public URLs");
    }
}
