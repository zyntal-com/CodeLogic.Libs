using CodeLogic.Core.Configuration;
using System.ComponentModel.DataAnnotations;

namespace CL.Mail.Models;

/// <summary>
/// Root configuration for <c>CL.Mail</c>.
/// Serialized to / from <c>config.mail.json</c> in the library's config directory.
/// </summary>
[ConfigSection("mail")]
public sealed class MailConfig : ConfigModelBase
{
    /// <summary>
    /// Whether the library is active. When false, no services are built and the <c>Smtp</c> / <c>Imap</c>
    /// accessors throw <see cref="InvalidOperationException"/>.
    /// </summary>
    [ConfigField(Label = "Enabled", Description = "Master switch for sending (SMTP) and reading (IMAP) mail.", Group = "General", Order = 0)]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// SMTP server settings used for sending mail.
    /// </summary>
    public SmtpConfig Smtp { get; set; } = new();

    /// <summary>
    /// IMAP server settings used for receiving mail.
    /// Null disables IMAP support entirely.
    /// </summary>
    public ImapConfig? Imap { get; set; }

    /// <summary>POP3 server settings. Null disables POP3 support.</summary>
    public Pop3Config? Pop3 { get; set; }

    /// <summary>Further named accounts. The settings above are the default account.</summary>
    public Dictionary<string, MailAccountConfig> Accounts { get; set; } = [];

    /// <summary>
    /// Default sender e-mail address used when a message does not specify one explicitly: the builders returned by
    /// <c>MailLibrary.CreateMessage()</c> and used by <c>SendTemplatedAsync</c> fall back to it in
    /// <see cref="Services.MailBuilder.Build"/>.
    /// </summary>
    [ConfigField(Label = "Default From Email", InputType = ConfigInputType.Email,
        Description = "Sender address used when a message doesn't set one explicitly.",
        Placeholder = "noreply@example.com", Group = "Defaults", Order = 10)]
    public string? DefaultFromEmail { get; set; }

    /// <summary>
    /// Default sender display name, used together with <see cref="DefaultFromEmail"/> when a message does not set a
    /// sender.
    /// </summary>
    [ConfigField(Label = "Default From Name", Placeholder = "Example Team", Group = "Defaults", Order = 11)]
    public string? DefaultFromName { get; set; }

    /// <summary>
    /// Directory (relative to the library's data directory) where template files are stored.
    /// </summary>
    [ConfigField(Label = "Template Directory", Description = "Folder (relative to the library's data directory) holding mail templates.",
        Group = "Defaults", Order = 12)]
    public string TemplateDirectory { get; set; } = "templates";

    /// <inheritdoc/>
    public override ConfigValidationResult Validate()
    {
        var errors = new List<string>();

        if (!Enabled) return ConfigValidationResult.Valid();

        ValidateSmtp(Smtp, "Smtp", errors);
        ValidateDefaultSender(DefaultFromEmail, DefaultFromName, "", errors);
        if (Imap is not null) ValidateImap(Imap, "Imap", errors);
        if (Pop3 is not null) ValidatePop3(Pop3, "Pop3", errors);

        foreach (var (name, account) in Accounts ?? [])
        {
            var prefix = $"Accounts.{name}";
            if (string.IsNullOrWhiteSpace(name)) errors.Add("Accounts cannot have an empty name.");
            if (account is null || (account.Smtp is null && account.Imap is null && account.Pop3 is null))
            {
                errors.Add($"{prefix} needs Smtp, Imap or Pop3 settings.");
                continue;
            }
            if (account.Smtp is not null) ValidateSmtp(account.Smtp, $"{prefix}.Smtp", errors);
            if (account.Imap is not null) ValidateImap(account.Imap, $"{prefix}.Imap", errors);
            if (account.Pop3 is not null) ValidatePop3(account.Pop3, $"{prefix}.Pop3", errors);
            ValidateDefaultSender(account.DefaultFromEmail, account.DefaultFromName, prefix + ".", errors);
        }

        return errors.Count > 0
            ? ConfigValidationResult.Invalid(errors)
            : ConfigValidationResult.Valid();
    }

