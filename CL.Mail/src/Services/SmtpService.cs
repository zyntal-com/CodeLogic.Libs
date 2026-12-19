using CL.Mail.Models;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using MimeKit.Cryptography;
using System.Net.Sockets;

namespace CL.Mail.Services;

/// <summary>
/// Sends e-mail via SMTP using <see href="https://github.com/jstedfast/MailKit">MailKit</see>.
/// <see cref="SendAsync"/> opens a connection per message; <see cref="SendManyAsync"/> reuses one for a batch.
/// </summary>
public sealed class SmtpService : IDisposable
{
    private readonly SmtpConfig _config;
    private readonly ILogger? _logger;
    private bool _disposed;

    /// <summary>Initialises the service with SMTP configuration.</summary>
    /// <param name="config">SMTP server settings.</param>
    /// <param name="logger">Optional logger.</param>
    public SmtpService(SmtpConfig config, ILogger? logger = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger;
        _ownedTokenProvider = TokenProvider = MailConnection.CreateTokenProvider(config.Authentication, config.OAuth2);
    }

    private readonly IMailTokenProvider? _ownedTokenProvider;

    /// <summary>
    /// Supplies access tokens when <see cref="SmtpConfig.Authentication"/> is OAuth2. Built from
    /// <see cref="SmtpConfig.OAuth2"/> when that is set; assign your own to get tokens another way.
    /// </summary>
    public IMailTokenProvider? TokenProvider { get; set; }

    /// <summary>
    /// Sends <paramref name="message"/> through the configured SMTP server.
    /// </summary>
    /// <param name="message">The message to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// A <see cref="MailSendReceipt"/> carrying the Message-ID on success; otherwise an
    /// <see cref="Error"/> whose <see cref="Error.Code"/> is one of <see cref="MailErrorCodes"/>. An
    /// <see cref="UnavailableError"/> or <see cref="TimeoutError"/> can be tried again later. When the connection broke
    /// while the message was being transferred, the server may have accepted it all the same.
    /// </returns>
    public async Task<Result<MailSendReceipt>> SendAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        var composed = Compose(message);
        if (composed.IsFailure) return composed.Error!;
        using var mime = composed.Value!;
        return await SendMimeAsync(mime, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends an already composed message over its own connection.</summary>
    internal async Task<Result<MailSendReceipt>> SendMimeAsync(MimeMessage mime, CancellationToken cancellationToken)
    {
        try
        {
            using var client = await ConnectAsync(cancellationToken).ConfigureAwait(false);
            var receipt = await TransmitAsync(client, mime, cancellationToken).ConfigureAwait(false);
            await DisconnectQuietlyAsync(client, cancellationToken).ConfigureAwait(false);
            return receipt;
        }
        catch (Exception ex)
        {
            return MapSendError(ex);
        }
    }

    /// <summary>
    /// Sends several messages over one connection, in order. Every message gets its own result, at the same position. A
    /// lost connection is reopened for the next message; when connecting or signing in fails, the remaining messages get
    /// that error without further attempts.
    /// </summary>
    /// <param name="messages">The messages to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<IReadOnlyList<Result<MailSendReceipt>>> SendManyAsync(IEnumerable<MailMessage> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var results = new List<Result<MailSendReceipt>>();
        SmtpClient? client = null;
        Error? unusable = null;
        try
        {
            foreach (var message in messages)
            {
                if (cancellationToken.IsCancellationRequested) { results.Add(MailErrors.Cancelled()); continue; }
                var composed = Compose(message);
                if (composed.IsFailure) { results.Add(composed.Error!); continue; }
                using var mime = composed.Value!;
                if (unusable is not null) { results.Add(unusable); continue; }

                if (client is not { IsConnected: true })
                {
                    client?.Dispose();
                    client = null;
                    try { client = await ConnectAsync(cancellationToken).ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        unusable = MapSendError(ex);
                        results.Add(unusable);
                        continue;
                    }
                }

                try { results.Add(await TransmitAsync(client, mime, cancellationToken).ConfigureAwait(false)); }
                catch (Exception ex) { results.Add(MapSendError(ex)); }
            }
        }
        finally
        {
            if (client is not null)
            {
                await DisconnectQuietlyAsync(client, cancellationToken).ConfigureAwait(false);
                client.Dispose();
            }
        }
        return results.AsReadOnly();
    }

