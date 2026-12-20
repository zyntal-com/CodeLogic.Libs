using System.Net;
using CL.Storage.Models;
using CodeLogic.Core.Results;

namespace CL.Storage.Abstractions;

/// <summary>
/// Public object URLs of one connection: built from its <c>PublicUrl</c> settings, signed with a short-lived token where
/// the settings say so, and checked again by <see cref="Verify"/>. Everything is computed locally: no call reaches the
/// server, and the methods are synchronous and cheap.
/// </summary>
/// <remarks>
/// Unlike <see cref="IStorageSignedUrlService"/>, which asks the provider for a presigned URL against its own endpoint,
/// these URLs point at the configured public base URL (a CDN or a custom domain) and are checked there, at the edge,
/// or by a host that serves the files itself.
/// </remarks>
public interface IStoragePublicUrlService
{
    /// <summary>
    /// Returns the public URL of an object: signed when the path is covered by the signing settings, unsigned otherwise.
    /// Every URL signed within one signing window is identical.
    /// </summary>
    /// <param name="path">Connection-relative object path. Empty segments, <c>.</c>, <c>..</c> and backslashes are refused.</param>
    /// <param name="options">Signed extras (download name, folder scope, client address); the Hmac scheme only.</param>
    /// <returns>The URL, <c>storage.invalid_path</c>, or <c>storage.unsupported</c> when the connection has no public URLs.</returns>
    Result<StoragePublicUrl> GetPublicUrl(string path, StoragePublicUrlOptions? options = null);

    /// <summary>
    /// Returns the public URLs of many objects at once, with one clock reading and one settings snapshot, in the order
    /// of <paramref name="paths"/>. A path that is refused fails on its own.
    /// </summary>
    /// <param name="paths">Connection-relative object paths.</param>
    /// <param name="options">Signed extras applied to every URL.</param>
    /// <returns>One result per path.</returns>
    IReadOnlyList<Result<StoragePublicUrl>> GetPublicUrls(IReadOnlyList<string> paths, StoragePublicUrlOptions? options = null);

    /// <summary>
    /// Returns the URL of an object without any token, for CDN cache purges and logs. It is refused by the edge where
    /// the path is signed.
    /// </summary>
    /// <param name="path">Connection-relative object path.</param>
    /// <returns>The absolute URL, or the same errors as <see cref="GetPublicUrl"/>.</returns>
    Result<string> GetCanonicalUrl(string path);

    /// <summary>
    /// Checks a request: maps its URL path to a connection path, decides whether the path is signed, and checks the
    /// token (MAC compared in constant time, then expiry with the configured clock skew).
    /// </summary>
    /// <param name="pathAndQuery">
    /// The request target exactly as the client sent it, such as <c>/uploads/m/a.webp?verify=…</c>. In ASP.NET Core
    /// that is <c>IHttpRequestFeature.RawTarget</c>; <c>Request.Path</c> is already decoded and fails for names with
    /// <c>%</c>.
    /// </param>
    /// <param name="now">The time to check against; the connection's <see cref="TimeProvider"/> when omitted.</param>
    /// <param name="clientAddress">The client's address, needed only for tokens bound to one.</param>
    /// <returns>The outcome; serve only when <see cref="StoragePublicUrlVerification.IsAllowed"/>.</returns>
    StoragePublicUrlVerification Verify(string pathAndQuery, DateTimeOffset? now = null, IPAddress? clientAddress = null);

    /// <summary>Describes the connection's public URL settings without any secret.</summary>
    /// <returns>The settings, or <c>storage.unsupported</c> when the connection has no public URLs.</returns>
    Result<StoragePublicUrlInfo> GetPublicUrlInfo();
}
