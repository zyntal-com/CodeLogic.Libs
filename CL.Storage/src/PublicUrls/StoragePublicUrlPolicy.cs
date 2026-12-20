using System.Net;
using System.Net.Sockets;
using System.Text;
using CL.Storage.Abstractions;
using CL.Storage.Configuration;
using CL.Storage.Errors;
using CL.Storage.Models;
using CodeLogic.Core.Results;

namespace CL.Storage.PublicUrls;

/// <summary>
/// The compiled public URL settings of one connection: an immutable snapshot that builds, signs and verifies URLs.
/// A connection's <see cref="IStoragePublicUrlService"/> uses the snapshot of its current settings; create one
/// directly to sign or verify without a <see cref="StorageLibrary"/> (in a host that only serves files, or in tests).
/// </summary>
/// <remarks>Signing is a string build and one HMAC-SHA256: no I/O and no per-call key setup.</remarks>
public sealed class StoragePublicUrlPolicy : IStoragePublicUrlService
{
    private const int MaxRequestTargetLength = 16_384;
    private readonly TimeProvider _time;
    private readonly string _origin;
    private readonly string[] _rootSegments;
    private readonly string[] _rootEncodedSegments;
    private readonly string[] _signedPrefixes;
    private readonly string[] _exemptPrefixes;

    private StoragePublicUrlPolicy(
        StoragePublicUrlConfig config,
        StoragePublicUrlValidation.BaseUrlParts parts,
        string[] rootSegments,
        string[] rootEncodedSegments,
        TimeProvider time)
    {
        var signing = config.Signing ?? new StorageUrlSigningConfig();
        _time = time;
        _origin = parts.Origin;
        _rootSegments = rootSegments;
        _rootEncodedSegments = rootEncodedSegments;
        UrlPathPrefix = rootEncodedSegments.Length == 0 ? string.Empty : "/" + string.Join('/', rootEncodedSegments);
        Signer = StorageUrlSigner.For(signing.Scheme);
        Keys = Signer is null ? [] : [.. (signing.Keys ?? []).Select(key => new StorageUrlSigningKey(key.KeyId, key.Secret))];
        WindowSeconds = signing.WindowSeconds;
        LifetimeSeconds = signing.LifetimeSeconds;
        ClockSkewSeconds = signing.ClockSkewSeconds;
        ParameterName = signing.ParameterName;
        Region = signing.Region;
        Host = _origin[(_origin.IndexOf("://", StringComparison.Ordinal) + 3)..];
        _signedPrefixes = NormalizePrefixes(signing.SignedPrefixes);
        _exemptPrefixes = NormalizePrefixes(signing.ExemptPrefixes);
        Info = new StoragePublicUrlInfo(
            _origin + UrlPathPrefix,
            parts.Host,
            UrlPathPrefix,
            signing.Scheme,
            [.. Keys.Select(key => key.Id)],
            TimeSpan.FromSeconds(WindowSeconds),
            TimeSpan.FromSeconds(LifetimeSeconds),
            TimeSpan.FromSeconds(ClockSkewSeconds),
            ParameterName,
            _signedPrefixes,
            _exemptPrefixes);
    }

    /// <summary>Gets the settings without any secret.</summary>
    public StoragePublicUrlInfo Info { get; }

    internal StorageUrlSigner? Signer { get; }
    internal StorageUrlSigningKey[] Keys { get; }
    internal long WindowSeconds { get; }

    /// <summary>The base URL's host and non-default port (the S3 <c>Host</c> header).</summary>
    internal string Host { get; }

    /// <summary>The S3 signing region.</summary>
    internal string Region { get; }
    internal long LifetimeSeconds { get; }
    internal long ClockSkewSeconds { get; }
    internal string ParameterName { get; }
    /// <summary>The percent-encoded URL path of the connection root: empty or <c>/a/b</c>.</summary>
    internal string UrlPathPrefix { get; }