    /// <summary>Validates the message and builds its MIME form, signed and encrypted as configured.</summary>
    internal Result<MimeMessage> Compose(MailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (ValidateConfiguration() is { } configError) return configError;
        if (ValidateMessage(message, _config.AttachmentBaseDirectory, draft: false) is { } messageError) return messageError;
        return CreateMime(message, _config.Dkim, _logger);
    }

    internal static Result<MimeMessage> CreateMime(MailMessage message, MailDkimConfig? dkim, ILogger? logger)
    {
        MimeMessage mime;
        try { mime = BuildMimeMessage(message); }
        catch (Exception ex)
        {
            // The exception text can name files or internal state: it goes to the log, not to the caller.
            logger?.Error("Unexpected error building email", ex);
            return MailErrors.Internal(MailErrorCodes.Unknown, "The message could not be sent because of an unexpected error", ex);
        }

        if (message.Protection is { } protection)
        {
            try { mime.Body = protection.Apply(mime.Body!); }
            catch (Exception ex)
            {
                logger?.Error("Could not sign or encrypt the message", ex);
                mime.Dispose();
                return MailErrors.Validation(MailErrorCodes.ProtectionFailed, "The message could not be signed or encrypted", ex.GetType().Name);
            }
        }

        if (dkim is not null)
        {
            try
            {
                var signer = new DkimSigner(dkim.PrivateKeyPath, dkim.Domain, dkim.Selector, DkimSignatureAlgorithm.RsaSha256)
                {
                    HeaderCanonicalizationAlgorithm = DkimCanonicalizationAlgorithm.Relaxed,
                    BodyCanonicalizationAlgorithm = DkimCanonicalizationAlgorithm.Relaxed
                };
                mime.Prepare(EncodingConstraint.SevenBit);
                signer.Sign(mime, [HeaderId.From, HeaderId.To, HeaderId.Cc, HeaderId.Subject, HeaderId.Date, HeaderId.MessageId,
                    HeaderId.ReplyTo, HeaderId.InReplyTo, HeaderId.References, HeaderId.MimeVersion, HeaderId.ContentType]);
            }
            catch (Exception ex)
            {
                logger?.Error("Could not DKIM-sign the message", ex);
                mime.Dispose();
                return MailErrors.Validation(MailErrorCodes.SmtpConfigInvalid, "The message could not be DKIM-signed: check Smtp.Dkim", ex.GetType().Name);
            }
        }

        return mime;
    }

