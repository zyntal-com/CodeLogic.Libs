# Receiving & Templates

> IMAP mailbox access — folders, fetch, sync, search, storage, flags, and RFC 2177 IDLE — POP3, raw messages, and the JSON template engine.

This page covers the IMAP side of `CL.Mail` and its template system. For loading, sending, and the `Result` / `MailErrorCodes` model, see the **[Overview & Sending](index.md)** page.

## IMAP access

IMAP is available through `mail.Imap` when the `Imap` section is configured. Guard access with `mail.HasImap` — reading `Imap` when no section is present throws.

```csharp
if (!mail.HasImap)
    return;   // IMAP not configured

var connect = await mail.Imap.ConnectAsync();
if (connect.IsFailure)
    Console.WriteLine($"IMAP connect failed ({connect.Error!.Code}): {connect.Error.Message}");
```

Connections open on demand for the read/search/manipulate operations, so an explicit `ConnectAsync` is optional except when you want to surface connection errors up front or before starting IDLE. Calling `ConnectAsync` again closes and replaces the current connection. `DisconnectAsync()` closes the connection.

The service uses one IMAP connection and serializes calls on it, so it can be shared between threads; calls run one at a time. While IDLE is running, a call ends the IDLE command, runs, and IDLE resumes.

Failures map to the matching kind: `ImapConnectionFailed` (`UnavailableError`) for an unreachable server, dropped connection or TLS failure, `ImapAuthenticationFailed`, `ImapTimeout`, `FolderNotFound` / `MessageNotFound` (`NotFoundError`), `ImapRejected` (`ValidationError`) when the server answers `NO`/`BAD` (for example creating a folder that exists), `Cancelled`, and `ImapError` (`InternalError`) for anything else.

### Folders

```csharp
Result<IReadOnlyList<MailFolder>> folders = await mail.Imap.ListFoldersAsync();
foreach (var f in folders.Value!)
    Console.WriteLine($"{f.FullName}: {f.MessageCount} ({f.UnreadCount} unread)");

await mail.Imap.CreateFolderAsync("Projects");
await mail.Imap.RenameFolderAsync("Projects", "Active Projects");
await mail.Imap.DeleteFolderAsync("Active Projects");
```

`ListFoldersAsync` returns every folder of the account, at any depth, whether or not it is subscribed; `FullName` is the path to pass to the other calls. A folder that only holds folders has `CanSelect = false`. Shared and public folders are not listed. It asks the server for each folder's counters, one round trip per folder.

### Fetch & page messages

`FetchMessagesAsync` returns a page of messages **newest first**. Pass `includeBody: false` (the default) for fast envelope-only listing; set it to `true` to pull bodies. `GetMessageAsync` retrieves a single message by UID with full body and attachment content.

```csharp
var page = await mail.Imap.FetchMessagesAsync(
    folder: "INBOX", offset: 0, count: 20, includeBody: false);

foreach (var msg in page.Value!)
{
    Console.WriteLine($"From:    {msg.FromName} <{msg.From}>");
    Console.WriteLine($"Subject: {msg.Subject}");
}

// Full message — body + attachment bytes — by UID:
var one = await mail.Imap.GetMessageAsync("INBOX", uid);
if (one.IsSuccess)
{
    foreach (var att in one.Value!.Attachments)
        Console.WriteLine(att.TooLarge
            ? $"{att.FileName} ({att.Size} bytes): above Imap.MaxAttachmentBytes, content not loaded"
            : $"{att.FileName} ({att.Size} bytes, {att.ContentType})");
}
```

`GetMessageAsync` fetches individual MIME sections, never the complete message. `Imap.MaxAttachmentBytes` limits each decoded attachment (25 MiB by default), `MaxBodyBytes` limits each text/HTML body (1 MiB), `MaxMessageBytes` limits their combined decoded bytes (32 MiB), and `MaxAttachments` limits returned descriptors (100). Wire reads are limited independently, even if BODYSTRUCTURE lies about the size. Oversized content is omitted with `TooLarge = true`; `ContentTruncated` on the message also reports omitted bodies/descriptors. `Size` is zero when decoding was skipped and otherwise the decoded size observed; `EncodedSize` is the server's untrusted encoded length. `FetchMessagesAsync` / `SearchAsync` fetch bodies only when requested and return attachment descriptors without fetching their content.

### Threading and automatic mail

Every fetched or found message carries `InReplyTo`, `References` and `Headers`, also without its body. The server is asked for those header fields only, not the whole header block.