    private static void ValidateSmtp(SmtpConfig smtp, string name, List<string> errors)
    {
        ValidateEndpoint(smtp.Host, smtp.Port, smtp.SecurityMode, name, errors);
        ValidateSignIn(smtp.Authentication, smtp.Username, smtp.OAuth2, smtp.Tls, name, errors);

        if (!string.IsNullOrWhiteSpace(smtp.AttachmentBaseDirectory) && !Path.IsPathFullyQualified(smtp.AttachmentBaseDirectory))
            errors.Add($"{name}.AttachmentBaseDirectory must be a fully qualified path.");

        if (smtp.Dkim is { } dkim && (string.IsNullOrWhiteSpace(dkim.Domain) || string.IsNullOrWhiteSpace(dkim.Selector)
            || string.IsNullOrWhiteSpace(dkim.PrivateKeyPath) || !Path.IsPathFullyQualified(dkim.PrivateKeyPath)))
            errors.Add($"{name}.Dkim needs Domain, Selector and a fully qualified PrivateKeyPath.");
    }

    private static void ValidateImap(ImapConfig imap, string name, List<string> errors)
    {
        ValidateEndpoint(imap.Host, imap.Port, imap.SecurityMode, name, errors);
        ValidateSignIn(imap.Authentication, imap.Username, imap.OAuth2, imap.Tls, name, errors);
        if (imap.MaxMessageBytes is < 1 or > 134_217_728) errors.Add($"{name}.MaxMessageBytes must be between 1 and 134217728.");
        if (imap.MaxBodyBytes is < 1 or > 16_777_216) errors.Add($"{name}.MaxBodyBytes must be between 1 and 16777216.");
        if (imap.MaxAttachments is < 1 or > 1000) errors.Add($"{name}.MaxAttachments must be between 1 and 1000.");
        if (imap.MaxAttachmentBytes < 1) errors.Add($"{name}.MaxAttachmentBytes must be at least 1.");
    }

    private static void ValidatePop3(Pop3Config pop3, string name, List<string> errors)
    {
        ValidateEndpoint(pop3.Host, pop3.Port, pop3.SecurityMode, name, errors);
        ValidateSignIn(pop3.Authentication, pop3.Username, pop3.OAuth2, pop3.Tls, name, errors);
        if (pop3.MaxMessageBytes is < 1 or > 134_217_728) errors.Add($"{name}.MaxMessageBytes must be between 1 and 134217728.");
    }

    private static void ValidateEndpoint(string host, int port, MailSecurityMode mode, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(host)) errors.Add($"{name}.Host is required.");
        if (port is < 1 or > 65535) errors.Add($"{name}.Port must be between 1 and 65535.");
        if (!Enum.IsDefined(mode)) errors.Add($"{name}.SecurityMode '{mode}' is not a known security mode.");
    }

    // OAuth2 settings may be absent: an application can supply its own token provider.
    private static void ValidateSignIn(MailAuthentication authentication, string username, MailOAuth2Config? oauth,
        MailTlsConfig? tls, string name, List<string> errors)
    {
        if (!Enum.IsDefined(authentication)) errors.Add($"{name}.Authentication '{authentication}' is not a known method.");
        if (authentication == MailAuthentication.OAuth2)
        {
            if (string.IsNullOrWhiteSpace(username)) errors.Add($"{name}.Username is required for OAuth2.");
            if (oauth is not null && !string.IsNullOrWhiteSpace(oauth.TokenEndpoint)
                && !Services.OAuth2TokenProvider.IsAllowedEndpoint(oauth.TokenEndpoint))
                errors.Add($"{name}.OAuth2.TokenEndpoint must be an HTTPS URL.");
        }
        if (tls?.PinnedCertificateSha256?.Any(pin => !Services.MailConnection.IsFingerprint(pin)) == true)
            errors.Add($"{name}.Tls.PinnedCertificateSha256 entries must be 64 hexadecimal digits.");
    }

    private static void ValidateDefaultSender(string? email, string? displayName, string prefix, List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(email) && !Services.SmtpService.IsValidAddress(email))
            errors.Add($"{prefix}DefaultFromEmail is not a valid e-mail address.");
        if (displayName is not null && displayName.AsSpan().IndexOfAny('\r', '\n') >= 0)
            errors.Add($"{prefix}DefaultFromName cannot contain a line break.");
    }
}

/// <summary>
/// SMTP server connection settings.
/// </summary>
public sealed class SmtpConfig
{
    /// <summary>SMTP server hostname or IP (e.g., "smtp.gmail.com").</summary>
    [ConfigField(Label = "SMTP Host", Required = true, Placeholder = "smtp.gmail.com",
        RequiresRestart = true, Group = "SMTP", Order = 20)]
    public string Host { get; set; } = "smtp.example.com";

