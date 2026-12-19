using System.Globalization;
using System.Text.Json;
using CL.Mail.Models;

namespace CL.Mail.Services;

/// <summary>
/// Supplies OAuth 2.0 access tokens for <see cref="MailAuthentication.OAuth2"/>. Implement it when the application already
/// obtains tokens (MSAL, Google's client library); otherwise <see cref="OAuth2TokenProvider"/> is built from the config.
/// </summary>
public interface IMailTokenProvider
{
    /// <summary>Returns a currently valid access token. Called for every new connection, so cache it.</summary>
    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// An <see cref="IMailTokenProvider"/> for the OAuth 2.0 refresh-token and client-credentials grants. Tokens are cached
/// until a minute before they expire. A rotated refresh token is used from then on and reported through
/// <see cref="RefreshTokenChanged"/>, so the application can store it.
/// </summary>
public sealed class OAuth2TokenProvider : IMailTokenProvider, IDisposable
{
    private readonly MailOAuth2Config _config;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _refreshToken;
    private string? _token;
    private DateTimeOffset _expires;

    /// <summary>Creates a provider for the configured endpoint.</summary>
    /// <param name="config">Endpoint and credentials.</param>
    /// <param name="httpClient">Client to use; <c>null</c> creates one that does not follow redirects.</param>
    /// <param name="timeProvider">Clock used for expiry.</param>
    public OAuth2TokenProvider(MailOAuth2Config config, HttpClient? httpClient = null, TimeProvider? timeProvider = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        _time = timeProvider ?? TimeProvider.System;
        _refreshToken = config.RefreshToken;
    }

    /// <summary>Raised when the token endpoint issues a new refresh token.</summary>
    public event Action<string>? RefreshTokenChanged;

    /// <summary>True for an HTTPS URL, or an HTTP URL on a loopback address.</summary>
    internal static bool IsAllowedEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    /// <summary>Forgets the cached token, so the next call asks the endpoint again.</summary>
    public void Invalidate() => _token = null;

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The settings are incomplete or the endpoint refused the request.</exception>
    /// <exception cref="HttpRequestException">The endpoint could not be reached or answered with a server error.</exception>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_token is { } cached && _time.GetUtcNow() < _expires) return cached;

            if (!IsAllowedEndpoint(_config.TokenEndpoint))
                throw new InvalidOperationException("OAuth2.TokenEndpoint must be an HTTPS URL");
            if (string.IsNullOrWhiteSpace(_config.ClientId))
                throw new InvalidOperationException("OAuth2.ClientId is required");

            var form = new Dictionary<string, string> { ["client_id"] = _config.ClientId };
            if (!string.IsNullOrEmpty(_config.ClientSecret)) form["client_secret"] = _config.ClientSecret;
            if (!string.IsNullOrWhiteSpace(_config.Scope)) form["scope"] = _config.Scope;
            if (string.IsNullOrEmpty(_refreshToken)) form["grant_type"] = "client_credentials";
            else
            {
                form["grant_type"] = "refresh_token";
                form["refresh_token"] = _refreshToken;
            }

            using var content = new FormUrlEncodedContent(form);
            using var response = await _http.PostAsync(_config.TokenEndpoint, content, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status >= 500 || status == 429)
                throw new HttpRequestException($"The token endpoint answered {status}");

            JsonElement root;
            try { using var json = JsonDocument.Parse(body); root = json.RootElement.Clone(); }
            catch (JsonException) { throw new InvalidOperationException($"The token endpoint answered {status} without JSON"); }

            if (!response.IsSuccessStatusCode || Text(root, "access_token") is not { Length: > 0 } token)
                throw new InvalidOperationException($"The token request was refused ({status}): {Text(root, "error") ?? "no access_token"}");

            var seconds = root.TryGetProperty("expires_in", out var expires)
                && double.TryParse(expires.ToString(), CultureInfo.InvariantCulture, out var value) ? value : 3600;
            _token = token;
            _expires = _time.GetUtcNow().AddSeconds(Math.Max(0, seconds - 60));

            if (Text(root, "refresh_token") is { Length: > 0 } rotated && rotated != _refreshToken && _refreshToken.Length > 0)
            {
                _refreshToken = rotated;
                RefreshTokenChanged?.Invoke(rotated);
            }
            return token;
        }
        finally
        {
            _gate.Release();
        }

        static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
        _gate.Dispose();
    }
}