`Headers` holds `Auto-Submitted`, `Precedence`, `X-Auto-Response-Suppress`, `Authentication-Results`, `List-Id` and `Return-Path` when the message has them, under those names (lookups ignore case). A repeated header gives its first (topmost) value; values are unfolded, trimmed and cut to 2000 characters. `InReplyTo` is the first ID of the In-Reply-To header, read from the header itself when the server leaves it out of the IMAP envelope. `References` above 8000 characters keeps the thread root and the latest IDs.

A sender can write any of these headers. Trust `Authentication-Results` only when your receiving server adds it: check that the value starts with that server's name.

### Fetch one attachment on demand

Use the descriptor's `PartSpecifier` to request just one attachment after listing the message:

```csharp
var result = await mail.Imap.GetAttachmentAsync("INBOX", message.Uid, attachment.PartSpecifier!, cancellationToken);
if (result.IsFailure) return;
var downloaded = result.Value!;
if (!downloaded.TooLarge && downloaded.Content is { } bytes)
    await destination.WriteAsync(bytes, cancellationToken);
```

This method applies the smaller of the attachment and message budgets, plus a wire limit. It never fetches sibling attachments.
The budgets bound retained decoded bytes, not exact process working set: MIME parsing, wire buffers and strings have overhead.

### Search

`SearchAsync` ANDs all supplied criteria together. `ImapSearchCriteria.All()` and `.Unread()` cover the common cases; the rest are optional fields. Results default to a `maxResults` of 50.

```csharp
var hits = await mail.Imap.SearchAsync(
    folder: "INBOX",
    criteria: new ImapSearchCriteria
    {
        From     = "client@bigcorp.com",
        NotFlags = MessageFlags.Seen,            // unread only
        Since    = DateTime.UtcNow.AddDays(-7)
    },
    includeBody: false,
    maxResults: 50);
```

Further criteria: `MessageId` (find a message by its ID), `Headers` (a header contains a text) and `Skip` (skip the newest matches, for paging).

```csharp
var page2 = await mail.Imap.SearchAsync("INBOX", new ImapSearchCriteria
{
    Headers = { ["X-Ticket"] = "4711" },
    Skip = 50
});
```

### Manipulate

```csharp
await mail.Imap.MoveMessageAsync("INBOX", uid, "INBOX/Archive");
await mail.Imap.CopyMessageAsync("INBOX", uid, "INBOX/Backup");
await mail.Imap.DeleteMessageAsync("INBOX", uid);   // permanent; other messages marked \Deleted stay

// Several at once, in one command each:
var moved = await mail.Imap.MoveMessagesAsync("INBOX", uids, "Archive");   // old UID -> new UID
await mail.Imap.CopyMessagesAsync("INBOX", uids, "Backup");
await mail.Imap.SetMessagesFlagsAsync("INBOX", uids, MessageFlags.Seen);
await mail.Imap.DeleteMessagesAsync("INBOX", uids);
```

The UID maps are empty when the server has no UIDPLUS extension.

### Sync by UID

A UID stays with its message while the folder's `UidValidity` is unchanged, so storing both lets a poller read each message once:

```csharp
var page = await mail.Imap.FetchMessagesAfterAsync("INBOX", lastUid, uidValidity, maxCount: 100, includeBody: true);
if (page.Error?.Code == MailErrorCodes.UidValidityChanged)
    (lastUid, uidValidity) = (0, null);              // the folder was recreated: start over
else if (page.IsSuccess)
{
    foreach (var message in page.Value!.Messages) { /* oldest first */ }
    (lastUid, uidValidity) = (page.Value.LastUid, page.Value.UidValidity);
    // page.Value.HasMore: call again
}
```

`GetFolderStatusAsync(folder)` returns `UidValidity`, `UidNext` and the message and unread counts.

### Raw messages, Sent and Drafts

```csharp
await using (var file = File.Create(path))
    await mail.Imap.DownloadMessageAsync("INBOX", uid, file);          // .eml, stays unread

var sent = await mail.Imap.GetSpecialFolderAsync(MailSpecialFolder.Sent);
await mail.Imap.AppendAsync(sent.Value!.FullName, message);             // a composed message
await mail.Imap.AppendAsync("Drafts", draft, MessageFlags.Draft);       // may still lack recipients
await mail.Imap.AppendRawAsync("Archive", emlStream);                   // a raw one
```