    private async Task<SmtpClient> ConnectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var client = new SmtpClient { Timeout = _config.TimeoutSeconds * 1000 };
        try
        {
            MailConnection.ApplyTls(client, _config.Tls);
            await client.ConnectAsync(_config.Host, _config.Port, MapSecurity(_config.SecurityMode), cancellationToken).ConfigureAwait(false);
            if (_config.Authentication != MailAuthentication.Password || !string.IsNullOrWhiteSpace(_config.Username))
                await MailConnection.AuthenticateAsync(client, _config.Authentication, _config.Username, _config.Password,
                    TokenProvider, cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task<MailSendReceipt> TransmitAsync(SmtpClient client, MimeMessage mime, CancellationToken cancellationToken)
    {
        await client.SendAsync(mime, cancellationToken).ConfigureAwait(false);
        var sentAt = DateTime.UtcNow;
        var visible = mime.To.Count > 0 ? mime.To.ToString() : "undisclosed recipients";
        _logger?.Info($"Email sent to {visible} (id={mime.MessageId})");
        return new MailSendReceipt(mime.MessageId, sentAt);
    }

    // The message is already accepted: a failing goodbye must not report the send as failed.
    private async Task DisconnectQuietlyAsync(SmtpClient client, CancellationToken cancellationToken)
    {
        try
        {
            if (client.IsConnected) await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.Debug($"Closing the SMTP connection failed: {ex.Message}");
        }
    }

    private Error MapSendError(Exception exception)
    {
        switch (exception)
        {
            case SmtpCommandException ex when (int)ex.StatusCode is >= 400 and < 500:
                _logger?.Warning($"SMTP temporary failure: {(int)ex.StatusCode} {ex.Message}");
                return Error.Unavailable(MailErrorCodes.SmtpTemporaryFailure, ex.Message,
                    $"SMTP status {(int)ex.StatusCode} ({ex.StatusCode}), {ex.ErrorCode}");
            case SmtpCommandException ex:
                // The server refused something about this message (sender, recipient, size, content):
                // a problem with the input, not with the service, so it is a validation error.
                _logger?.Error("SMTP command rejected", ex);
                return MailErrors.Validation(MailErrorCodes.SmtpRejected, ex.Message,
                    $"SMTP status {(int)ex.StatusCode} ({ex.StatusCode}), {ex.ErrorCode}");
            case AuthenticationException ex:
                _logger?.Error("SMTP authentication failed", ex);
                return MailErrors.Unauthorized(MailErrorCodes.SmtpAuthenticationFailed, "Authentication failed");
            case MailTokenException ex:
                _logger?.Error($"SMTP sign-in: {ex.Message}", ex.InnerException ?? ex);
                return MailConnection.TokenError(ex);
            case OperationCanceledException:
                _logger?.Warning("Email send cancelled");
                return MailErrors.Cancelled();
            case TimeoutException:
            case IOException { InnerException: SocketException { SocketErrorCode: SocketError.TimedOut } }:
                _logger?.Error("SMTP connection timed out");
                return MailErrors.Timeout(MailErrorCodes.SmtpTimeout, "SMTP timeout");
            case SocketException or IOException or SmtpProtocolException or SslHandshakeException or ServiceNotConnectedException:
                _logger?.Error($"SMTP server {_config.Host}:{_config.Port} unreachable or connection lost", exception);
                return MailErrors.Unavailable(MailErrorCodes.SmtpConnectionFailed,
                    $"Could not connect to SMTP server {_config.Host}:{_config.Port}, or the connection was lost", exception);
            default:
                // The exception text can name files, hosts or internal state: it goes to the log, not to the caller.
                _logger?.Error("Unexpected error sending email", exception);
                return MailErrors.Internal(MailErrorCodes.Unknown, "The message could not be sent because of an unexpected error", exception);
        }
    }

    // ── Validation ────────────────────────────────────────────────────────────

    private Error? ValidateConfiguration()
    {
        if (string.IsNullOrWhiteSpace(_config.Host))
            return MailErrors.Validation(MailErrorCodes.SmtpConfigInvalid, "SMTP host not configured");

        if (_config.Port is < 1 or > 65535)
            return MailErrors.Validation(MailErrorCodes.SmtpConfigInvalid, "SMTP port is invalid");

        // Fail closed: an unknown mode is a configuration error, never a fallback to opportunistic TLS.
        if (!Enum.IsDefined(_config.SecurityMode))
            return MailErrors.Validation(MailErrorCodes.SmtpConfigInvalid, $"SMTP security mode '{_config.SecurityMode}' is not known");

        if (!string.IsNullOrWhiteSpace(_config.AttachmentBaseDirectory) && !Path.IsPathFullyQualified(_config.AttachmentBaseDirectory))
            return MailErrors.Validation(MailErrorCodes.SmtpConfigInvalid, "Smtp.AttachmentBaseDirectory must be a fully qualified path");

        return null;
    }

    internal static Error? ValidateMessage(MailMessage message, string? attachmentBaseDirectory, bool draft)
    {
        if (string.IsNullOrWhiteSpace(message.From))
            return MailErrors.Validation(MailErrorCodes.InvalidSender, "Sender not specified");

        if (!IsValidAddress(message.From))
            return MailErrors.Validation(MailErrorCodes.InvalidSender, $"Sender address is malformed: '{message.From}'");

        // To is `required` and the other collections coalesce null to empty in the record, but a caller can still
        // pass `null!` to To; refuse it here rather than fail later.
        if (message.To is null || (!draft && message.To.Count + message.Cc.Count + message.Bcc.Count == 0))
            return MailErrors.Validation(MailErrorCodes.InvalidRecipient, "No recipients specified");

        foreach (var address in message.To.Concat(message.Cc).Concat(message.Bcc))
            if (!IsValidAddress(address))
                return MailErrors.Validation(MailErrorCodes.InvalidRecipient, $"Recipient address is malformed: '{address}'");

        foreach (var address in message.ReplyTo)
            if (!IsValidAddress(address))
                return MailErrors.Validation(MailErrorCodes.InvalidRecipient, $"Reply-To address is malformed: '{address}'");

        if (HasLineBreak(message.FromName))
            return MailErrors.Validation(MailErrorCodes.InvalidSender, "Sender name cannot contain a line break");

        if (string.IsNullOrWhiteSpace(message.Subject))
            return MailErrors.Validation(MailErrorCodes.InvalidSubject, "Subject not specified");

        if (HasLineBreak(message.Subject))
            return MailErrors.Validation(MailErrorCodes.InvalidSubject, "Subject cannot contain a line break");

        if (message.MessageId is { } messageId && !IsValidMessageId(messageId))
            return MailErrors.Validation(MailErrorCodes.InvalidHeader, "MessageId must look like <local@domain> without spaces or line breaks");

        foreach (var (name, value) in message.Headers)
            if (ValidateHeader(name, value) is { } headerError)
                return MailErrors.Validation(MailErrorCodes.InvalidHeader, headerError);

        if (string.IsNullOrWhiteSpace(message.TextBody) && string.IsNullOrWhiteSpace(message.HtmlBody))
            return MailErrors.Validation(MailErrorCodes.InvalidBody, "Message body is empty");

        foreach (var path in message.Attachments)
            if (ValidateAttachment(path, attachmentBaseDirectory) is { } attachmentError)
                return attachmentError;

        foreach (var attachment in message.DataAttachments)
        {
            if (attachment is null || string.IsNullOrWhiteSpace(attachment.FileName) || attachment.Content is null
                || attachment.FileName.AsSpan().IndexOfAny("\r\n\0/\\") >= 0)
                return MailErrors.Validation(MailErrorCodes.InvalidAttachment, "An attachment needs content and a plain file name");
            if (attachment.ContentType is { } type && !ContentType.TryParse(type, out _))
                return MailErrors.Validation(MailErrorCodes.InvalidAttachment, $"Attachment content type is malformed: '{type}'");
            if (attachment.ContentId is { } id)
            {
                if (id.Length == 0 || id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>'))
                    return MailErrors.Validation(MailErrorCodes.InvalidAttachment, "An inline Content-ID cannot contain spaces or angle brackets");
                if (string.IsNullOrWhiteSpace(message.HtmlBody))
                    return MailErrors.Validation(MailErrorCodes.InvalidAttachment, "An inline attachment needs an HTML body");
            }
        }

        if (message.Calendar?.Problem() is { } calendarProblem)
            return MailErrors.Validation(MailErrorCodes.InvalidCalendar, calendarProblem);

        return null;
    }

    /// <summary>
    /// An attachment must be a fully qualified path to an existing file, and with a base directory configured, the
    /// file (and the target of a link) must lie inside it.
    /// </summary>
    internal static Error? ValidateAttachment(string? path, string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || !Path.IsPathFullyQualified(path))
            return MailErrors.Validation(MailErrorCodes.InvalidAttachment, $"Attachment path must be a fully qualified file path: '{path}'");

        var full = Path.GetFullPath(path);
        string? root = null;
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)) + Path.DirectorySeparatorChar;
            if (!IsInside(full, root))
                return MailErrors.Validation(MailErrorCodes.InvalidAttachment, $"Attachment is outside the allowed directory: '{path}'");
        }