    /// <summary>
    /// Compiles public URL settings. <paramref name="mountPrefix"/> is treated like an object store's key prefix:
    /// <see cref="StoragePublicUrlPrefixMode.Auto"/> adds it unless the base URL already ends with it.
    /// </summary>
    /// <param name="config">The settings; they are copied, so later changes to the object do not affect the policy.</param>
    /// <param name="mountPrefix">The connection's key prefix, such as <c>uploads</c>.</param>
    /// <param name="timeProvider">The clock; the system clock when omitted.</param>
    /// <returns>The policy, <c>storage.invalid_content</c> with every validation error, or <c>storage.unsupported</c> without a base URL.</returns>
    public static Result<StoragePublicUrlPolicy> Create(
        StoragePublicUrlConfig config,
        string mountPrefix = "",
        TimeProvider? timeProvider = null) =>
        Create(config, mountPrefix, appendByDefault: true, timeProvider);

    internal static Result<StoragePublicUrlPolicy> Create(
        StoragePublicUrlConfig config,
        string? mountRoot,
        bool appendByDefault,
        TimeProvider? timeProvider)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.IsEnabled)
            return Result<StoragePublicUrlPolicy>.Failure(StorageErrors.Unsupported("Public URLs are off: the connection has no PublicUrl.BaseUrl."));
        var errors = StoragePublicUrlValidation.Errors(config, "PublicUrl.").ToArray();
        if (errors.Length > 0)
            return Result<StoragePublicUrlPolicy>.Failure(StorageErrors.InvalidContent(
                $"The public URL settings are invalid: {string.Join("; ", errors)}"));
        if (!StoragePublicUrlValidation.TryParseBaseUrl(config.BaseUrl!, config.RequireHttps, out var parts, out _))
            return Result<StoragePublicUrlPolicy>.Failure(StorageErrors.InvalidContent("The public base URL is invalid."));

        var mount = StoragePath.Normalize(mountRoot ?? string.Empty);
        if (mount.IsFailure)
            return Result<StoragePublicUrlPolicy>.Failure(StorageErrors.InvalidContent("The connection's mount prefix is not a valid storage path."));
        string[] prefixSegments = mount.Value!.Length == 0 ? [] : mount.Value.Split('/');
        var append = config.AppendMountPrefix switch
        {
            StoragePublicUrlPrefixMode.Always => true,
            StoragePublicUrlPrefixMode.Never => false,
            StoragePublicUrlPrefixMode.Auto => appendByDefault && !EndsWith(parts!.Segments, prefixSegments),
            _ => false
        };
        string[] root = append ? [.. parts!.Segments, .. prefixSegments] : parts!.Segments;
        var encoded = new string[root.Length];
        for (var index = 0; index < root.Length; index++)
        {
            if (StorageUrlEncoding.Encode(root[index]) is not { } segment)
                return Result<StoragePublicUrlPolicy>.Failure(StorageErrors.InvalidContent("The public URL root contains an unpaired surrogate."));
            encoded[index] = segment;
        }
        return Result<StoragePublicUrlPolicy>.Success(
            new StoragePublicUrlPolicy(config, parts, root, encoded, timeProvider ?? TimeProvider.System));
    }

    private static bool EndsWith(string[] segments, string[] suffix)
    {
        if (suffix.Length > segments.Length) return false;
        for (var index = 0; index < suffix.Length; index++)
        {
            if (!string.Equals(segments[segments.Length - suffix.Length + index], suffix[index], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static string[] NormalizePrefixes(List<string>? prefixes) =>
        [.. (prefixes ?? []).Select(prefix => StorageUrlEncoding.TryValidatePath(prefix, isPrefix: true, out var normalized, out _)
            ? normalized
            : throw new InvalidOperationException("A public URL prefix passed validation but cannot be normalized."))
            .Distinct(StringComparer.Ordinal)];

    /// <inheritdoc />
    public Result<StoragePublicUrl> GetPublicUrl(string path, StoragePublicUrlOptions? options = null)
    {
        var prepared = Prepare(options);
        return prepared.IsFailure
            ? Result<StoragePublicUrl>.Failure(prepared.Error!)
            : Build(path, prepared.Value, _time.GetUtcNow().ToUnixTimeSeconds(), sign: true);
    }

    /// <inheritdoc />
    public IReadOnlyList<Result<StoragePublicUrl>> GetPublicUrls(IReadOnlyList<string> paths, StoragePublicUrlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var results = new Result<StoragePublicUrl>[paths.Count];
        var prepared = Prepare(options);
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        for (var index = 0; index < results.Length; index++)
        {
            results[index] = prepared.IsFailure
                ? Result<StoragePublicUrl>.Failure(prepared.Error!)
                : Build(paths[index], prepared.Value, now, sign: true);
        }
        return results;
    }

    /// <inheritdoc />
    public Result<string> GetCanonicalUrl(string path)
    {
        var built = Build(path, extras: null, now: 0, sign: false);
        return built.IsFailure ? Result<string>.Failure(built.Error!) : Result<string>.Success(built.Value!.Url);
    }

    /// <inheritdoc />
    public Result<StoragePublicUrlInfo> GetPublicUrlInfo() => Result<StoragePublicUrlInfo>.Success(Info);

    /// <summary>Validates per-URL extras once for a call or a batch.</summary>
    private Result<StoragePreparedUrlOptions?> Prepare(StoragePublicUrlOptions? options)
    {
        if (options is null || (!options.HasExtras && !options.HasBinding))
            return Result<StoragePreparedUrlOptions?>.Success(null);
        if (options.HasBinding)
        {
            if (Signer is not { SupportsBinding: true })
                return Result<StoragePreparedUrlOptions?>.Failure(StorageErrors.Unsupported(
                    $"A binding needs the S3Query signing scheme; this connection uses {Info.Scheme}."));
            if (!StoragePublicUrlValidation.IsValidBinding(options.Binding))
                return Result<StoragePreparedUrlOptions?>.Failure(StorageErrors.InvalidPath(
                    "Binding must be 1 to 128 ASCII letters, digits, '-', '.', '_' or '~'."));
            if (!options.HasExtras)
                return Result<StoragePreparedUrlOptions?>.Success(new StoragePreparedUrlOptions(null, null, null, null, options.Binding));
        }
        if (Signer is not { SupportsExtras: true })
            return Result<StoragePreparedUrlOptions?>.Failure(StorageErrors.Unsupported(
                $"Download names, folder scopes and client binding need the Hmac signing scheme; this connection uses {Info.Scheme}."));
        if (options.DownloadName is not null && !HmacV1UrlSigner.IsValidDownloadName(options.DownloadName))
            return Result<StoragePreparedUrlOptions?>.Failure(StorageErrors.InvalidPath(
                "DownloadName must be 1 to 255 characters without control characters, '/' or '\\'."));
        if (options.Disposition is { } disposition && !Enum.IsDefined(disposition))
            return Result<StoragePreparedUrlOptions?>.Failure(StorageErrors.InvalidPath("Disposition must be Inline or Attachment."));
        string? scope = null;
        if (options.ScopePath is not null)
        {
            if (!StorageUrlEncoding.TryValidatePath(options.ScopePath, isPrefix: true, out var normalized, out var reason))
                return Result<StoragePreparedUrlOptions?>.Failure(StorageErrors.InvalidPath($"ScopePath is invalid: {reason}."));
            scope = normalized;
        }
        return Result<StoragePreparedUrlOptions?>.Success(new StoragePreparedUrlOptions(
            options.DownloadName,
            options.Disposition,
            scope,
            options.ClientAddress is null ? null : CanonicalAddress(options.ClientAddress),
            options.Binding));
    }

    private Result<StoragePublicUrl> Build(string? path, StoragePreparedUrlOptions? extras, long now, bool sign)
    {
        if (!StorageUrlEncoding.TryValidatePath(path, isPrefix: false, out var normalized, out var reason))
            return Result<StoragePublicUrl>.Failure(StorageErrors.InvalidPath($"The public URL path is invalid: {reason}."));
        var segments = normalized.Split('/');
        var encoded = new string[_rootEncodedSegments.Length + segments.Length];
        _rootEncodedSegments.CopyTo(encoded, 0);
        for (var index = 0; index < segments.Length; index++)
            encoded[_rootEncodedSegments.Length + index] = StorageUrlEncoding.Encode(segments[index])!;
        var urlPath = "/" + string.Join('/', encoded);

        if (!sign)
            return Result<StoragePublicUrl>.Success(new StoragePublicUrl(_origin + urlPath, normalized, false, null, null));
        if (!IsSigned(normalized))
        {
            return extras is null
                ? Result<StoragePublicUrl>.Success(new StoragePublicUrl(_origin + urlPath, normalized, false, null, null))
                : Result<StoragePublicUrl>.Failure(StorageErrors.Unsupported(
                    "The path is not signed, so its URL cannot carry a download name, folder scope, client binding or binding."));
        }
        if (extras?.ScopePath is { } scope && !normalized.StartsWith(scope + "/", StringComparison.Ordinal))
            return Result<StoragePublicUrl>.Failure(StorageErrors.InvalidPath("The path is not inside ScopePath."));

        var issuedAt = FloorToWindow(now);
        if (issuedAt is < 1_000_000_000 or > 9_999_999_999)
            return Result<StoragePublicUrl>.Failure(StorageErrors.Unavailable(
                "The clock is outside the range of a 10-digit Unix timestamp (2001 to 2286)."));
        var expiresAt = issuedAt + LifetimeSeconds;
        var key = Keys[0];
        var url = new StringBuilder(_origin.Length + urlPath.Length + 160).Append(_origin).Append(urlPath);
        Signer!.AppendToken(url, new StorageUrlSignRequest(
            urlPath, encoded, _rootEncodedSegments.Length, issuedAt, expiresAt, key, ParameterName, extras, Host, Region));
        return Result<StoragePublicUrl>.Success(new StoragePublicUrl(
            url.ToString(), normalized, true, key.Id, DateTimeOffset.FromUnixTimeSeconds(expiresAt)));
    }

    /// <summary>The start of the window holding <paramref name="unixSeconds"/>: identical for every URL signed within it.</summary>
    internal long FloorToWindow(long unixSeconds)
    {
        var remainder = unixSeconds % WindowSeconds;
        if (remainder < 0) remainder += WindowSeconds;
        return unixSeconds - remainder;
    }

    /// <summary>
    /// Whether a connection path is signed. An exempt prefix matches exactly; a signed prefix also matches its variants
    /// in case and with trailing dots or spaces or a <c>:</c> stream suffix, the names a Windows filesystem treats as the
    /// same folder. A look-alike path is then signed (fail closed) rather than served unsigned.
    /// </summary>
    internal bool IsSigned(string storagePath)
    {
        if (Signer is null) return false;
        foreach (var exempt in _exemptPrefixes)
        {
            if (storagePath.Length > exempt.Length && storagePath[exempt.Length] == '/' &&
                storagePath.StartsWith(exempt, StringComparison.Ordinal))
                return false;
        }
        if (_signedPrefixes.Length == 0) return true;
        foreach (var prefix in _signedPrefixes)
        {
            if (IsBelowLoosely(storagePath, prefix)) return true;
        }
        return false;
    }

    private static bool IsBelowLoosely(string path, string prefix)
    {
        var pathSegments = path.Split('/');
        var prefixSegments = prefix.Split('/');
        if (pathSegments.Length <= prefixSegments.Length) return false;
        for (var index = 0; index < prefixSegments.Length; index++)
        {
            if (!Fold(pathSegments[index]).Equals(Fold(prefixSegments[index]), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;

        static ReadOnlySpan<char> Fold(string segment)
        {
            var value = segment.AsSpan();
            var colon = value.IndexOf(':');
            if (colon >= 0) value = value[..colon];
            return value.TrimEnd(". ");
        }
    }

    /// <inheritdoc />
    public StoragePublicUrlVerification Verify(string pathAndQuery, DateTimeOffset? now = null, IPAddress? clientAddress = null)
    {
        if (string.IsNullOrEmpty(pathAndQuery))
            return new StoragePublicUrlVerification.Malformed("the request target is empty");
        if (pathAndQuery.Length > MaxRequestTargetLength)
            return new StoragePublicUrlVerification.Malformed("the request target is too long");
        if (pathAndQuery.Contains('#'))
            return new StoragePublicUrlVerification.Malformed("the request target contains a fragment");
        var queryStart = pathAndQuery.IndexOf('?');
        var rawPath = queryStart < 0 ? pathAndQuery : pathAndQuery[..queryStart];
        var query = queryStart < 0 ? string.Empty : pathAndQuery[(queryStart + 1)..];
        if (rawPath.Length < 2 || rawPath[0] != '/')
            return new StoragePublicUrlVerification.Malformed("the request path must start with '/' and name an object");

        var raw = rawPath[1..].Split('/');
        var decoded = new string[raw.Length];
        var encoded = new string[raw.Length];
        for (var index = 0; index < raw.Length; index++)
        {
            var segment = raw[index];
            if (segment.Length == 0)
                return new StoragePublicUrlVerification.Malformed("the request path contains an empty segment");
            if (segment.Contains('\\'))
                return new StoragePublicUrlVerification.Malformed("the request path contains a backslash");
            if (!StorageUrlEncoding.TryDecode(segment, out var value))
                return new StoragePublicUrlVerification.Malformed("the request path has invalid percent-encoding");
            if (value is "." or "..")
                return new StoragePublicUrlVerification.Malformed("the request path contains a '.' or '..' segment");
            if (value.Any(character => char.IsControl(character) || character is '/' or '\\') ||
                StorageUrlEncoding.Encode(value) is not { } canonical)
                return new StoragePublicUrlVerification.Malformed("a request path segment decodes to a control character, '/' or '\\'");
            decoded[index] = value;
            encoded[index] = canonical;
        }

        if (decoded.Length <= _rootSegments.Length)
            return new StoragePublicUrlVerification.Malformed("the request path does not name an object of this connection");
        for (var index = 0; index < _rootSegments.Length; index++)
        {
            if (!string.Equals(decoded[index], _rootSegments[index], StringComparison.Ordinal))
                return new StoragePublicUrlVerification.Malformed("the request path is outside this connection's public URLs");
        }
        var storagePath = string.Join('/', decoded, _rootSegments.Length, decoded.Length - _rootSegments.Length);
        var portable = StoragePath.Normalize(storagePath);
        if (portable.IsFailure || !string.Equals(portable.Value, storagePath, StringComparison.Ordinal))
            return new StoragePublicUrlVerification.Malformed("the request path is not a valid storage path");

        if (!IsSigned(storagePath))
            return new StoragePublicUrlVerification.NotRequired(storagePath);
        if (query.Length == 0)
            return new StoragePublicUrlVerification.Missing(storagePath);

        return Signer!.Verify(this, new StorageUrlVerifyRequest(
            "/" + string.Join('/', encoded),
            encoded,
            decoded,
            _rootSegments.Length,
            storagePath,
            query,
            (now ?? _time.GetUtcNow()).ToUnixTimeSeconds(),
            clientAddress is null ? null : CanonicalAddress(clientAddress)));
    }

    /// <summary>The text form a client address is signed in: IPv4 dotted, or IPv6 in RFC 5952 form without a zone.</summary>
    internal static string CanonicalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        else if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
            address = new IPAddress(address.GetAddressBytes());
        return address.ToString();
    }

    /// <summary>The URL path prefix (with a trailing <c>/</c>) of a connection-relative folder.</summary>
    internal string UrlPrefixOf(string folder) =>
        UrlPathPrefix + "/" + string.Join('/', folder.Split('/').Select(segment => StorageUrlEncoding.Encode(segment))) + "/";

    /// <summary>The signed folders as URL path prefixes: the connection root when every path is signed.</summary>
    internal IReadOnlyList<string> SignedUrlPrefixes =>
        _signedPrefixes.Length == 0 ? [UrlPathPrefix + "/"] : [.. _signedPrefixes.Select(UrlPrefixOf)];

    /// <summary>The exempt folders as URL path prefixes.</summary>
    internal IReadOnlyList<string> ExemptUrlPrefixes => [.. _exemptPrefixes.Select(UrlPrefixOf)];

    /// <summary>Describes the policy without any secret.</summary>
    /// <returns>The settings.</returns>
    public override string ToString() => Info.ToString();
}