`GetSpecialFolderAsync` finds `Sent`, `Drafts`, `Trash`, `Junk` or `Archive`: the folder the server declares for it, else one with a usual name. `AppendAsync` builds a new message, with `MailMessage.MessageId` or else a new Message-ID; to file exactly what was sent, use [`SendAndSaveAsync`](index.md#many-messages-and-a-copy-in-sent).

### Flags

`SetMessageFlagsAsync` adds (`add: true`, the default) or removes (`add: false`) one or more `MessageFlags`.

```csharp
// Mark read:
await mail.Imap.SetMessageFlagsAsync("INBOX", uid, MessageFlags.Seen, add: true);

// Star + mark answered in one call (flags are [Flags]):
await mail.Imap.SetMessageFlagsAsync("INBOX", uid,
    MessageFlags.Flagged | MessageFlags.Answered, add: true);

// Un-read:
await mail.Imap.SetMessageFlagsAsync("INBOX", uid, MessageFlags.Seen, add: false);
```

### IDLE push (RFC 2177)

When the server advertises IDLE, `StartIdleAsync` monitors a folder on a background loop and raises `NewMailReceived` when new messages arrive. The connection auto-refreshes every `IdleRefreshMinutes` (RFC 2177 recommends staying under 29). After a dropped connection the loop reconnects and re-opens the folder on the new connection, and messages that arrived meanwhile are reported. `NewMailReceived` is raised outside the connection lock, so a handler may call the service. IDLE also stops automatically when the library stops or the service is disposed.

```csharp
mail.Imap.NewMailReceived += async (_, e) =>
{
    foreach (var uid in e.NewUids)
        await mail.Imap.GetMessageAsync(e.FolderName, uid);
};

await mail.Imap.StartIdleAsync("INBOX");
// ... later ...
mail.Imap.StopIdle();
```

Mail that arrives while nothing is connected is not reported after a restart: catch up with [`FetchMessagesAfterAsync`](#sync-by-uid) first.

Set `Imap.EnableIdle` to `true` in configuration to allow IDLE: while it is `false`, `StartIdleAsync` fails with `MailErrorCodes.ImapConfigInvalid` (`ValidationError`). It returns `MailErrorCodes.ImapError` if the server does not advertise the capability.

## IMAP models

```csharp
public sealed record ReceivedMessage
{
    public string? MessageId { get; init; }
    public string? InReplyTo { get; init; }       // without angle brackets, like MessageId
    public string? References { get; init; }      // "<a@x> <b@x>", oldest first
    public IReadOnlyDictionary<string, string> Headers { get; init; }   // allow-list only, never null
    public uint Uid { get; init; }
    public string? From { get; init; }
    public string? FromName { get; init; }
    public IReadOnlyList<string> To { get; init; }
    public IReadOnlyList<string> Cc { get; init; }
    public IReadOnlyList<MailContact> ToRecipients { get; init; }  // with display names
    public IReadOnlyList<MailContact> CcRecipients { get; init; }
    public IReadOnlyList<MailContact> ReplyTo { get; init; }
    public uint UidValidity { get; init; }
    public IReadOnlyList<ReceivedAttachment> InlineParts { get; init; }  // cid: images and other body parts
    public string? Subject { get; init; }
    public string? TextBody { get; init; }
    public string? HtmlBody { get; init; }
    public DateTimeOffset Date { get; init; }
    public MessageFlags Flags { get; init; }
    public string? Folder { get; init; }
    public IReadOnlyList<ReceivedAttachment> Attachments { get; init; }
    public bool ContentTruncated { get; init; }   // a body, attachment or descriptor was omitted by a budget
}

public sealed record ReceivedAttachment
{
    public string? FileName { get; init; }
    public string? ContentType { get; init; }
    public long Size { get; init; }         // decoded size (GetMessageAsync), also when TooLarge
    public byte[]? Content { get; init; }   // populated by GetMessageAsync; null when TooLarge
    public bool TooLarge { get; init; }     // omitted due to a wire, attachment or aggregate budget
    public string? PartSpecifier { get; init; }
    public long EncodedSize { get; init; }
    public string? ContentId { get; init; }  // without angle brackets
    public bool IsInline { get; init; }
}

public sealed record MailFolder
{
    public string Name { get; init; }
    public string FullName { get; init; }
    public int MessageCount { get; init; }
    public int UnreadCount { get; init; }
    public bool CanSelect { get; init; }
    public uint UidValidity { get; init; }
    public uint UidNext { get; init; }
    public MailSpecialFolder? SpecialUse { get; init; }
}

[Flags]
public enum MessageFlags
{
    None = 0, Seen = 1, Flagged = 2, Answered = 4, Deleted = 8, Draft = 16
}
```

`ImapSearchCriteria` is a plain class — set only the fields you need:

```csharp
public sealed class ImapSearchCriteria
{
    public string? Subject { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public string? Body { get; set; }
    public DateTime? Since { get; set; }
    public DateTime? Before { get; set; }
    public MessageFlags? HasFlags { get; set; }
    public MessageFlags? NotFlags { get; set; }
    public bool IncludeDeleted { get; set; } = false;
    public string? MessageId { get; set; }
    public Dictionary<string, string> Headers { get; set; }
    public int Skip { get; set; }

    public static ImapSearchCriteria All();      // match everything
    public static ImapSearchCriteria Unread();   // NotFlags = Seen
}
```

`NewMailEventArgs` carries `FolderName`, `MessageCount`, `UidValidity` and `NewUids`.

### IMAP service methods

| Method | Returns |
|--------|---------|
| `ConnectAsync(ct)` | `Result` |
| `DisconnectAsync(ct)` | `Result` |
| `ListFoldersAsync(ct)` | `Result<IReadOnlyList<MailFolder>>` |
| `CreateFolderAsync(name, ct)` | `Result` |
| `RenameFolderAsync(oldName, newName, ct)` | `Result` |
| `DeleteFolderAsync(fullName, ct)` | `Result` |
| `FetchMessagesAsync(folder, offset, count, includeBody = false, ct)` | `Result<IReadOnlyList<ReceivedMessage>>` |
| `GetMessageAsync(folder, uid, ct)` | `Result<ReceivedMessage>` |
| `GetAttachmentAsync(folder, uid, partSpecifier, ct)` | `Result<ReceivedAttachment>` |
| `SearchAsync(folder, criteria, includeBody = false, maxResults = 50, ct)` | `Result<IReadOnlyList<ReceivedMessage>>` |
| `MoveMessageAsync(source, uid, destination, ct)` | `Result` |
| `CopyMessageAsync(source, uid, destination, ct)` | `Result` |
| `DeleteMessageAsync(folder, uid, ct)` | `Result` |
| `SetMessageFlagsAsync(folder, uid, flags, add = true, ct)` | `Result` |
| `MoveMessagesAsync` / `CopyMessagesAsync(source, uids, destination, ct)` | `Result<IReadOnlyDictionary<uint, uint>>` |
| `DeleteMessagesAsync(folder, uids, ct)` | `Result<int>` |
| `SetMessagesFlagsAsync(folder, uids, flags, add = true, ct)` | `Result<int>` |
| `GetFolderStatusAsync(folder, ct)` | `Result<MailFolderStatus>` |
| `FetchMessagesAfterAsync(folder, afterUid, uidValidity, maxCount = 100, includeBody = false, ct)` | `Result<MailFolderPage>` |
| `DownloadMessageAsync(folder, uid, destination, maxBytes, ct)` | `Result<long>` |
| `AppendAsync(folder, message, flags = Seen, ct)` / `AppendRawAsync(folder, eml, flags, ct)` | `Result<MailAppendResult>` |
| `GetSpecialFolderAsync(kind, ct)` | `Result<MailFolder>` |
| `StartIdleAsync(folder, ct)` | `Result` |
| `StopIdle()` | `void` |

## POP3

Add a `Pop3` section and use `mail.Pop3`, for servers without IMAP. POP3 has one mailbox, no folders or flags, and reading does not delete.

```csharp
var list = await mail.Pop3.ListMessagesAsync();            // Pop3MessageInfo: UniqueId (UIDL), Size
foreach (var info in list.Value!.Where(i => !seen.Contains(i.UniqueId)))
{
    var message = await mail.Pop3.GetMessageAsync(info.UniqueId);
    // message.Value! is a Pop3Message: UniqueId and a ReceivedMessage (Uid and Folder unused)
}
await mail.Pop3.DownloadMessageAsync(id, stream);          // raw .eml
await mail.Pop3.DeleteMessagesAsync([id]);
```

Each call is its own session. `Pop3.MaxMessageBytes` (32 MiB) limits what is read. `DeleteMessagesAsync` succeeds only when the server confirms the deletions.

## Raw messages

```csharp
Result<ReceivedMessage> parsed = await MailParser.ParseAsync(emlStream);   // any .eml

Result<MailBounce> bounce = await MailBounceParser.ParseAsync(emlStream);
if (bounce.IsSuccess)
    foreach (var r in bounce.Value!.Recipients.Where(r => r.IsPermanent))
        Disable(r.Address);                  // bounce.Value.OriginalMessageId names what bounced
```

Each `MailBounceRecipient` has `Address`, `Action`, `Status` and `Diagnostic`. `MailBounceParser` reads standard delivery status notifications (RFC 3464); other messages, including free-text bounces, give `mail.not_a_bounce`. Anyone can send a message that looks like a bounce: check `OriginalMessageId` against mail you sent before acting on it. `MailReadLimits` bounds what parsing keeps.

## Secured mail

```csharp
using var raw = new MemoryStream();
await mail.Imap.DownloadMessageAsync("INBOX", uid, raw);
raw.Position = 0;

var opened = await SecureMailReader.OpenAsync(raw, new MailOpenOptions
{
    DecryptionCertificates = [myCertificate],          // S/MIME, with private key
    TrustedCertificates = [theirRoot],
    PgpSecretKeys = [(mySecretKey, passphrase)],
    PgpPublicKeys = [senderPublicKey]
});
```

The result (`OpenedMail`) holds the readable `Message` and `WasEncrypted`, `WasSigned`, `SignatureValid`, `SignerTrusted` and `SignerAddresses`. A valid signature says who signed, not that the signer is the sender: compare `SignerAddresses` with `message.From`. Decrypted PGP content over twice `Limits.MaxMessageBytes` gives `mail.message_too_large`, so a compressed message cannot exhaust memory. Certificate revocation is not checked, and only a signature around the whole content is verified (PGP/MIME and S/MIME, not inline PGP in the text).

## Templates

Templates are JSON files (`{templateId}.json`) in the configured `TemplateDirectory`, served by the built-in `FileMailTemplateProvider`. A template ID is a file name, not a path: only ASCII letters, digits, `-`, `_` and `.`, starting with a letter or digit, at most 128 characters; any other ID fails with `mail.invalid_template_id`. Each has a subject and an optional text and/or HTML body. The `SimpleTemplateEngine` (Name `"Simple"`) substitutes variables and processes conditionals, loops, sections, and layouts.

### Syntax

| Syntax | Meaning |
|--------|---------|
| `{{var}}`, `${var}`, `{var}` | Variable substitution (case-insensitive lookup). HTML-encoded in `HtmlBody` and HTML layouts. |
| `{{{var}}}` | Substitution without encoding, for values that are trusted HTML. |
| `{{#if var}}…{{/if}}` | Conditional block, rendered when `var` is truthy. |
| `{{#if var}}…{{#else}}…{{/if}}` | Conditional with an else branch. |
| `{{#each items}}…{{/each}}` | Loop over a collection; item properties become variables inside the block. |
| `{{#section name}}…{{/section}}` | Named section injected into a layout. |

Unknown placeholders are left untouched. A value is **falsy** when it is `false`, `null`, `0`, an empty string, or the string `"false"`; everything else is truthy.

Loop items work for dictionaries and for plain objects (properties are read via reflection). A template may reference another template's id as its `Layout`; the layout receives the child body as `{{body}}` and each named `{{#section name}}…{{/section}}` as `{{name}}` (inserted as rendered, not encoded again; the text layout gets the text body's sections, the HTML layout the HTML body's).

Values are inserted once: placeholders inside a value are never expanded, so user text such as `${token}` stays literal. Subjects and text bodies are never encoded.

`templates/welcome.json`:

```json
{
  "Id": "welcome",
  "Name": "Welcome Email",
  "Subject": "Welcome, {{name}}!",
  "HtmlBody": "<h1>Welcome, {{name}}!</h1>\n<p>Created on {{date}}.</p>\n{{#if isPremium}}<p>You have <strong>premium</strong> access.</p>{{#else}}<p>Upgrade any time.</p>{{/if}}\n<ul>{{#each items}}<li>{{Name}} — {{Price}}</li>{{/each}}</ul>",
  "TextBody": "Welcome, {{name}}! Activate: {{activationUrl}}"
}
```

### Templated send

`SendTemplatedAsync` loads the template by id, renders it with the supplied variables, and sends. The `configure` callback receives the `MailBuilder` with subject and bodies pre-filled, so you set sender and recipients there.

```csharp
var result = await mail.SendTemplatedAsync(
    templateId: "welcome",
    variables: new Dictionary<string, object?>
    {
        ["name"]          = "Alice",
        ["date"]          = DateTime.UtcNow.ToString("MMMM d, yyyy"),
        ["activationUrl"] = "https://myapp.com/activate?token=abc123",
        ["isPremium"]     = true,
        ["items"]         = new[]
        {
            new { Name = "Pro plan", Price = "$9/mo" },
            new { Name = "Add-on",   Price = "$2/mo" },
        }
    },
    configure: builder => builder
        .From("noreply@example.com", "My App")
        .To("alice@example.com"));
```

### Provider & engine

`IMailTemplateProvider` (impl `FileMailTemplateProvider`) loads, lists, and saves templates; `IMailTemplateEngine` (impl `SimpleTemplateEngine`) renders a `MailTemplate` without sending.

```csharp
// Create + save from code:
var template = MailTemplate.Create(
    id: "welcome",
    subject: "Welcome, {{name}}!",
    htmlBody: "<h1>Welcome, {{name}}!</h1>",
    textBody: "Welcome, {{name}}!");
await mail.TemplateProvider.SaveTemplateAsync(template);

// List available ids:
Result<IReadOnlyList<string>> ids = await mail.TemplateProvider.ListTemplatesAsync();

// Load + render without sending:
var load = await mail.TemplateProvider.LoadTemplateAsync("welcome");
if (load.IsSuccess)
{
    Result<RenderedTemplate> rendered = await mail.TemplateEngine.RenderAsync(
        load.Value!,
        new Dictionary<string, object?> { ["name"] = "Alice" });
    // rendered.Value!.Subject / .HtmlBody / .TextBody
}
```

### Template models

```csharp
public sealed record MailTemplate
{
    public string Id { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string Subject { get; init; }
    public string? TextBody { get; init; }
    public string? HtmlBody { get; init; }
    public string? Layout { get; init; }                 // id of a layout template
    public IReadOnlyList<string> Variables { get; init; }
    public DateTime CreatedAt { get; init; }             // UTC
    public DateTime? ModifiedAt { get; init; }

    public static MailTemplate Create(
        string id, string subject,
        string? textBody = null, string? htmlBody = null,
        string? name = null, IReadOnlyList<string>? variables = null);
}

public sealed record RenderedTemplate
{
    public string Subject { get; init; }
    public string? TextBody { get; init; }
    public string? HtmlBody { get; init; }
}
```

## IMAP configuration

Add the `Imap` section to `config.mail.json` to enable reading. Omit it entirely to disable IMAP (and `mail.HasImap` reports `false`).

```json
{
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
  }
}
```

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Imap.Host` | `string` | `imap.example.com` | IMAP server hostname. |
| `Imap.Port` | `int` | `993` | IMAP server port. |
| `Imap.Username` | `string` | `""` | IMAP username. |
| `Imap.Password` | `string` | `""` | IMAP password (use an app password where required). |
| `Imap.SecurityMode` | `MailSecurityMode` | `SslTls` | `None`, `StartTls`, or `SslTls` (implicit TLS, port 993). Any other value is a configuration error. |
| `Imap.TimeoutSeconds` | `int` | `30` | IMAP connect/operation timeout in seconds. |
| `Imap.EnableIdle` | `bool` | `false` | Allow RFC 2177 IDLE push monitoring; `StartIdleAsync` is refused while `false`. |
| `Imap.IdleRefreshMinutes` | `int` | `25` | IDLE connection refresh interval (1–28; keep under 29). |
| `Imap.MaxMessageBytes` | `int` | `33554432` (32 MiB) | Combined decoded body/attachment budget; 1 to 134217728. |
| `Imap.MaxBodyBytes` | `int` | `1048576` (1 MiB) | Per-body decoded budget; 1 to 16777216. |
| `Imap.MaxAttachments` | `int` | `100` | Maximum returned descriptors; 1 to 1000. |
| `Imap.Authentication` / `Imap.OAuth2` / `Imap.Tls` | | `Password` / `null` / verify | As for SMTP; see [Signing in with OAuth2](index.md#signing-in-with-oauth2). |
| `Imap.MaxAttachmentBytes` | `long` | `26214400` (25 MiB, `ImapConfig.DefaultMaxAttachmentBytes`) | Largest attachment `GetMessageAsync` loads into memory; a bigger one is returned with `TooLarge` and no content. Must be at least 1. |

## See also

- [Overview & Sending](index.md) — loading, `MailBuilder`, SMTP, and the `Result` / `MailErrorCodes` model.
- [Getting Started](../../getting-started.md) — load, configure, and use any `CL.*` library.
- [API Reference](../../api/index.md) — generated type/member documentation.
- [Package on NuGet](https://www.nuget.org/packages/CodeLogic.Mail)