        var file = new FileInfo(full);
        if (!file.Exists)
            return MailErrors.NotFound(MailErrorCodes.AttachmentNotFound, $"Attachment not found: '{path}'");

        if (root is not null && file.LinkTarget is not null)
        {
            var target = file.ResolveLinkTarget(returnFinalTarget: true);
            if (target is null || !IsInside(Path.GetFullPath(target.FullName), root))
                return MailErrors.Validation(MailErrorCodes.InvalidAttachment, $"Attachment links outside the allowed directory: '{path}'");
        }

        return null;
    }

    private static bool IsInside(string fullPath, string rootWithSeparator) =>
        fullPath.StartsWith(rootWithSeparator,
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool HasLineBreak(string? value) =>
        value is not null && value.AsSpan().IndexOfAny('\r', '\n') >= 0;

    // Headers the service writes from the message itself, or that identify the sender or the message; a custom copy
    // would duplicate or contradict them (a spoofed Sender/Reply-To, a forged Message-Id or Date, fake trace fields).
    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "From", "Sender", "Reply-To", "To", "Cc", "Bcc", "Subject", "Date", "Message-Id", "MIME-Version",
        "Importance", "Return-Path", "Received",
    };

    /// <summary>Returns why a custom header is not acceptable, or null when it is.</summary>
    private static string? ValidateHeader(string? name, string? value)
    {
        // RFC 5322 field-name: one or more printable US-ASCII characters except ':'.
        if (string.IsNullOrEmpty(name))
            return "A custom header name is empty";
        foreach (var c in name)
            if (c is < '!' or > '~' or ':')
                return $"Custom header name '{name}' must be printable US-ASCII without spaces or ':'";
        if (ReservedHeaders.Contains(name)
            || name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Resent-", StringComparison.OrdinalIgnoreCase))
            return $"Custom header '{name}' is set by the mail service and cannot be supplied";
        if (value is null)
            return $"Custom header '{name}' has no value";
        if (value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
            return $"Custom header '{name}' cannot contain a line break or NUL";
        return null;
    }

    internal static bool IsValidMessageId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 255)
            return false;
        var bare = value.Trim().Trim('<', '>');
        var at = bare.IndexOf('@', StringComparison.Ordinal);
        return at > 0 && at < bare.Length - 1 && bare.IndexOf('@', at + 1) < 0
            && !bare.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>');
    }

    internal static bool IsValidAddress(string? address) =>
        !string.IsNullOrWhiteSpace(address)
        && MailboxAddress.TryParse(address, out var mailbox)
        && mailbox.Address.Contains('@', StringComparison.Ordinal);

    // ── MimeMessage builder ───────────────────────────────────────────────────

    private static MimeMessage BuildMimeMessage(MailMessage message)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(message.FromName ?? message.From, message.From));

        foreach (var to in message.To)  mime.To.Add(MailboxAddress.Parse(to));
        foreach (var cc in message.Cc)  mime.Cc.Add(MailboxAddress.Parse(cc));
        foreach (var bcc in message.Bcc) mime.Bcc.Add(MailboxAddress.Parse(bcc));
        foreach (var replyTo in message.ReplyTo) mime.ReplyTo.Add(MailboxAddress.Parse(replyTo));

        mime.Subject = message.Subject;
        if (message.MessageId is { } messageId)
            mime.MessageId = messageId.Trim().Trim('<', '>');
        mime.Importance = message.Priority switch
        {
            MailPriority.Low  => MessageImportance.Low,
            MailPriority.High => MessageImportance.High,
            _                 => MessageImportance.Normal
        };

        foreach (var header in message.Headers)
            mime.Headers.Add(header.Key, header.Value);

        var builder = new BodyBuilder();
        if (!string.IsNullOrWhiteSpace(message.TextBody)) builder.TextBody = message.TextBody;
        if (!string.IsNullOrWhiteSpace(message.HtmlBody)) builder.HtmlBody = message.HtmlBody;

        foreach (var path in message.Attachments)
            builder.Attachments.Add(Path.GetFullPath(path));

        foreach (var attachment in message.DataAttachments)
        {
            var type = ContentType.Parse(attachment.ContentType ?? MimeTypes.GetMimeType(attachment.FileName));
            if (attachment.ContentId is null)
                builder.Attachments.Add(attachment.FileName, attachment.Content, type);
            else
                builder.LinkedResources.Add(attachment.FileName, attachment.Content, type).ContentId = attachment.ContentId;
        }

        mime.Body = builder.ToMessageBody();
        if (message.Calendar is { } invite)
            mime.Body = AddCalendar(mime.Body, invite);
        return mime;
    }

    // The invitation is one more alternative of the body, inside the mixed part when there are attachments.
    private static MimeEntity AddCalendar(MimeEntity root, MailCalendarInvite invite)
    {
        if (root is Multipart mixed && mixed.ContentType.IsMimeType("multipart", "mixed"))
        {
            var body = mixed[0];
            mixed.RemoveAt(0);
            mixed.Insert(0, Alternative(body));
            return mixed;
        }
        return Alternative(root);

        MimeEntity Alternative(MimeEntity body)
        {
            var alternative = body as MultipartAlternative ?? new MultipartAlternative { body };
            // The message owns the part from here on and disposes it with the rest of the body.
            alternative.Add(CalendarPart(invite));
            return alternative;
        }
    }

    private static TextPart CalendarPart(MailCalendarInvite invite)
    {
        var part = new TextPart("calendar");
        part.SetText(System.Text.Encoding.UTF8, invite.ToICalendar());
        part.ContentType.Parameters["method"] = invite.Method.ToString().ToUpperInvariant();
        return part;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static SecureSocketOptions MapSecurity(MailSecurityMode mode) => mode switch
    {
        MailSecurityMode.None     => SecureSocketOptions.None,
        MailSecurityMode.StartTls => SecureSocketOptions.StartTls,
        MailSecurityMode.SslTls   => SecureSocketOptions.SslOnConnect,
        // Unreachable: ValidateConfiguration refuses unknown modes. Never fall back to opportunistic TLS.
        _                         => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown mail security mode")
    };

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        (_ownedTokenProvider as IDisposable)?.Dispose();
        GC.SuppressFinalize(this);
    }
}