    /// <summary>SMTP server port. Common values: 25 (plain), 465 (SSL), 587 (STARTTLS).</summary>
    [Range(1, 65535)]
    [ConfigField(Label = "SMTP Port", Min = 1, Max = 65535,
        Description = "Common values: 587 (STARTTLS), 465 (SSL/TLS), 25 (plain).",
        RequiresRestart = true, Group = "SMTP", Order = 21)]
    public int Port { get; set; } = 587;

    /// <summary>SMTP authentication username.</summary>
    [ConfigField(Label = "SMTP Username", Group = "SMTP", Order = 22)]
    public string Username { get; set; } = "";

    /// <summary>SMTP authentication password or App Password.</summary>
    [ConfigField(Label = "SMTP Password", InputType = ConfigInputType.Password, Secret = true,
        Description = "Use an app password for Gmail accounts with 2FA. Microsoft 365 needs OAuth2 authentication.",
        Group = "SMTP", Order = 23)]
    public string Password { get; set; } = "";

    /// <summary>Transport security mode.</summary>
    [ConfigField(Label = "SMTP Security", Description = "Transport encryption: None / StartTls (upgrade in-band) / SslTls (implicit TLS).",
        Group = "SMTP", Order = 24)]
    public MailSecurityMode SecurityMode { get; set; } = MailSecurityMode.StartTls;

    /// <summary>Socket-level operation timeout in seconds.</summary>
    [Range(1, 300)]
    [ConfigField(Label = "SMTP Timeout (s)", Min = 1, Max = 300, Group = "SMTP", Order = 25, Collapsed = true)]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// When set (a fully qualified directory), attachments must be files inside it; a path (or link target) outside
    /// fails with <see cref="MailErrorCodes.InvalidAttachment"/>. Set it when attachment paths can be influenced by
    /// users. Default: <c>null</c> (any fully qualified path).
    /// </summary>
    [ConfigField(Label = "Attachment Base Directory",
        Description = "If set, attachments must be files inside this directory.",
        Group = "SMTP", Order = 26, Collapsed = true)]
    public string? AttachmentBaseDirectory { get; set; }

    /// <summary>Sign-in method. <see cref="MailAuthentication.OAuth2"/> needs a <see cref="Username"/> (the mailbox).</summary>
    [ConfigField(Label = "SMTP Authentication", Group = "SMTP", Order = 27, Collapsed = true)]
    public MailAuthentication Authentication { get; set; } = MailAuthentication.Password;

    /// <summary>Token settings for <see cref="MailAuthentication.OAuth2"/>.</summary>
    public MailOAuth2Config? OAuth2 { get; set; }

    /// <summary>Certificate settings.</summary>
    public MailTlsConfig Tls { get; set; } = new();

    /// <summary>DKIM signing of outgoing mail; <c>null</c> sends unsigned.</summary>
    public MailDkimConfig? Dkim { get; set; }
}

/// <summary>
/// IMAP server connection settings.
/// </summary>
public sealed class ImapConfig
{
    /// <summary>IMAP server hostname or IP (e.g., "imap.gmail.com").</summary>
    [ConfigField(Label = "IMAP Host", Required = true, Placeholder = "imap.gmail.com",
        RequiresRestart = true, Group = "IMAP", Order = 30)]
    public string Host { get; set; } = "imap.example.com";

    /// <summary>IMAP server port. Common values: 143 (plain/STARTTLS), 993 (SSL).</summary>
    [Range(1, 65535)]
    [ConfigField(Label = "IMAP Port", Min = 1, Max = 65535,
        Description = "Common values: 993 (SSL/TLS), 143 (plain/STARTTLS).",
        RequiresRestart = true, Group = "IMAP", Order = 31)]
    public int Port { get; set; } = 993;

    /// <summary>IMAP authentication username.</summary>
    [ConfigField(Label = "IMAP Username", Group = "IMAP", Order = 32)]
    public string Username { get; set; } = "";

    /// <summary>IMAP authentication password or App Password.</summary>
    [ConfigField(Label = "IMAP Password", InputType = ConfigInputType.Password, Secret = true,
        Group = "IMAP", Order = 33)]
    public string Password { get; set; } = "";

    /// <summary>Transport security mode.</summary>
    [ConfigField(Label = "IMAP Security", Description = "Transport encryption: None / StartTls / SslTls.",
        Group = "IMAP", Order = 34)]
    public MailSecurityMode SecurityMode { get; set; } = MailSecurityMode.SslTls;

