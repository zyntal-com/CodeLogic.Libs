# CodeLogic.Mail

[![NuGet](https://img.shields.io/nuget/v/CodeLogic.Mail)](https://www.nuget.org/packages/CodeLogic.Mail)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/LICENSE)

> SMTP sending and IMAP/POP3 reading for [CodeLogic 5](https://github.com/zyntal-com/CodeLogic) — with a built-in template engine, attachments, and RFC 2177 IDLE push notifications.

Compose messages with a fluent `MailBuilder`, send them over SMTP, render variable-substitution templates (conditionals, loops, and layouts), and read mailboxes over IMAP (with live IDLE push) or POP3. Built on [MailKit](https://www.nuget.org/packages/MailKit) and [MimeKit](https://www.nuget.org/packages/MimeKit). Every fallible operation returns a CodeLogic `Result` / `Result<T>` whose `Error` has a stable `mail.*` code (see `MailErrorCodes`) instead of throwing on protocol, auth, or timeout errors.

## Install

```bash
dotnet add package CodeLogic.Mail
```

## Quick start

```csharp
using CL.Mail;

await Libraries.LoadAsync<MailLibrary>();
await CodeLogic.ConfigureAsync();
await CodeLogic.StartAsync();

var mail = Libraries.Get<MailLibrary>();

// Compose with the fluent builder and send via SMTP.
var message = mail.CreateMessage()
    .From("noreply@example.com", "My App")
    .To("user@example.com")
    .Subject("Welcome!")
    .HtmlBody("<h1>Hello</h1><p>Welcome aboard.</p>")
    .TextBody("Hello — welcome aboard.")
    .Build();

Result<MailSendReceipt> result = await mail.Smtp.SendAsync(message);
if (result.IsFailure)
    Console.WriteLine($"Send failed ({result.Error!.Code}): {result.Error.Message}");
else
    Console.WriteLine($"Sent, Message-ID {result.Value!.MessageId}");
```

## Features

- **Sending** — text/HTML bodies, CC/BCC, attachments from files, bytes or streams, inline images, custom headers, a caller-chosen `Message-Id`, priority, calendar invitations, replies and forwards. One connection per send, or one for a batch (`SendManyAsync`). `SendAndSaveAsync` also files a copy in Sent.
- **Fluent `MailBuilder`** — `mail.CreateMessage()` composes an immutable `MailMessage`; `Build()` throws if sender, recipients, subject, or a body are missing.
- **Template engine** — JSON-backed templates with `{{var}}` / `${var}` / `{var}` substitution (HTML-encoded in HTML bodies; `{{{var}}}` for trusted HTML), `{{#if}}…{{#else}}…{{/if}}` conditionals, `{{#each}}…{{/each}}` loops, and `{{#section}}` / layout composition. Values are inserted once: placeholders inside a value are never expanded. `SendTemplatedAsync` renders and sends in one call.
- **IMAP** — folders (including Sent, Drafts, Trash, Junk), fetch, page, search, sync by UID, attachments within size budgets, raw `.eml` download and upload, bulk move/copy/delete/flag.
- **IMAP IDLE** — push notifications with the new UIDs via `StartIdleAsync` and `NewMailReceived`.
- **POP3** — list, read, download and delete.
- **Security** — OAuth2 sign-in (Microsoft 365, Google), certificate pinning and client certificates, DKIM signing, S/MIME and PGP.
- **Raw mail** — parse `.eml`, read bounce reports, decrypt and verify.
- **Several accounts** — named mailboxes next to the default one.
- **Result-based errors** — operations return CodeLogic `Result` / `Result<T>`. Failures are `Error` kinds (`ValidationError`, `NotFoundError`, `UnauthorizedError`, `TimeoutError`, `UnavailableError`, `ConflictError`, `InternalError`) with a `MailErrorCodes` code. An unexpected exception gives a generic message (`Details` = exception type); the exception goes to the log. Upgrading from 4.x: see the [changelog](CHANGELOG.md).

## Replying, syncing, filing

```csharp
// Read what arrived since last time, oldest first. Store LastUid and UidValidity.
var page = await mail.Imap.FetchMessagesAfterAsync("INBOX", lastUid, uidValidity, includeBody: true);

foreach (var message in page.Value!.Messages)
{
    var reply = mail.CreateMessage()
        .ReplyingTo(message)                       // recipients, "Re:" subject, threading headers
        .TextBody("Thanks, we are on it.\n\n" + MailBuilder.Quote(message))
        .Build();
    await mail.SendAndSaveAsync(reply);            // sends, then stores the copy in Sent
}
```

## Received messages

`FetchMessagesAsync`, `SearchAsync` and `GetMessageAsync` return `ReceivedMessage` records. Besides sender, recipients, subject, date, flags, bodies and attachments, each carries what is needed to thread replies and to filter automatic mail, also when the body is not fetched:

| Property | Content |
|----------|---------|
| `MessageId` | The message's own ID, without angle brackets. |
| `InReplyTo` | `string?`: the ID it replies to, without angle brackets (the first, if there are several). |
| `References` | `string?`: the thread's IDs, oldest first, as `<a@x> <b@x>`. Above 8000 characters the first and the latest are kept. |
| `Headers` | `IReadOnlyDictionary<string, string>`, never `null`: the headers listed below that the message has. Name lookups ignore case. |

`Headers` is limited to `Auto-Submitted`, `Precedence`, `X-Auto-Response-Suppress`, `Authentication-Results`, `List-Id` and `Return-Path`. A repeated header gives its first (topmost) value; values are unfolded, trimmed and cut to 2000 characters.

A sender can write any of these headers. Trust `Authentication-Results` only when your receiving server adds it: check that the value starts with that server's name.

```csharp
var automatic = message.Headers.TryGetValue("Auto-Submitted", out var submitted)
    && !submitted.Equals("no", StringComparison.OrdinalIgnoreCase);
```

## Configuration

Auto-generated on first run as `config.mail.json`. The `Imap`, `Pop3` and `Accounts` sections are optional.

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
  "imap": {
    "host": "imap.example.com",
    "port": 993,
    "username": "inbox@example.com",
    "password": "your-password-or-app-password",
    "securityMode": "SslTls",
    "timeoutSeconds": 30,
    "enableIdle": false,
    "idleRefreshMinutes": 25,
    "maxAttachmentBytes": 26214400
  },
  "defaultFromEmail": "noreply@example.com",
  "defaultFromName": "My App",
  "templateDirectory": "templates"
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Master switch; when `false` the services aren't created and health reports *disabled*. |
| `Smtp.Host` / `Smtp.Port` | `smtp.example.com` / `587` | SMTP server and port. |
| `Smtp.Username` / `Smtp.Password` | `""` | SMTP credentials (use an app password where required). |
| `Smtp.SecurityMode` | `StartTls` | `None`, `StartTls` (STARTTLS, port 587), or `SslTls` (implicit TLS, port 465); any other value is a config error. |
| `Smtp.TimeoutSeconds` | `30` | SMTP connect/operation timeout. |
| `Smtp.AttachmentBaseDirectory` | `null` | When set, attachments must be files inside this directory. |
| `Imap` | `null` | Optional; omit the whole section to disable IMAP. |
| `Imap.SecurityMode` | `SslTls` | `None`, `StartTls`, or `SslTls` (implicit TLS, port 993). |
| `Imap.EnableIdle` | `false` | Allow RFC 2177 IDLE push monitoring (`StartIdleAsync` is refused while `false`). |
| `Imap.IdleRefreshMinutes` | `25` | IDLE connection refresh interval (1–28; keep under 29). |
| `Imap.MaxAttachmentBytes` | `26214400` (25 MiB) | Largest attachment `GetMessageAsync` loads into memory; a bigger one is returned with `TooLarge` and no content. |
| `Imap.MaxMessageBytes` | `33554432` (32 MiB) | Combined decoded body and attachment bytes for one message fetch (1–134217728). |
| `Imap.MaxBodyBytes` | `1048576` (1 MiB) | Decoded bytes of one text or HTML body (1–16777216). |
| `Imap.MaxAttachments` | `100` | Attachment descriptors returned per message (1–1000). |
| `Smtp` / `Imap` / `Pop3` `.Authentication` | `Password` | `Password` or `OAuth2`. |
| `….OAuth2` | `null` | `TokenEndpoint`, `ClientId`, `ClientSecret`, `RefreshToken`, `Scope`. Without a refresh token the client-credentials grant is used. |
| `….Tls` | verify | `PinnedCertificateSha256`, `AllowInvalidCertificate`, `CheckCertificateRevocation` (`true`), `ClientCertificatePath`, `ClientCertificatePassword`. |
| `Smtp.Dkim` | `null` | `Domain`, `Selector`, `PrivateKeyPath` (RSA, PEM). |
| `Pop3` | `null` | `Host`, `Port` (995), `Username`, `Password`, `SecurityMode` (`SslTls`), `TimeoutSeconds`, `MaxMessageBytes` (32 MiB). |
| `Accounts` | `{}` | Further mailboxes by name, each with `Smtp`, `Imap`, `Pop3`, `DefaultFromEmail`, `DefaultFromName`. |
| `DefaultFromEmail` / `DefaultFromName` | `null` | Fallback sender when a message from `CreateMessage()` / `SendTemplatedAsync` omits `From`. |
| `TemplateDirectory` | `templates` | Template folder; relative to the library data dir unless absolute. |

### Changing config while running

`config.mail.json` applies live when changed through `Libraries.UpdateConfigAsync`, `Libraries.ReloadConfigAsync`, or the config file watcher. Only what changed is rebuilt:

- **SMTP settings**: `mail.Smtp` is replaced. Every send opens its own connection, so sends already running finish on the old settings.
- **Template directory**: `mail.TemplateProvider` and `mail.TemplateEngine` are replaced.
- **IMAP settings** (added, changed or removed): `mail.Imap` is replaced and the old connection is closed. Re-read `mail.Imap` — don't keep the old instance — and call `StartIdleAsync` again if you were idling.
- **POP3 settings and accounts**: only the changed ones are rebuilt, in the same way.
- **`enabled`**: can be switched either way.

Other settings (default sender, ...) are read when used and need nothing rebuilt.

## Documentation

Full guide: **[CL.Mail documentation](https://zyntal-com.github.io/CodeLogic.Libs/libs/mail/index.html)**. IMAP, POP3, IDLE, receive limits and templates: [Receiving & Templates](https://zyntal-com.github.io/CodeLogic.Libs/libs/mail/receiving-templates.html).

## Requirements

- [CodeLogic 5.0+](https://github.com/zyntal-com/CodeLogic) · .NET 11
- MailKit 5.1.0 · MimeKit 5.1.0

## License

MIT — see [LICENSE](https://github.com/zyntal-com/CodeLogic.Libs/blob/main/LICENSE).
