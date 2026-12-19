using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CL.Mail.Models;
using MailKit;
using MailKit.Security;

namespace CL.Mail.Services;

/// <summary>A token could not be obtained; <see cref="Transient"/> when the endpoint was unreachable or failing.</summary>
internal sealed class MailTokenException(string message, bool transient, Exception? inner = null) : Exception(message, inner)
{
    public bool Transient { get; } = transient;
}

/// <summary>TLS settings and sign-in shared by the SMTP, IMAP and POP3 services.</summary>
internal static class MailConnection
{
    public static bool IsFingerprint(string? value) =>
        value is not null && Normalize(value) is { Length: 64 } hex && hex.All(char.IsAsciiHexDigit);

    private static string Normalize(string value) => value.Replace(":", "").Replace(" ", "").Trim();

    public static void ApplyTls(IMailService client, MailTlsConfig? tls)
    {
        if (tls is null) return;
        client.CheckCertificateRevocation = tls.CheckCertificateRevocation;
        if (!string.IsNullOrWhiteSpace(tls.ClientCertificatePath))
            client.ClientCertificates = [X509CertificateLoader.LoadPkcs12FromFile(tls.ClientCertificatePath, tls.ClientCertificatePassword)];
        if (tls.AllowInvalidCertificate || tls.PinnedCertificateSha256 is { Count: > 0 })
            client.ServerCertificateValidationCallback = (_, certificate, _, errors) => Accept(tls, certificate, errors);
    }

    /// <summary>With pins, only a pinned certificate passes; otherwise invalid ones pass only when allowed.</summary>
    internal static bool Accept(MailTlsConfig tls, X509Certificate? certificate, SslPolicyErrors errors)
    {
        if (tls.PinnedCertificateSha256 is { Count: > 0 } pins)
        {
            if (certificate is null) return false;
            var actual = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
            return pins.Any(pin => Normalize(pin).Equals(actual, StringComparison.OrdinalIgnoreCase));
        }
        return tls.AllowInvalidCertificate || errors == SslPolicyErrors.None;
    }

    public static async Task AuthenticateAsync(IMailService client, MailAuthentication authentication, string username,
        string password, IMailTokenProvider? tokens, CancellationToken cancellationToken)
    {
        if (authentication == MailAuthentication.Password)
        {
            await client.AuthenticateAsync(username, password, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (tokens is null)
            throw new MailTokenException("OAuth2 needs OAuth2 settings or a token provider", transient: false);

        string token;
        try { token = await tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            throw new MailTokenException("No access token could be obtained", ex is HttpRequestException or TimeoutException or OperationCanceledException, ex);
        }

        SaslMechanism mechanism = !client.AuthenticationMechanisms.Contains("XOAUTH2") && client.AuthenticationMechanisms.Contains("OAUTHBEARER")
            ? new SaslMechanismOAuthBearer(username, token)
            : new SaslMechanismOAuth2(username, token);
        try
        {
            await client.AuthenticateAsync(mechanism, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationException)
        {
            (tokens as OAuth2TokenProvider)?.Invalidate();   // revoked early: ask again next time
            throw;
        }
    }

    public static IMailTokenProvider? CreateTokenProvider(MailAuthentication authentication, MailOAuth2Config? config) =>
        authentication == MailAuthentication.OAuth2 && config is not null && !string.IsNullOrWhiteSpace(config.TokenEndpoint)
            ? new OAuth2TokenProvider(config)
            : null;

    public static CodeLogic.Core.Results.Error TokenError(MailTokenException ex) => ex.Transient
        ? MailErrors.Unavailable(MailErrorCodes.OAuth2Unavailable, ex.Message, ex.InnerException)
        : MailErrors.Unauthorized(MailErrorCodes.OAuth2Failed, ex.Message);
}
