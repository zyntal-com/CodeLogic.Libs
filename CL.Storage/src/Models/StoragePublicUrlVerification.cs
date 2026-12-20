using System.Text;

namespace CL.Storage.Models;

/// <summary>
/// The outcome of checking a request for a public URL. A C# 15 <c>closed</c> record, so a <c>switch</c> over it is
/// exhaustive. Serve the object only for <see cref="Valid"/> and <see cref="NotRequired"/> (<see cref="IsAllowed"/>),
/// and serve the <c>Path</c> they carry: it is the object the token was checked for.
/// </summary>
/// <remarks>Every value is safe to log: none contains a secret or a MAC.</remarks>
public closed record StoragePublicUrlVerification
{
    /// <summary>Gets whether the request may be served: <see cref="Valid"/> or <see cref="NotRequired"/>.</summary>
    public bool IsAllowed => this is Valid or NotRequired;

    /// <summary>The token is genuine and current.</summary>
    /// <param name="KeyId">The key that signed it.</param>
    /// <param name="ExpiresAt">When it stops being accepted.</param>
    /// <param name="Path">The connection-relative object path requested.</param>
    public sealed record Valid(string KeyId, DateTimeOffset ExpiresAt, string Path) : StoragePublicUrlVerification
    {
        /// <summary>Gets the signed download name, when the token carries one.</summary>
        public string? DownloadName { get; init; }

        /// <summary>Gets the signed presentation, when the token carries one.</summary>
        public StorageContentDisposition? Disposition { get; init; }

        /// <summary>Gets the connection-relative folder the token covers, for a folder token.</summary>
        public string? ScopePath { get; init; }

        /// <summary>
        /// Builds the <c>Content-Disposition</c> header value for the signed download name and presentation, such as
        /// <c>attachment; filename="report.pdf"; filename*=UTF-8''report.pdf</c>.
        /// </summary>
        /// <returns>The header value, or null when the token carries neither.</returns>
        public string? GetContentDisposition()
        {
            if (DownloadName is null && Disposition is null) return null;
            var kind = (Disposition ?? StorageContentDisposition.Attachment) switch
            {
                StorageContentDisposition.Inline => "inline",
                StorageContentDisposition.Attachment => "attachment",
                _ => "attachment"
            };
            if (DownloadName is null) return kind;
            var fallback = new StringBuilder(DownloadName.Length);
            foreach (var character in DownloadName)
                fallback.Append(character is >= ' ' and <= '~' and not '"' and not '\\' ? character : '_');
            return $"{kind}; filename=\"{fallback}\"; filename*=UTF-8''{PublicUrls.StorageUrlEncoding.Encode(DownloadName)}";
        }
    }

    /// <summary>The path is not signed (no scheme, outside the signed prefixes, or exempt).</summary>
    /// <param name="Path">The connection-relative object path requested.</param>
    public sealed record NotRequired(string Path) : StoragePublicUrlVerification;

    /// <summary>The path is signed but the request has no token.</summary>
    /// <param name="Path">The connection-relative object path requested.</param>
    public sealed record Missing(string Path) : StoragePublicUrlVerification;

    /// <summary>The request or its token cannot be read, or the path is outside the connection's public URLs.</summary>
    /// <param name="Reason">What is wrong, for logs.</param>
    public sealed record Malformed(string Reason) : StoragePublicUrlVerification;

    /// <summary>The token is genuine but expired.</summary>
    /// <param name="ExpiresAt">When it stopped being accepted.</param>
    public sealed record Expired(DateTimeOffset ExpiresAt) : StoragePublicUrlVerification;

    /// <summary>The token is genuine but issued later than this host's clock allows (beyond the clock skew).</summary>
    /// <param name="ValidFrom">When it becomes acceptable.</param>
    public sealed record NotYetValid(DateTimeOffset ValidFrom) : StoragePublicUrlVerification;

    /// <summary>The token's MAC does not match: the path, the query or the token was changed, or no key signed it.</summary>
    public sealed record BadSignature : StoragePublicUrlVerification;

    /// <summary>The token names a key that is not configured (it was retired, or the token is forged).</summary>
    /// <param name="KeyId">The key ID in the token.</param>
    public sealed record UnknownKey(string KeyId) : StoragePublicUrlVerification;
}