    /// <summary>Socket-level operation timeout in seconds.</summary>
    [Range(1, 300)]
    [ConfigField(Label = "IMAP Timeout (s)", Min = 1, Max = 300, Group = "IMAP", Order = 35, Collapsed = true)]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Whether RFC 2177 IDLE push notifications are allowed. <c>ImapService.StartIdleAsync</c> fails with
    /// <see cref="MailErrorCodes.ImapConfigInvalid"/> while this is <c>false</c>.
    /// Requires the IMAP server to advertise the IDLE capability.
    /// </summary>
    [ConfigField(Label = "Enable IDLE", Description = "RFC 2177 push notifications. Requires server IDLE support.",
        Group = "IMAP", Order = 36)]
    public bool EnableIdle { get; set; } = false;

    /// <summary>
    /// How often (minutes) to re-send the IDLE command to keep the connection alive.
    /// RFC 2177 recommends less than 29 minutes.
    /// </summary>
    [Range(1, 28)]
    [ConfigField(Label = "IDLE Refresh (min)", Min = 1, Max = 28,
        Description = "How often to re-send IDLE to keep the connection alive.",
        Group = "IMAP", Order = 37, Collapsed = true)]
    public int IdleRefreshMinutes { get; set; } = 25;

    /// <summary>Default <see cref="MaxAttachmentBytes"/>: 25 MiB.</summary>
    public const long DefaultMaxAttachmentBytes = 25L * 1024 * 1024;

    /// <summary>
    /// Largest decoded attachment <c>ImapService.GetMessageAsync</c> loads into memory, in bytes. Default: 25 MiB.
    /// A larger attachment comes back with <see cref="ReceivedAttachment.TooLarge"/> set, its decoded
    /// <see cref="ReceivedAttachment.Size"/> and no <see cref="ReceivedAttachment.Content"/>; the decoder never
    /// buffers more than this limit, whatever a message declares. Must be at least 1.
    /// </summary>
    [Range(1, long.MaxValue)]
    [ConfigField(Label = "Max attachment (bytes)", Min = 1,
        Description = "Largest attachment loaded into memory by GetMessageAsync; bigger ones are returned without content.",
        Group = "IMAP", Order = 38, Collapsed = true)]
    public long MaxAttachmentBytes { get; set; } = DefaultMaxAttachmentBytes;

    /// <summary>Maximum combined decoded body and attachment bytes returned by one message fetch (default 32 MiB).</summary>
    [Range(1, 134_217_728)]
    [ConfigField(Label = "Max message bytes", Min = 1, Max = 134_217_728, Group = "IMAP", Order = 39)]
    public int MaxMessageBytes { get; set; } = 32 * 1024 * 1024;

    /// <summary>Maximum decoded bytes of a single text/HTML body (default 1 MiB).</summary>
    [Range(1, 16_777_216)]
    [ConfigField(Label = "Max body bytes", Min = 1, Max = 16_777_216, Group = "IMAP", Order = 40)]
    public int MaxBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Maximum attachment descriptors returned for a message (default 100).</summary>
    [Range(1, 1000)]
    [ConfigField(Label = "Max attachments", Min = 1, Max = 1000, Group = "IMAP", Order = 41)]
    public int MaxAttachments { get; set; } = 100;

    /// <summary>Sign-in method. <see cref="MailAuthentication.OAuth2"/> needs a <see cref="Username"/> (the mailbox).</summary>
    [ConfigField(Label = "IMAP Authentication", Group = "IMAP", Order = 42, Collapsed = true)]
    public MailAuthentication Authentication { get; set; } = MailAuthentication.Password;

    /// <summary>Token settings for <see cref="MailAuthentication.OAuth2"/>.</summary>
    public MailOAuth2Config? OAuth2 { get; set; }

    /// <summary>Certificate settings.</summary>
    public MailTlsConfig Tls { get; set; } = new();
}

/// <summary>
/// Transport security mode for SMTP and IMAP connections.
/// </summary>
public enum MailSecurityMode
{
    /// <summary>Unencrypted connection (not recommended).</summary>
    None,

    /// <summary>Upgrade to TLS in-band using the STARTTLS command.</summary>
    StartTls,

    /// <summary>Connect over an implicit TLS/SSL socket from the start.</summary>
    SslTls
}
