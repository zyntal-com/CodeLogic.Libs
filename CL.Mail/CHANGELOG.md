# CL.Mail — Changelog

All notable changes to **CodeLogic.Mail** are documented here. Versions follow
[Semantic Versioning](https://semver.org/).

## 5.0 Message-Id and In-Reply-To (December 2026)

### Added

- `MailMessage.MessageId` / `MailBuilder.MessageId(...)` set the `Message-Id` of an outgoing mail (so an application can recognise replies that quote it). Invalid values fail with `InvalidHeader`; unset keeps the generated id.

### Fixed

- `ReceivedMessage.InReplyTo` from IMAP was empty on servers that leave In-Reply-To out of the envelope although the message has the header (GreenMail, for one). The header is now read when the envelope has no value.

## 5.0 mail features and fixes (December 2026)

### Added

- **Sign-in and TLS:** OAuth2 (XOAUTH2/OAUTHBEARER) for SMTP, IMAP and POP3 with a built-in refresh-token / client-credentials provider or your own `IMailTokenProvider`. `Tls` settings: certificate pinning, client certificates, revocation check.
- **Received mail:** `InReplyTo`, `References` and `Headers` (only `Auto-Submitted`, `Precedence`, `X-Auto-Response-Suppress`, `Authentication-Results`, `List-Id`, `Return-Path`), for threading and for recognising automatic, bulk or failed-authentication mail; `ToRecipients`, `CcRecipients` and `ReplyTo` with display names; `UidValidity`; `InlineParts` with `ContentId`.
- **IMAP:** `FetchMessagesAfterAsync` and `GetFolderStatusAsync` for syncing by UID; `NewMailReceived` carries `NewUids` and `UidValidity`; bulk move, copy, delete and flag; raw `DownloadMessageAsync`; `AppendAsync` / `AppendRawAsync` for Sent and Drafts; `GetSpecialFolderAsync`; search by `MessageId` and header, and `Skip` for paging; `MailFolder.UidValidity`, `UidNext`, `SpecialUse`.
- **Sending:** attachments from bytes or streams, inline images, calendar invitations (`MailCalendarInvite`), replies and forwards (`ReplyingTo`, `Forwarding`, `Quote`), `SendManyAsync` over one connection, DKIM signing, S/MIME and PGP signing and encryption, and `MailLibrary.SendAndSaveAsync`.
- **Reading raw mail:** `MailParser` (`.eml` to `ReceivedMessage`), `MailBounceParser` (delivery status notifications) and `SecureMailReader` (decrypt and verify).
- **POP3:** `Pop3Service` with list, read, download and delete.
- **Several accounts:** `Accounts` in the configuration, `GetSmtp` / `GetImap` / `GetPop3(account)` and `CreateMessage(account)`.
- New error codes: `SmtpTemporaryFailure`, `OAuth2Failed`, `OAuth2Unavailable`, `UidValidityChanged`, `MessageTooLarge`, `InvalidMessage`, `NotABounce`, `InvalidCalendar`, `ProtectionFailed` and `Pop3*`.

### Changed

- A temporary SMTP refusal (4xx, for example greylisting) is now an `UnavailableError` with `mail.smtp_temporary_failure`; it was a `ValidationError` with `mail.smtp_rejected`, which is now for permanent (5xx) refusals only. Retry the former.
- A message needs a recipient in `To`, `Cc` or `Bcc`; `To` alone is no longer required.
- `GetMessageAsync` also loads inline parts (in `InlineParts`), within the same size budgets as attachments.

### Fixed

- `DeleteMessageAsync` removed every message in the folder that carried `\Deleted`, including ones marked by another client. It now removes only the given message.
- IDLE reported new mail only when the refresh interval ended (25 minutes by default). It now reports at once, and also when another message was removed at the same time.
- A dropped connection or failed TLS handshake while sending returned `mail.smtp_error` (`InternalError`) instead of `mail.smtp_connection_failed`.
- `ListFoldersAsync` listed only subscribed, top-level folders, so nested folders and those made with `CreateFolderAsync` were missing, and a subscribed INBOX appeared twice. It now lists every folder once, at any depth.
- `FetchMessagesAsync` could miss mail that arrived in a folder an earlier call had already selected, most visibly in an emptied folder.
- A call that was waiting for the IMAP connection while a config change replaced the service reconnected with the old settings.
- A message that is one attachment and nothing else returned the whole raw message, headers included, as that attachment, and `GetAttachmentAsync` refused it.

## 5.0 dependency updates (December 2026)

- Upgrade MailKit and MimeKit from 5.0.0 to 5.1.0. If you use them directly: MimeKit now rejects addresses without a domain, and client-side arrival sorting needs `MessageSummaryItems.InternalDate`. CL.Mail itself behaves as before.

## 5.0 dependency refresh

- Upgrade MailKit and MimeKit from 4.18.2 to 5.0.0 and use their updated SMTP send, IMAP capability and MIME transfer encoding APIs.

## 5.0 (2026-11-10)

### Breaking

- Targets **.NET 11** (`net11.0`) and requires **CodeLogic 5.0** (`[5.0.0, 6.0.0)`). On .NET 10, stay on
  4.9.x. CodeLogic 5 makes `Result<T>` / `Result` C# 15 unions and `Error` a closed record with
  kind subtypes (`NotFoundError`, `ValidationError`, ...).
- **`MailResult`, `MailResult<T>` and the `MailError` enum are removed.** Every operation now returns
  CodeLogic's `Result` / `Result<T>` and fails with an `Error` whose `Code` is a `MailErrorCodes`
  constant:

  | Old | New |
  |---|---|
  | `Task<MailResult> SmtpService.SendAsync(...)` | `Task<Result<MailSendReceipt>>` |
  | `Task<MailResult> MailLibrary.SendTemplatedAsync(...)` | `Task<Result<MailSendReceipt>>` |
  | `MailResult` (IMAP connect/disconnect/folder/message ops, `SaveTemplateAsync`) | `Result` |
  | `MailResult<T>` (fetch, search, list, load, `RenderAsync`) | `Result<T>` |
  | `MailResult.MessageId` | `MailSendReceipt.MessageId` (via `result.Value`) |
  | `MailResult.Timestamp` | `MailSendReceipt.SentAtUtc` on sends; dropped elsewhere |
  | `result.Error` (`MailError` enum) | `result.Error?.Code` (`MailErrorCodes.*` string) or the `Error` kind |
  | `result.ErrorMessage` | `result.Error?.Message` |
  | `MailError.None` | `result.IsSuccess` / `result.Error is null` |

  `IMailTemplateProvider` and `IMailTemplateEngine` implementations must change their return types
  the same way.

  Codes and kinds (each code always has the same kind):

  | `MailErrorCodes` constant | Code | `Error` kind |
  |---|---|---|
  | `InvalidRecipient` | `mail.invalid_recipient` | `ValidationError` |
  | `InvalidSender` | `mail.invalid_sender` | `ValidationError` |
  | `InvalidSubject` | `mail.invalid_subject` | `ValidationError` |
  | `InvalidBody` (new) | `mail.invalid_body` | `ValidationError` |
  | `InvalidHeader` (new) | `mail.invalid_header` | `ValidationError` |
  | `TemplateNotFound` | `mail.template_not_found` | `NotFoundError` |
  | `InvalidTemplateId` (new) | `mail.invalid_template_id` | `ValidationError` |
  | `TemplateRenderingFailed` | `mail.template_rendering_failed` | `InternalError` |
  | `SmtpConfigInvalid` | `mail.smtp_config_invalid` | `ValidationError` |
  | `SmtpAuthenticationFailed` | `mail.smtp_authentication_failed` | `UnauthorizedError` |
  | `SmtpTimeout` | `mail.smtp_timeout` | `TimeoutError` |
  | `SmtpConnectionFailed` (new) | `mail.smtp_connection_failed` | `UnavailableError` |
  | `SmtpRejected` | `mail.smtp_rejected` | `ValidationError` (`Details` has the SMTP status) |
  | `SmtpError` | `mail.smtp_error` | `InternalError` |
  | `AttachmentNotFound` | `mail.attachment_not_found` | `NotFoundError` |
  | `InvalidAttachment` (new) | `mail.invalid_attachment` | `ValidationError` |
  | `ImapConfigInvalid` | `mail.imap_config_invalid` | `ValidationError` |
  | `ImapAuthenticationFailed` | `mail.imap_authentication_failed` | `UnauthorizedError` |
  | `ImapTimeout` | `mail.imap_timeout` | `TimeoutError` |
  | `ImapConnectionFailed` (new) | `mail.imap_connection_failed` | `UnavailableError` |
  | `ImapError` | `mail.imap_error` | `InternalError` |
  | `ImapRejected` (new) | `mail.imap_rejected` | `ValidationError` (`Details` has the IMAP response) |
  | `FolderNotFound` | `mail.folder_not_found` | `NotFoundError` |
  | `MessageNotFound` | `mail.message_not_found` | `NotFoundError` |
  | `Cancelled` (new) | `mail.cancelled` | `UnavailableError` |
  | `Unknown` | `mail.unknown` | `InternalError` |

  `SmtpRejected` is a `ValidationError` because the server refused something about this message
  (sender, recipient, size, content), not because the service is broken; `Details` carries the
  SMTP status code. Cancellation previously reported `MailError.Unknown` (or
  `TemplateRenderingFailed` while rendering) and is now `mail.cancelled`.

  Checking a send result:

  ```csharp
  // 4.x
  MailResult r = await mail.Smtp.SendAsync(message);
  if (!r.IsSuccess) log.Warn($"Mail failed ({r.Error}): {r.ErrorMessage}");
  else              log.Info($"Mail sent {r.MessageId}");

  // 5.0
  Result<MailSendReceipt> r = await mail.Smtp.SendAsync(message);
  if (r.IsFailure) log.Warn($"Mail failed ({r.Error!.Code}): {r.Error.Message}");
  else             log.Info($"Mail sent {r.Value!.MessageId}");

  // or by kind
  if (r.Error is TimeoutError or UnavailableError) { /* retry later */ }
  ```

- **`SendAsync` validates more before connecting.** Malformed sender or recipient (To/Cc/Bcc)
  addresses fail with `mail.invalid_sender` / `mail.invalid_recipient` instead of an unexpected
  exception, an empty body is `mail.invalid_body` (was `MailError.InvalidRecipient`), and an
  attachment path that does not exist fails with `mail.attachment_not_found` (was silently dropped).
- **Custom headers, the subject and the sender name are validated.** A header name that is empty, not
  printable US-ASCII, or contains a space or `:` used to make MimeKit throw, which surfaced as
  `mail.unknown` (`InternalError`); it is now `mail.invalid_header` (`ValidationError`). The same code
  rejects a header value with CR, LF or NUL, and a custom header the service writes itself (From, To, Cc,
  Bcc, Subject, MIME-Version, Importance, Content-*). A `Subject` or `FromName` containing CR or LF fails
  with `mail.invalid_subject` / `mail.invalid_sender` instead of being sent.
- An unreachable SMTP/IMAP server (`SocketException`) is now `mail.smtp_connection_failed` /
  `mail.imap_connection_failed` (`UnavailableError`) instead of `Unknown` / `ImapError`.
- A template file that deserializes to nothing is `mail.template_rendering_failed` (was
  `TemplateNotFound`).
- **Attachment paths must be fully qualified.** A relative path fails with the new code
  `mail.invalid_attachment` (`ValidationError`) instead of being resolved against the working directory.
- **More headers are reserved.** Custom headers can no longer set `Sender`, `Reply-To`, `Date`, `Message-Id`,
  `Return-Path`, `Received` or `Resent-*` (in addition to From/To/Cc/Bcc/Subject/MIME-Version/Importance/
  Content-*); use the new `MailMessage.ReplyTo` / `MailBuilder.ReplyTo(...)` for a reply address.
- **`Imap.EnableIdle` is enforced.** `StartIdleAsync` fails with `mail.imap_config_invalid` while it is `false`
  (the default); it was documented as the switch but never read.
- **IMAP failures keep their kind.** Every IMAP operation reported `mail.imap_error` (`InternalError`) for any
  exception. Now an unreachable server, dropped connection or TLS failure is `mail.imap_connection_failed`,
  bad credentials `mail.imap_authentication_failed`, a timeout `mail.imap_timeout`, a missing folder or message
  `mail.folder_not_found` / `mail.message_not_found`, cancellation `mail.cancelled`, and a `NO`/`BAD` answer the
  new `mail.imap_rejected` (`ValidationError`). A reconnect inside an operation reports the real cause instead of
  an `InvalidOperationException` wrapped in `mail.imap_error`.

### Security

- **Template IDs can no longer escape the template directory.** `FileMailTemplateProvider` combined the
  directory with the raw ID, so `../x`, `sub/x` or a rooted path could load, or overwrite on save, a JSON
  file outside `TemplateDirectory`. IDs must now be file-name-safe (ASCII letters, digits, `-`, `_`, `.`;
  starting with a letter or digit; at most 128 characters), and the resolved path is checked to sit
  directly in the template directory. Anything else fails with the new code
  `MailErrorCodes.InvalidTemplateId` (`mail.invalid_template_id`, `ValidationError`) for load, save and
  layout lookup. `FileMailTemplateProvider.IsValidTemplateId` lets callers check an ID up front.

- **Unknown `SecurityMode` values fail closed.** A value outside `None`/`StartTls`/`SslTls` (e.g. a number in
  the JSON) fell back to MailKit's `Auto` (opportunistic TLS, plaintext if the server offers no STARTTLS). It is
  now a configuration error: `MailConfig.Validate` refuses it, `SendAsync` fails with `mail.smtp_config_invalid`
  and IMAP with `mail.imap_config_invalid`.
- **`Smtp.AttachmentBaseDirectory`** (new, optional): when set, attachments outside it (after resolving `..`
  and link targets) fail with `mail.invalid_attachment`.
- **The IMAP connection is serialized.** IDLE and public calls shared one `ImapClient` without a lock, which
  MailKit does not support. Calls now take the connection one at a time; a call made while IDLE runs ends the
  IDLE command gracefully, runs, and IDLE resumes.

### Fixed

- **Unexpected errors no longer echo exception text to callers.** `mail.unknown` (SMTP catch-all, template
  listing and saving), `mail.smtp_error`, `mail.imap_error` (unexpected IMAP exceptions) and
  `mail.template_rendering_failed` (load and render failures) returned `ex.Message` as the error message and the
  exception type as `Details`. They now carry a fixed message; `Details` is the exception's type name and the
  exception itself is logged. IMAP server answers (`mail.imap_rejected`, missing folder or message names) are
  unchanged.
- **`MailMessage` tolerates `null` collections.** `Cc`, `Bcc`, `ReplyTo`, `Attachments` and `Headers` set to
  `null` (through `init` or `with`) made `SendAsync` throw `NullReferenceException` during validation; they now
  coalesce to empty, and a `null` `To` is the validation error `mail.invalid_recipient`.
- **IMAP attachments are decoded with a memory bound.** `GetMessageAsync` decoded every attachment into memory
  whatever its size. The new `Imap.MaxAttachmentBytes` (default 25 MiB) caps what is buffered: an attachment above
  it comes back with `ReceivedAttachment.TooLarge = true`, its full decoded `Size`, and `Content = null`; the
  message itself is still returned and the decoder never holds more than the limit.
- **`DefaultFromEmail` / `DefaultFromName` are used.** They were documented as the fallback sender but never
  read, so `Build()` threw without `From()`. `MailLibrary.CreateMessage()` and `SendTemplatedAsync` now return
  builders that fall back to them; the new `MailBuilder(defaultFromEmail, defaultFromName)` constructor does the
  same for builders you create. An invalid `DefaultFromEmail` (or a `DefaultFromName` with a line break) fails
  configuration validation.
- **IDLE survives a dropped connection.** After a reconnect the loop kept using the folder of the disposed
  client, so push notifications died silently after the first server drop. The folder is now resolved again on
  the new connection, and messages that arrived in between are reported.
- **`ConnectAsync` no longer leaks the previous connection**: an existing client is disconnected and disposed
  before the new one is created, and a client whose connect or login fails is disposed.
- **Live config changes are validated by the library too.** An invalid configuration that reaches
  `OnConfigChangedAsync` is logged and ignored; later changes are compared with the configuration running.

### Added

- `MailMessage.ReplyTo` and `MailBuilder.ReplyTo(email)`.
- `MailBuilder(string? defaultFromEmail, string? defaultFromName = null)`.
- `SmtpConfig.AttachmentBaseDirectory`.
- `MailErrorCodes.InvalidAttachment` (`mail.invalid_attachment`) and `MailErrorCodes.ImapRejected` (`mail.imap_rejected`).
- `ImapConfig.MaxAttachmentBytes` (default `ImapConfig.DefaultMaxAttachmentBytes`, 25 MiB; must be at least 1) and
  `ReceivedAttachment.TooLarge`.

### Documentation

- Configuration examples in the README and the docs use the camelCase keys the CodeLogic loader reads.
  The PascalCase keys shown before are matched case-sensitively and were ignored, leaving defaults active.
- The live config section no longer says "CodeLogic 4.9+". The README lists `Imap.MaxMessageBytes`,
  `MaxBodyBytes` and `MaxAttachments`, and `GetAttachmentAsync`. The docs list `GetAttachmentAsync` and
  `ReceivedMessage.ContentTruncated`, show `CreatedAt` as `DateTime`, say `MailPriority` sets only the
  `Importance` header, and switch on the result union in the error example. The README's trailing relative
  link, which broke on nuget.org, is replaced by a link to the Receiving & Templates page.
- The `Enabled` setting's description no longer mentions inbox polling (there is none) or no-op operations:
  when it is off, the `Smtp` / `Imap` accessors throw. The `InvalidHeader` code lists every reserved header.

### Changed

- Fetch bounded MIME sections instead of whole messages, cap aggregate decoded message bytes/body bytes/attachment counts, and add GetAttachmentAsync for on-demand content. Return ContentTruncated and part identifiers on descriptors.

- Package versions are pinned (MailKit and MimeKit 4.18.2) instead of floating (`4.*`), so a build restores the same dependencies every time.
- `SimpleTemplateEngine` uses source-generated regexes (`[GeneratedRegex]`) for its block, section and
  placeholder patterns instead of parsing them through the static `Regex` cache on each render. Output is
  unchanged.
- `ImapService` is split into partial files by concern (connection and error mapping, folders, messages, search,
  IDLE). No behaviour change.

## 2026-10-27

### Security

- **HTML bodies encode substituted values.** `SimpleTemplateEngine` inserted every value into
  `HtmlBody` as-is, so a user-supplied value (a user name, a browser description) could inject
  markup or links into an e-mail. In `HtmlBody` and HTML layouts, `{{var}}`, `${var}` and `{var}`
  are now HTML-encoded. Subjects and text bodies are unchanged.
- **Values are inserted once.** Substitution ran the three placeholder syntaxes one after another,
  and loop output was substituted again by the outer pass, so a value containing `${other}` or
  `{other}` was expanded: user text could pull other variables (links, tokens) into the message.
  All syntaxes are now replaced in a single pass and nothing inside a value is expanded.

### Added

- **`{{{var}}}`** inserts a value without encoding, for values that are trusted HTML.

### Fixed

- **Text layouts get the text sections.** With a layout, the text layout was rendered with the
  child's *HTML* sections (including `body`). Text and HTML layouts now each receive their own
  sections, and a child's section wins over a variable of the same name.

### Upgrade notes

- Templates that pass ready-made HTML in a variable must switch that placeholder to `{{{var}}}`.

## 2026-10-24

### Added

- **Live config changes** (requires CodeLogic 4.9+). `MailLibrary` implements `IConfigReloadable`: a
  change to `config.mail.json` made through `Libraries.UpdateConfigAsync`, `Libraries.ReloadConfigAsync`
  or the config file watcher is applied without a restart, rebuilding only what changed. Changed SMTP
  settings replace `Smtp` (sends in flight finish on the old settings); a changed template directory
  replaces `TemplateProvider`/`TemplateEngine`; changed IMAP settings replace `Imap` and close the old
  connection (re-read `Imap` and restart IDLE). `Enabled` can be switched either way.

## 2026-09-12

### Changed

- Unified the version line with the CodeLogic framework on **4.8.x**. Every official
  library and the framework now share one `major.minor`, so a given `4.8.<patch>`
  means the same generation across all packages.
- `version.txt` moved from `4.6` to `4.8`. The patch component remains the CI run
  number, composed at pack time; `AssemblyVersion` stays pinned at `Major.Minor.0.0`
  (now `4.8.0.0`) so every patch in the line loads interchangeably.

## 2026-06-20

### Documentation

- Full rewrite of the README and the multi-page docs set to the CodeLogic.Libs
  house style. The README is now concise, Markdown-only, and NuGet-safe; the
  guide is split into **Overview & Sending** (`docs/libs/mail/index.md`) and
  **Receiving & Templates** (`docs/libs/mail/receiving-templates.md`), with the
  old `docs/libs/mail.md` reduced to a redirect stub and the docs navigation
  updated accordingly. No API changes.

## [4.5.1] — 2026-06-20

### Documentation

- Rewrote the README and the Mail & Templates guide to match the current public
  API. The previous docs described members that no longer exist (`EmailMessage`,
  `EmailAttachment`, `ReplyTo`, `RenderTemplateAsync`, `ReadInboxAsync`,
  `ImapFilter`, `MarkAsReadAsync`, the `SendAsync(from:, to:, …)` /
  `SendTemplateAsync` overloads, and the `UseSsl` / `FromAddress` config keys).
- Documented the real surface: the fluent `MailBuilder` (`CreateMessage()`),
  `SmtpService.SendAsync(MailMessage)`, `MailLibrary.SendTemplatedAsync`, the
  `MailResult` / `MailError` result model, and the JSON-backed template system
  (`MailTemplate`, `IMailTemplateProvider`, `IMailTemplateEngine`).
- Documented previously undocumented features: template conditionals
  (`{{#if}}`/`{{#else}}`), loops (`{{#each}}`), sections and layouts; the
  `${var}` / `{var}` placeholder syntaxes; the full IMAP API (fetch/page, fetch
  by UID, search via `ImapSearchCriteria`, move/copy/delete, flag operations,
  folder management); and RFC 2177 IMAP IDLE push (`StartIdleAsync` /
  `NewMailReceived`) with its `EnableIdle` / `IdleRefreshMinutes` config keys.
- Corrected the documented config schema and `SecurityMode` values
  (`None` / `StartTls` / `SslTls`).

## [4.5.0] — 2026-05-24

### Changed

- **Unified versioning.** All CodeLogic.Libs now share a single version line
  controlled by `version.txt` in the repo root. This is a version alignment
  release — no functional changes to this library.
## [4.0.4] — 2026-04-16

### Changed

- README + manifest refresh for the v4 baseline. No functional changes vs 4.0.3.
- `LibraryManifest.Version` now reads from assembly metadata.

## [4.0.2] — 2026-04-09

### Changed

- Annotated mail configuration with `[ConfigField]` for the admin UI surface.
- Aligned with the v4 baseline across all libraries.

### Fixed

- Resolved null-reference warnings in `ImapService`.

## [4.0.0] — 2026-04-09

Major rewrite. Republished as v4.0.0 to reset the version line under the
unified v4 baseline. SMTP / IMAP services + a CodeLogic-native template
provider.

### Notes

- Earlier history is retained in the
  [git log](https://github.com/zyntal-com/CodeLogic.Libs/commits/main/CL.Mail).
