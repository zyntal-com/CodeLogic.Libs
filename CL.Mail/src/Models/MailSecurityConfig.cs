using CodeLogic.Core.Configuration;

namespace CL.Mail.Models;

/// <summary>How a connection signs in.</summary>
public enum MailAuthentication
{
    /// <summary>Username and password (or app password).</summary>
    Password,

    /// <summary>An OAuth 2.0 access token (XOAUTH2 or OAUTHBEARER), as Microsoft 365 and Google require.</summary>
    OAuth2
}

/// <summary>
/// Settings for the built-in OAuth 2.0 token provider. With a <see cref="RefreshToken"/> it uses the refresh-token grant,
/// without one the client-credentials grant. An application that obtains tokens itself sets an
/// <c>IMailTokenProvider</c> instead and leaves these out.
/// </summary>
public sealed class MailOAuth2Config
{
    /// <summary>Token endpoint URL (HTTPS; plain HTTP only for a loopback address).</summary>
    [ConfigField(Label = "Token endpoint", Placeholder = "https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token", Order = 0)]
    public string TokenEndpoint { get; set; } = "";

    /// <summary>Application (client) ID.</summary>
    [ConfigField(Label = "Client ID", Order = 1)]
    public string ClientId { get; set; } = "";

    /// <summary>Client secret, when the registration has one.</summary>
    [ConfigField(Label = "Client secret", InputType = ConfigInputType.Password, Secret = true, Order = 2)]
    public string ClientSecret { get; set; } = "";

    /// <summary>Refresh token of the mailbox user. Empty selects the client-credentials grant.</summary>
    [ConfigField(Label = "Refresh token", InputType = ConfigInputType.Password, Secret = true, Order = 3)]
    public string RefreshToken { get; set; } = "";

    /// <summary>Requested scope (space separated).</summary>
    [ConfigField(Label = "Scope", Placeholder = "https://outlook.office365.com/.default", Order = 4)]
    public string Scope { get; set; } = "";
}

/// <summary>TLS certificate settings. The defaults verify the server certificate normally.</summary>
public sealed class MailTlsConfig
{
    /// <summary>
    /// Accept any server certificate. This removes protection against interception; prefer
    /// <see cref="PinnedCertificateSha256"/> for a self-signed server.
    /// </summary>
    [ConfigField(Label = "Accept invalid certificates", Order = 0)]
    public bool AllowInvalidCertificate { get; set; }

    /// <summary>
    /// SHA-256 fingerprints (hex, colons optional) of accepted server certificates. When any are listed, only a listed
    /// certificate is accepted, whether or not its chain validates.
    /// </summary>
    [ConfigField(Label = "Pinned certificates (SHA-256)", Order = 1)]
    public List<string> PinnedCertificateSha256 { get; set; } = [];

    /// <summary>Check certificate revocation (default true). Turn off for a private CA without revocation endpoints.</summary>
    [ConfigField(Label = "Check revocation", Order = 2)]
    public bool CheckCertificateRevocation { get; set; } = true;

    /// <summary>Fully qualified path of a PKCS#12 client certificate, for servers that require one.</summary>
    [ConfigField(Label = "Client certificate (.pfx)", Order = 3)]
    public string? ClientCertificatePath { get; set; }

    /// <summary>Password of the client certificate.</summary>
    [ConfigField(Label = "Client certificate password", InputType = ConfigInputType.Password, Secret = true, Order = 4)]
    public string ClientCertificatePassword { get; set; } = "";
}

/// <summary>DKIM signing of outgoing mail. The public key must be published at <c>{Selector}._domainkey.{Domain}</c>.</summary>
public sealed class MailDkimConfig
{
    /// <summary>Signing domain.</summary>
    [ConfigField(Label = "DKIM domain", Placeholder = "example.com", Order = 0)]
    public string Domain { get; set; } = "";

    /// <summary>DNS selector.</summary>
    [ConfigField(Label = "DKIM selector", Placeholder = "mail", Order = 1)]
    public string Selector { get; set; } = "";

    /// <summary>Fully qualified path of the RSA private key in PEM format.</summary>
    [ConfigField(Label = "DKIM private key (PEM)", Order = 2)]
    public string PrivateKeyPath { get; set; } = "";
}

/// <summary>POP3 server connection settings.</summary>
public sealed class Pop3Config
{
    /// <summary>POP3 server hostname or IP.</summary>
    [ConfigField(Label = "POP3 Host", Required = true, Order = 0)]
    public string Host { get; set; } = "pop.example.com";

    /// <summary>Server port: 995 (SSL) or 110 (plain/STARTTLS).</summary>
    [ConfigField(Label = "POP3 Port", Min = 1, Max = 65535, Order = 1)]
    public int Port { get; set; } = 995;

    /// <summary>Username.</summary>
    [ConfigField(Label = "POP3 Username", Order = 2)]
    public string Username { get; set; } = "";

    /// <summary>Password or app password.</summary>
    [ConfigField(Label = "POP3 Password", InputType = ConfigInputType.Password, Secret = true, Order = 3)]
    public string Password { get; set; } = "";

    /// <summary>Transport security mode.</summary>
    [ConfigField(Label = "POP3 Security", Order = 4)]
    public MailSecurityMode SecurityMode { get; set; } = MailSecurityMode.SslTls;

    /// <summary>Socket-level operation timeout in seconds.</summary>
    [ConfigField(Label = "POP3 Timeout (s)", Min = 1, Max = 300, Order = 5)]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Largest raw message read or downloaded (default 32 MiB).</summary>
    [ConfigField(Label = "Max message bytes", Min = 1, Order = 6)]
    public long MaxMessageBytes { get; set; } = 32 * 1024 * 1024;

    /// <summary>Sign-in method.</summary>
    [ConfigField(Label = "POP3 Authentication", Order = 7)]
    public MailAuthentication Authentication { get; set; } = MailAuthentication.Password;

    /// <summary>Token settings for <see cref="MailAuthentication.OAuth2"/>.</summary>
    public MailOAuth2Config? OAuth2 { get; set; }

    /// <summary>Certificate settings.</summary>
    public MailTlsConfig Tls { get; set; } = new();
}

/// <summary>A further mail account, next to the default one of <see cref="MailConfig"/>.</summary>
public sealed class MailAccountConfig
{
    /// <summary>SMTP settings; <c>null</c> for a receive-only account.</summary>
    public SmtpConfig? Smtp { get; set; }

    /// <summary>IMAP settings, or <c>null</c>.</summary>
    public ImapConfig? Imap { get; set; }

    /// <summary>POP3 settings, or <c>null</c>.</summary>
    public Pop3Config? Pop3 { get; set; }

    /// <summary>Default sender address of this account.</summary>
    [ConfigField(Label = "Default From Email", InputType = ConfigInputType.Email, Order = 0)]
    public string? DefaultFromEmail { get; set; }

    /// <summary>Default sender display name of this account.</summary>
    [ConfigField(Label = "Default From Name", Order = 1)]
    public string? DefaultFromName { get; set; }
}
