using System.Net;
using CL.Storage.Configuration;

namespace CL.Storage.Models;

/// <summary>How a browser should present a downloaded object.</summary>
public enum StorageContentDisposition
{
    /// <summary>Shown in the browser when it can (<c>Content-Disposition: inline</c>).</summary>
    Inline = 0,
    /// <summary>Saved as a file (<c>Content-Disposition: attachment</c>).</summary>
    Attachment = 1
}

/// <summary>A public URL for one object.</summary>
/// <param name="Url">The absolute URL, percent-encoded, with its token when it is signed.</param>
/// <param name="Path">The connection-relative object path the URL points at.</param>
/// <param name="IsSigned">Whether the URL carries a token.</param>
/// <param name="KeyId">The ID of the key that signed it.</param>
/// <param name="ExpiresAt">When the token stops being accepted.</param>
public sealed record StoragePublicUrl(
    string Url,
    string Path,
    bool IsSigned,
    string? KeyId,
    DateTimeOffset? ExpiresAt)
{
    /// <summary>Returns <see cref="Url"/> as a <see cref="Uri"/>.</summary>
    /// <returns>The absolute URI.</returns>
    public Uri ToUri() => new(Url, UriKind.Absolute);
}

/// <summary>
/// Extras for one signed public URL. The <see cref="StorageUrlSigningScheme.Hmac"/> scheme carries
/// <see cref="DownloadName"/>, <see cref="Disposition"/>, <see cref="ScopePath"/> and <see cref="ClientAddress"/>;
/// the <see cref="StorageUrlSigningScheme.S3Query"/> scheme carries <see cref="Binding"/>.
/// </summary>
public sealed record StoragePublicUrlOptions
{
    /// <summary>
    /// Gets the file name a browser should save the object as. It is signed and sent as <c>dl=</c>; the verifier
    /// hands it back so the host (or Worker) sets <c>Content-Disposition</c>.
    /// </summary>
    public string? DownloadName { get; init; }

    /// <summary>
    /// Gets how the browser should present the object; with only <see cref="DownloadName"/> set it is
    /// <see cref="StorageContentDisposition.Attachment"/>.
    /// </summary>
    public StorageContentDisposition? Disposition { get; init; }

    /// <summary>
    /// Gets a connection-relative folder the token covers instead of the one object: the same token is then accepted
    /// for every object below the folder (for example the segments of one video). The URL still points at the path given.
    /// </summary>
    public string? ScopePath { get; init; }

    /// <summary>
    /// Gets the client address the token is bound to; the verifier must be given the same address. Off by default:
    /// a phone moving between networks, or IPv6 privacy addresses, change it while the page is open.
    /// </summary>
    public IPAddress? ClientAddress { get; init; }

    /// <summary>
    /// Gets an opaque value signed into the URL, such as a hash of the visitor's session: URLs with different values
    /// differ, and the value cannot be changed or removed without breaking the signature. It is not a secret (the URL
    /// shows it) and the server does not compare it with anything. 1 to 128 ASCII letters, digits, <c>-</c>,
    /// <c>.</c>, <c>_</c> or <c>~</c>. Only the <see cref="StorageUrlSigningScheme.S3Query"/> scheme carries it.
    /// </summary>
    public string? Binding { get; init; }

    internal bool HasExtras => DownloadName is not null || Disposition is not null || ScopePath is not null || ClientAddress is not null;

    internal bool HasBinding => Binding is not null;
}

/// <summary>A connection's public URL settings, without any secret.</summary>
/// <param name="RootUrl">The URL of the connection's root: the base URL plus the mount prefix when one is added.</param>
/// <param name="Host">The host name of <see cref="RootUrl"/>.</param>
/// <param name="UrlPathPrefix">The percent-encoded URL path of the connection's root, such as <c>/uploads</c>; empty for the host root.</param>
/// <param name="Scheme">The signing scheme.</param>
/// <param name="KeyIds">The key IDs; the first one signs.</param>
/// <param name="Window">The signing window: every URL signed within one is identical.</param>
/// <param name="Lifetime">How long a token is accepted from the start of its window.</param>
/// <param name="ClockSkew">The clock difference tolerated when the library verifies.</param>
/// <param name="ParameterName">The token query parameter.</param>
/// <param name="SignedPrefixes">The connection-relative folders that are signed; empty when everything is.</param>
/// <param name="ExemptPrefixes">The connection-relative folders that stay unsigned.</param>
public sealed record StoragePublicUrlInfo(
    string RootUrl,
    string Host,
    string UrlPathPrefix,
    StorageUrlSigningScheme Scheme,
    IReadOnlyList<string> KeyIds,
    TimeSpan Window,
    TimeSpan Lifetime,
    TimeSpan ClockSkew,
    string ParameterName,
    IReadOnlyList<string> SignedPrefixes,
    IReadOnlyList<string> ExemptPrefixes)
{
    /// <summary>Describes the settings; key IDs only, never secrets.</summary>
    /// <returns>A one-line description.</returns>
    public override string ToString() =>
        $"StoragePublicUrlInfo {{ RootUrl = {RootUrl}, Scheme = {Scheme}, KeyIds = [{string.Join(", ", KeyIds)}], " +
        $"Window = {Window}, Lifetime = {Lifetime}, ClockSkew = {ClockSkew}, ParameterName = {ParameterName}, " +
        $"SignedPrefixes = [{string.Join(", ", SignedPrefixes)}], ExemptPrefixes = [{string.Join(", ", ExemptPrefixes)}] }}";
}
