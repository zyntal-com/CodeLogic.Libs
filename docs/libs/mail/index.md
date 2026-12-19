# CL.Mail

> SMTP sending and IMAP/POP3 reading with a JSON template engine, attachments, OAuth2, signing and encryption, and RFC 2177 IDLE — built on MailKit.

`CL.Mail` adds e-mail to a CodeLogic application. Compose messages with a fluent `MailBuilder`, send them through `mail.Smtp`, render variable-substitution templates, and read mailboxes through `mail.Imap` — including live IDLE push. It builds on [MailKit](https://www.nuget.org/packages/MailKit) and [MimeKit](https://www.nuget.org/packages/MimeKit). Since 5.0, operations return the framework `Result` / `Result<T>` (namespace `CodeLogic.Core.Results`); a failure is an `Error` whose kind says what went wrong and whose `Code` is one of `MailErrorCodes`. Expected protocol, auth, and timeout failures are returned, not thrown. (4.x had its own `MailResult` / `MailError`; see [Upgrading from 4.x](#upgrading-from-4x).)

| | |
|---|---|
| **Package** | [`CodeLogic.Mail`](https://www.nuget.org/packages/CodeLogic.Mail) |
| **Library class** | `CL.Mail.MailLibrary` |
| **Config file** | `config.mail.json` |
| **Dependencies** | MailKit 5.1.0 · MimeKit 5.1.0 |

This page covers loading, sending, and SMTP configuration. The deep IMAP and template material lives on the sub-page:

- **[Receiving & Templates](receiving-templates.md)** — IMAP folders, fetch, sync, search, storage, bulk operations and IDLE; POP3; raw messages, bounces and secured mail; the template engine and `SendTemplatedAsync`.

## Install & load

```bash
dotnet add package CodeLogic.Mail
```

```csharp
using CL.Mail;

await Libraries.LoadAsync<MailLibrary>();   // register before ConfigureAsync()
await CodeLogic.ConfigureAsync();
await CodeLogic.StartAsync();

var mail = Libraries.Get<MailLibrary>();
```

Set your SMTP (and optional IMAP) endpoints in `config.mail.json` (auto-generated on first run) before `ConfigureAsync()`.

## Library surface

| Member | Returns | Purpose |
|--------|---------|---------|
| `CreateMessage()` | `MailBuilder` | New fluent message builder. |
| `Smtp` | `SmtpService` | Sending. |
| `Imap` | `ImapService` | Reading — **throws** if IMAP is not configured. |
| `HasImap` | `bool` | `true` when an `Imap` config section is present. |
| `Pop3` / `HasPop3` | `Pop3Service` / `bool` | POP3, when configured. |
| `AccountNames`, `GetSmtp(name)`, `GetImap(name)`, `GetPop3(name)`, `CreateMessage(name)` | | [Further accounts](#several-accounts). |
| `SendAndSaveAsync(message, account, folder)` | `Result<MailSendAndSaveResult>` | Send and file a copy in Sent. |
| `SendTemplatedAsync(...)` | `Result<MailSendReceipt>` | Render a template by id and send it. |
| `TemplateProvider` | `IMailTemplateProvider` | Load / list / save templates. |
| `TemplateEngine` | `IMailTemplateEngine` | Render a `MailTemplate` to text. |

Guard IMAP access with `HasImap` — reading `Imap` when no `Imap` section is configured throws.

## Sending with MailBuilder

`mail.CreateMessage()` returns a `MailBuilder`. Chain sender, recipients, subject, and bodies, then `Build()` and hand the result to `mail.Smtp.SendAsync`. At least one of `HtmlBody` / `TextBody` is required. Without `From(...)`, the builder from `CreateMessage()` (and `SendTemplatedAsync`) uses `DefaultFromEmail` / `DefaultFromName` from the configuration; `new MailBuilder()` has no default, and `new MailBuilder(defaultFromEmail, defaultFromName)` takes one explicitly.

```csharp
var message = mail.CreateMessage()
    .From("noreply@example.com", "My App")
    .To("alice@example.com", "bob@example.com")   // params: multiple recipients
    .Cc("manager@example.com")
    .Bcc("audit@example.com")
    .Subject("Order Confirmation #12345")
    .Body(textBody: "Your order has been confirmed.",
          htmlBody: "<p>Your order has been confirmed.</p>")
    .Header("X-Mailer", "MyApp")
    .Priority(MailPriority.High)
    .Build();

Result<MailSendReceipt> result = await mail.Smtp.SendAsync(message);
if (result.IsSuccess)
    Console.WriteLine($"Sent, message id: {result.Value!.MessageId}");
```

`Build()` throws `InvalidOperationException` when a required field (sender — explicit or default —, recipients, subject, or a body) is missing — so call it inside the application flow, not from untrusted input without a try/catch.

### The MailBuilder methods

| Method | Effect |
|--------|--------|
| `From(email)` / `From(email, displayName)` | Sender address (and optional display name). |
| `To(email)` / `To(params string[])` | One or more `To` recipients. |
| `ReplyTo(email)` | A `Reply-To` address (repeatable). |
| `Cc(...)` / `Bcc(...)` | One or more `Cc` / `Bcc` recipients. |
| `Subject(string)` | Message subject. |
| `TextBody(string)` / `HtmlBody(string)` | Plain-text and/or HTML body. |
| `Body(textBody, htmlBody)` | Both bodies in one call. |
| `Attach(filePath)` / `Attach(params string[])` | Attach files by fully qualified path (see below). |
| `Attach(fileName, bytes or stream, contentType)` | Attach content from memory. |
| `Embed(contentId, fileName, bytes, contentType)` | Inline part for `<img src="cid:contentId">`. |
| `ReplyingTo(original, replyAll, ownAddresses)` / `Forwarding(original, note)` | [Replies and forwards](#replies-and-forwards). |
| `InReplyTo(id)` / `References(ids)` | Threading headers. |
| `MessageId(id)` | Choose the `Message-Id` (`local@domain`, brackets optional), so replies can be recognised; unset generates one. |
| `Calendar(invite)` | [Calendar invitation](#calendar-invitations). |
| `Protect(protection)` | [S/MIME or PGP](#signing-and-encrypting). |
| `Header(name, value)` | Add a custom MIME header (not the sender, recipient, date, id or content headers; see the model below). |
| `Priority(MailPriority)` | `Low`, `Normal` (default), or `High`. |
| `Build()` | Produce the immutable `MailMessage`. |

### Attachments

Attach files by fully qualified path. Since 5.0 every attachment is checked when `SendAsync` runs, before anything is sent:

- a relative path fails with a `ValidationError` (`MailErrorCodes.InvalidAttachment`); it is not resolved against the working directory;
- a missing file fails with a `NotFoundError` (`MailErrorCodes.AttachmentNotFound`) (4.x silently dropped missing attachments);
- with `Smtp.AttachmentBaseDirectory` set, a file outside that directory (after resolving `..`, and the target of a symbolic link) fails with `MailErrorCodes.InvalidAttachment`. Set it whenever attachment paths can be influenced by users.

```csharp
var message = mail.CreateMessage()
    .From("noreply@example.com")
    .To("alice@example.com")
    .Subject("Your Invoice")
    .HtmlBody("<p>Please find your invoice attached.</p>")
    .Attach(@"C:\invoices\inv-2026-06.pdf")
    .Build();

await mail.Smtp.SendAsync(message);
```

### Replies and forwards

```csharp
var reply = mail.CreateMessage()
    .ReplyingTo(original, replyAll: true, "support@example.com")   // your aliases are left out
    .TextBody("Done.\n\n" + MailBuilder.Quote(original))
    .Build();

var forward = mail.CreateMessage()
    .Forwarding(full, "Can you take this?")   // `full` from GetMessageAsync, so attachments have content
    .To("colleague@example.com")
    .Build();
```

`ReplyingTo` uses the original's `Reply-To`, else its sender, sets a `Re:` subject, `In-Reply-To` and `References`. `Forwarding` throws when an attachment has no content or the original was cut off by a size limit, so nothing is dropped silently.

### Calendar invitations

```csharp
var invite = new MailCalendarInvite
{
    Uid = "order-42@example.com",          // same Uid + higher Sequence updates the event
    Summary = "Installation",
    Start = start, End = start.AddHours(1),
    Organizer = new MailContact("service@example.com", "Service"),
    Attendees = [new MailCalendarAttendee("alice@example.com", "Alice")]
};
var message = mail.CreateMessage().To("alice@example.com").Subject("Installation")
    .TextBody("See you then.").Calendar(invite).Build();
```

`Method` (`MailCalendarMethod`) is `Request` (default), `Reply`, `Cancel` or `Publish`. Set `IsAllDay` for a date-only event, and `Location` and `Description` as needed; `ToICalendar()` returns the text itself. A received invitation is an inline or attached `text/calendar` part; read it with `MailCalendarInvite.Parse(text)`. Recurrence rules are not interpreted.

### Signing and encrypting

```csharp
message = message with { Protection = new SmimeProtection
{
    SigningCertificate = mine,            // with its private key
    RecipientCertificates = [theirs]      // empty: sign only
}};

message = message with { Protection = new PgpProtection
{
    SigningKey = armoredSecretKey, SigningKeyPassword = passphrase,
    RecipientKeys = [armoredPublicKey]    // empty: sign only
}};
```

Encryption covers the body and attachments, not the headers: the subject stays readable. Encrypted mail can be opened only with a recipient's key, so add your own certificate or public key to read your Sent copy. To open received mail see [Secured mail](receiving-templates.md#secured-mail).

DKIM signs every outgoing message when `Smtp.Dkim` is set (`Domain`, `Selector`, `PrivateKeyPath`); publish the public key in DNS at `{selector}._domainkey.{domain}`.

## SmtpService.SendAsync

`mail.Smtp.SendAsync(MailMessage, ct)` validates the message (sender, recipients, subject, body, attachments), opens a fresh connection per call (there is no pooling), authenticates, sends, and returns a `Result<MailSendReceipt>`. On success the receipt carries the `MessageId` and `SentAtUtc`.

Branch on the error **kind** for coarse handling, or on `Error.Code` for a specific failure:

```csharp
Result<MailSendReceipt> result = await mail.Smtp.SendAsync(message, ct);

switch (result)
{
    case MailSendReceipt receipt:
        logger.Info($"Sent {receipt.MessageId}");
        break;
    case UnauthorizedError:                      /* bad SMTP credentials */ break;
    case TimeoutError or UnavailableError:       /* slow, down or a temporary 4xx refusal: retry later */ break;
    case ValidationError e when e.Code == MailErrorCodes.SmtpRejected:
        /* server refused a recipient/content; e.Details has the SMTP status */ break;
    case ValidationError e:                      /* bad input: e.Code says which field */ break;
    case Error e:                                /* InternalError etc.: e.Message */ break;
}
```

If the connection breaks while the message is being transferred, the server may have accepted it anyway, so a retry can deliver it twice.

### Many messages, and a copy in Sent

`SendManyAsync(messages)` sends over one connection and returns one result per message, in order. It reconnects after a dropped connection; if connecting or signing in fails, the rest get that error.

`mail.SendAndSaveAsync(message)` sends and then stores the same message in the Sent folder over IMAP. A failed result means nothing was sent. When only storing failed, the result is a success with `SaveError` set — do not send again. Gmail and Microsoft 365 store sent mail themselves; use `SendAsync` there.

## The MailMessage model

`MailMessage` is the immutable record produced by `Build()`.

```csharp
public sealed record MailMessage
{
    public string From { get; init; }                       // required
    public string? FromName { get; init; }
    public IReadOnlyList<string> To { get; init; }          // To, Cc or Bcc needs >= 1
    public IReadOnlyList<string> Cc { get; init; }
    public IReadOnlyList<string> Bcc { get; init; }
    public IReadOnlyList<string> ReplyTo { get; init; }     // validated like recipients
    public string Subject { get; init; }                    // required
    public string? TextBody { get; init; }                  // >= 1 body required
    public string? HtmlBody { get; init; }
    public IReadOnlyList<string> Attachments { get; init; } // fully qualified file paths
    public IReadOnlyDictionary<string, string> Headers { get; init; } // no CR/LF/NUL; reserved names refused (below)
    public MailPriority Priority { get; init; }             // default Normal
    public DateTime CreatedAt { get; init; }                // UTC
    public IReadOnlyList<MailAttachment> DataAttachments { get; init; }  // from memory; ContentId = inline
    public MailCalendarInvite? Calendar { get; init; }
    public MailProtection? Protection { get; init; }        // SmimeProtection or PgpProtection
}
```

`MailPriority` is `Low` / `Normal` / `High`; it sets the standard `Importance` header.

`Cc`, `Bcc`, `ReplyTo`, `Attachments` and `Headers` coalesce `null` to empty when set (through `init` or `with`), so a message built by hand with a missing collection validates normally; a message with no recipient at all fails with `mail.invalid_recipient`.

Custom `Headers` cannot set what the service writes itself or what identifies the sender or the message: `From`, `Sender`, `Reply-To` (use `ReplyTo`), `To`, `Cc`, `Bcc`, `Subject`, `Date`, `Message-Id`, `MIME-Version`, `Importance`, `Return-Path`, `Received`, `Content-*` and `Resent-*`. Such a header fails with `MailErrorCodes.InvalidHeader`.

## Signing in with OAuth2

Microsoft 365 and Google no longer accept a plain password for most mailboxes. Set `Authentication` to `OAuth2` and give the token settings:

```json
"imap": {
  "host": "outlook.office365.com",
  "username": "inbox@contoso.com",
  "authentication": "OAuth2",
  "oAuth2": {
    "tokenEndpoint": "https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token",
    "clientId": "…",
    "clientSecret": "…",
    "scope": "https://outlook.office365.com/.default"
  }
}
```

With a `refreshToken` the refresh-token grant is used, without one client credentials. The provider caches each token until shortly before it expires; `Invalidate()` drops the cached one. When the server issues a new refresh token, `OAuth2TokenProvider.RefreshTokenChanged` fires: store it, or the configured one may stop working after a restart.

```csharp
if (mail.Imap.TokenProvider is OAuth2TokenProvider provider)
    provider.RefreshTokenChanged += token => SaveSecret(token);
```

To obtain tokens another way (MSAL, Google libraries), implement `IMailTokenProvider` and assign it to the service's `TokenProvider`. A service replaced by a config change needs it assigned again. The app registration and its consent are set up at the provider; this library only exchanges and uses the tokens.

## Certificates

Server certificates are verified by default. For a self-signed or private server, pin its SHA-256 fingerprint in `Tls.PinnedCertificateSha256` instead of turning verification off. When a fingerprint is listed, only a listed certificate is accepted.

## Several accounts

```json
"accounts": {
  "support": {
    "smtp": { "host": "smtp.example.com", "username": "support@example.com", "password": "…" },
    "imap": { "host": "imap.example.com", "username": "support@example.com", "password": "…" },
    "defaultFromEmail": "support@example.com"
  }
}
```

```csharp
var message = mail.CreateMessage("support").To(address).Subject("…").TextBody("…").Build();
await mail.GetSmtp("support").SendAsync(message);
var inbox = await mail.GetImap("support").FetchMessagesAsync("INBOX", 0, 20);
```

The top-level `Smtp`, `Imap` and `Pop3` are the default account. Account names ignore case; asking for a missing account or protocol throws `InvalidOperationException`.

## Configuration

`config.mail.json` (section `mail`) is written with defaults on first run. The `Imap` section is optional — omit it to disable IMAP entirely (see [Receiving & Templates](receiving-templates.md) for the IMAP keys).

```json
{
  "enabled": true,
  "smtp": {
    "host": "smtp.example.com",
    "port": 587,
    "username": "noreply@example.com",
    "password": "your-password-or-app-password",
    "securityMode": "StartTls",
    "timeoutSeconds": 30
  },
  "defaultFromEmail": "noreply@example.com",
  "defaultFromName": "My App",
  "templateDirectory": "templates"
}
```

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Enabled` | `bool` | `true` | Master switch; when `false` the services aren't created and the health check reports *disabled*. |
| `Smtp.Host` | `string` | `smtp.example.com` | SMTP server hostname. |
| `Smtp.Port` | `int` | `587` | SMTP server port. |
| `Smtp.Username` | `string` | `""` | SMTP username. |
| `Smtp.Password` | `string` | `""` | SMTP password (use an app password where the provider requires it). |
| `Smtp.SecurityMode` | `MailSecurityMode` | `StartTls` | `None`, `StartTls` (STARTTLS, port 587), or `SslTls` (implicit TLS, port 465). Any other value is a configuration error (no fallback to opportunistic TLS). |
| `Smtp.TimeoutSeconds` | `int` | `30` | SMTP connect/operation timeout in seconds. |
| `Smtp.AttachmentBaseDirectory` | `string?` | `null` | When set (fully qualified), attachments must be files inside it. |
| `Smtp.Authentication` / `Smtp.OAuth2` | | `Password` / `null` | See [Signing in with OAuth2](#signing-in-with-oauth2). |
| `Smtp.Tls` | | verify | `PinnedCertificateSha256`, `AllowInvalidCertificate`, `CheckCertificateRevocation` (`true`), `ClientCertificatePath`, `ClientCertificatePassword`. |
| `Smtp.Dkim` | | `null` | `Domain`, `Selector`, `PrivateKeyPath`. |
| `Accounts` | | `{}` | See [Several accounts](#several-accounts). |
| `DefaultFromEmail` | `string?` | `null` | Fallback sender address when a message built with `CreateMessage()` / `SendTemplatedAsync` omits `From`. Must be a valid address. |
| `DefaultFromName` | `string?` | `null` | Fallback sender display name, used with `DefaultFromEmail`. |
| `TemplateDirectory` | `string` | `templates` | Template folder; relative to the library data dir unless an absolute path is given. |

### Changing config while running

`config.mail.json` applies live when changed through `Libraries.UpdateConfigAsync`, `Libraries.ReloadConfigAsync`, or the config file watcher. Only what changed is rebuilt:

- **SMTP settings**: `mail.Smtp` is replaced. Every send opens its own connection, so sends already running finish on the old settings.
- **Template directory**: `mail.TemplateProvider` and `mail.TemplateEngine` are replaced.
- **IMAP settings** (added, changed or removed): `mail.Imap` is replaced and the old connection is closed. Re-read `mail.Imap` — don't keep the old instance — and call `StartIdleAsync` again if you were idling.
- **POP3 settings and accounts**: only the changed ones are rebuilt, in the same way.
- **`enabled`**: can be switched either way.

Other settings (default sender, ...) are read when used and need nothing rebuilt. A configuration that fails validation is logged and ignored; the services keep the last valid one.

## Health check

`HealthCheckAsync()` reports the configured endpoints.

```csharp
HealthStatus status = await mail.HealthCheckAsync();
// status.Status : Healthy | Degraded | Unhealthy
```

- *Healthy* — the SMTP host is configured (and IMAP, when present).
- *Degraded* — the SMTP host is missing.
- *Unhealthy* — the library failed to initialise.
- *Healthy ("disabled")* — `Enabled` is `false`.

## Results & error codes reference

| Operation | Returns |
|-----------|---------|
| `SmtpService.SendAsync`, `MailLibrary.SendTemplatedAsync` | `Result<MailSendReceipt>` |
| `SmtpService.SendManyAsync` | `IReadOnlyList<Result<MailSendReceipt>>` |
| IMAP operations without data, `SaveTemplateAsync` | `Result` |
| Data-returning operations (fetch, search, list, load, render) | `Result<T>` |

```csharp
public sealed record MailSendReceipt(string? MessageId, DateTime SentAtUtc);
```

`Result` / `Result<T>` are the CodeLogic 5 unions, so a `switch` over one is checked for exhaustiveness. Members: `IsSuccess`, `IsFailure`, `Value`, `Error`, plus `Map` / `MapAsync`, `Bind` / `BindAsync`, `Match`, `OnSuccess`, `OnFailure`, `ValueOrDefault`, `ValueOrThrow` (`ThrowIfFailure` on `Result`). None of the mail operations throw for the expected failure paths.

Every failure is an `Error` whose `Code` is a `MailErrorCodes` constant, and each code always comes with the same kind:

| `MailErrorCodes` constant | Code | `Error` kind |
|---|---|---|
| `InvalidRecipient` | `mail.invalid_recipient` | `ValidationError` |
| `InvalidSender` | `mail.invalid_sender` | `ValidationError` |
| `InvalidSubject` | `mail.invalid_subject` | `ValidationError` |
| `InvalidBody` | `mail.invalid_body` | `ValidationError` |
| `InvalidHeader` | `mail.invalid_header` | `ValidationError` |
| `TemplateNotFound` | `mail.template_not_found` | `NotFoundError` |
| `InvalidTemplateId` | `mail.invalid_template_id` | `ValidationError` |
| `TemplateRenderingFailed` | `mail.template_rendering_failed` | `InternalError` |
| `SmtpConfigInvalid` | `mail.smtp_config_invalid` | `ValidationError` |
| `SmtpAuthenticationFailed` | `mail.smtp_authentication_failed` | `UnauthorizedError` |
| `SmtpTimeout` | `mail.smtp_timeout` | `TimeoutError` |
| `SmtpConnectionFailed` | `mail.smtp_connection_failed` | `UnavailableError` |
| `SmtpRejected` | `mail.smtp_rejected` | `ValidationError` (a permanent 5xx refusal; `Details` has the SMTP status) |
| `SmtpTemporaryFailure` | `mail.smtp_temporary_failure` | `UnavailableError` (a 4xx refusal: retry later) |
| `SmtpError` | `mail.smtp_error` | `InternalError` |
| `AttachmentNotFound` | `mail.attachment_not_found` | `NotFoundError` |
| `InvalidAttachment` | `mail.invalid_attachment` | `ValidationError` |
| `ImapConfigInvalid` | `mail.imap_config_invalid` | `ValidationError` |
| `ImapAuthenticationFailed` | `mail.imap_authentication_failed` | `UnauthorizedError` |
| `ImapTimeout` | `mail.imap_timeout` | `TimeoutError` |
| `ImapConnectionFailed` | `mail.imap_connection_failed` | `UnavailableError` |
| `ImapError` | `mail.imap_error` | `InternalError` |
| `ImapRejected` | `mail.imap_rejected` | `ValidationError` (`Details` has the IMAP response) |
| `FolderNotFound` | `mail.folder_not_found` | `NotFoundError` |
| `MessageNotFound` | `mail.message_not_found` | `NotFoundError` |
| `UidValidityChanged` | `mail.uid_validity_changed` | `ConflictError` |
| `OAuth2Failed` | `mail.oauth2_failed` | `UnauthorizedError` |
| `OAuth2Unavailable` | `mail.oauth2_unavailable` | `UnavailableError` |
| `MessageTooLarge` | `mail.message_too_large` | `ValidationError` |
| `InvalidMessage` | `mail.invalid_message` | `ValidationError` |
| `NotABounce` | `mail.not_a_bounce` | `NotFoundError` |
| `InvalidCalendar` | `mail.invalid_calendar` | `ValidationError` |
| `ProtectionFailed` | `mail.protection_failed` | `ValidationError` |
| `Pop3ConfigInvalid` | `mail.pop3_config_invalid` | `ValidationError` |
| `Pop3AuthenticationFailed` | `mail.pop3_authentication_failed` | `UnauthorizedError` |
| `Pop3Timeout` | `mail.pop3_timeout` | `TimeoutError` |
| `Pop3ConnectionFailed` | `mail.pop3_connection_failed` | `UnavailableError` |
| `Pop3Rejected` | `mail.pop3_rejected` | `ValidationError` |
| `Pop3Error` | `mail.pop3_error` | `InternalError` |
| `Cancelled` | `mail.cancelled` | `UnavailableError` |
| `Unknown` | `mail.unknown` | `InternalError` |

For an unexpected exception (`mail.unknown`, `mail.smtp_error`, `mail.imap_error`, `mail.template_rendering_failed`) the `Message` is a fixed description of what failed and `Details` is the exception's type name; the exception text, which can name files, hosts or protocol state, is written to the log only. Server answers (`mail.smtp_rejected`, `mail.imap_rejected`) keep the server's text.

## Upgrading from 4.x

`MailResult`, `MailResult<T>` and the `MailError` enum are gone. Replace `result.Error == MailError.X` with `result.Error?.Code == MailErrorCodes.X` (or match on the kind), `result.ErrorMessage` with `result.Error?.Message`, and `result.MessageId` with `result.Value?.MessageId`:

```csharp
// 4.x
MailResult r = await mail.Smtp.SendAsync(message);
if (!r.IsSuccess) log.Warn($"{r.Error}: {r.ErrorMessage}");
else              log.Info($"sent {r.MessageId}");

// 5.0
Result<MailSendReceipt> r = await mail.Smtp.SendAsync(message);
if (r.IsFailure) log.Warn($"{r.Error!.Code}: {r.Error.Message}");
else             log.Info($"sent {r.Value!.MessageId}");
```

The full old → new mapping, with every code, is in `CL.Mail/CHANGELOG.md`.

## See also

- [Receiving & Templates](receiving-templates.md) — IMAP, IDLE, and the template engine.
- [Getting Started](../../getting-started.md) — load, configure, and use any `CL.*` library.
- [API Reference](../../api/index.md) — generated type/member documentation.
- [Package on NuGet](https://www.nuget.org/packages/CodeLogic.Mail)
