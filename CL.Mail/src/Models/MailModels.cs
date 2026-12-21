using System.Collections.ObjectModel;

namespace CL.Mail.Models;

// ── Outgoing message ──────────────────────────────────────────────────────────

/// <summary>
/// An immutable outgoing e-mail message. Build one with <c>MailBuilder</c>.
/// </summary>
public sealed record MailMessage
{
    /// <summary>Sender e-mail address (e.g., "sender@example.com").</summary>
    public required string From { get; init; }

    /// <summary>Optional sender display name shown in mail clients.</summary>
    public string? FromName { get; init; }

    /// <summary>Primary recipient addresses.</summary>
    public required IReadOnlyList<string> To { get; init; }

    /// <summary>Carbon-copy recipient addresses. Setting <c>null</c> gives an empty list.</summary>
    public IReadOnlyList<string> Cc { get; init => field = value ?? []; } = [];

    /// <summary>Blind carbon-copy recipient addresses. Setting <c>null</c> gives an empty list.</summary>
    public IReadOnlyList<string> Bcc { get; init => field = value ?? []; } = [];

    /// <summary>Reply-To addresses. Empty means replies go to <see cref="From"/>. Setting <c>null</c> gives an empty list.</summary>
    public IReadOnlyList<string> ReplyTo { get; init => field = value ?? []; } = [];

    /// <summary>Message subject line.</summary>
    public required string Subject { get; init; }

    /// <summary>Plain-text body. At least one of <see cref="TextBody"/> or <see cref="HtmlBody"/> is required.</summary>
    public string? TextBody { get; init; }

    /// <summary>HTML body. At least one of <see cref="TextBody"/> or <see cref="HtmlBody"/> is required.</summary>
    public string? HtmlBody { get; init; }

    /// <summary>
    /// Fully qualified file paths of attachments to include. A relative path fails with
    /// <see cref="MailErrorCodes.InvalidAttachment"/>, a missing file with <see cref="MailErrorCodes.AttachmentNotFound"/>,
    /// and with <see cref="SmtpConfig.AttachmentBaseDirectory"/> set, a file outside it with
    /// <see cref="MailErrorCodes.InvalidAttachment"/>. Setting <c>null</c> gives an empty list.
    /// </summary>
    public IReadOnlyList<string> Attachments { get; init => field = value ?? []; } = [];

    /// <summary>
    /// Custom message headers (e.g., X-Mailer). Names must be printable US-ASCII without spaces or <c>:</c>, values
    /// cannot contain a line break or NUL, and the headers the service writes itself or that identify the sender
    /// (From, Sender, Reply-To, To, Cc, Bcc, Subject, Date, Message-Id, MIME-Version, Importance, Content-*, and the
    /// trace and Resent-* fields) cannot be supplied; otherwise sending fails with
    /// <see cref="MailErrorCodes.InvalidHeader"/>. Setting <c>null</c> gives an empty dictionary.
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers { get; init => field = value ?? new Dictionary<string, string>(); } = new Dictionary<string, string>();

    /// <summary>
    /// The <c>Message-Id</c> to send, with or without angle brackets (for example <c>&lt;ticket-42.7@example.com&gt;</c>), so an
    /// application can recognise replies that quote it. <c>null</c> lets the mail library generate one (the receipt's
    /// <see cref="MailSendReceipt"/> then carries it). It must contain one <c>@</c>, no spaces and no line break, otherwise sending
    /// fails with <see cref="MailErrorCodes.InvalidHeader"/>.
    /// </summary>
    public string? MessageId { get; init; }

    /// <summary>Message importance / priority.</summary>
    public MailPriority Priority { get; init; } = MailPriority.Normal;

    /// <summary>UTC time when this object was created.</summary>
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Attachments and inline parts held in memory, added next to the file paths in <see cref="Attachments"/>. An inline
    /// part (with a <see cref="MailAttachment.ContentId"/>) requires <see cref="HtmlBody"/>. Setting <c>null</c> gives an
    /// empty list.
    /// </summary>
    public IReadOnlyList<MailAttachment> DataAttachments { get; init => field = value ?? []; } = [];

    /// <summary>A calendar invitation sent as an alternative body part, so mail clients offer to accept it.</summary>
    public MailCalendarInvite? Calendar { get; init; }

    /// <summary>Signs and/or encrypts the body and attachments (<c>SmimeProtection</c> or <c>PgpProtection</c>).</summary>
    public Services.MailProtection? Protection { get; init; }
}

/// <summary>Message importance level.</summary>
public enum MailPriority
{
    /// <summary>Low importance.</summary>
    Low,
    /// <summary>Normal importance (default).</summary>
    Normal,
    /// <summary>High importance.</summary>
    High
}

// ── Received message ──────────────────────────────────────────────────────────

/// <summary>
/// An e-mail message received from an IMAP server.
/// </summary>
public sealed record ReceivedMessage
{
    /// <summary>Value of the Message-ID header.</summary>
    public string? MessageId { get; init; }

    /// <summary>
    /// The Message-ID this message replies to (the In-Reply-To header, from the IMAP envelope or, when the server leaves
    /// that empty, from the header itself), without angle brackets, like <see cref="MessageId"/>. When the header names
    /// several, only the first. <c>null</c> when absent.
    /// </summary>
    public string? InReplyTo { get; init; }

    /// <summary>
    /// The Message-IDs of the References header, oldest first, each in angle brackets and separated by one space
    /// (<c>&lt;a@example.com&gt; &lt;b@example.com&gt;</c>). <c>null</c> when absent. A list longer than 8000 characters
    /// keeps the first ID (the thread root) and as many of the latest as fit; no ID is cut.
    /// </summary>
    public string? References { get; init; }

    /// <summary>
    /// Selected headers, keyed by canonical name; lookups ignore case. Only <c>Auto-Submitted</c>, <c>Precedence</c>,
    /// <c>X-Auto-Response-Suppress</c>, <c>Authentication-Results</c>, <c>List-Id</c> and <c>Return-Path</c> appear,
    /// and only when the message has them. A repeated header gives its first value (the topmost). Values are
    /// unfolded, trimmed and cut to 2000 characters. They are what the message says: a sender can write any of them,
    /// so check the authentication server name in <c>Authentication-Results</c> before trusting it. Never <c>null</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers { get; init => field = value ?? ReadOnlyDictionary<string, string>.Empty; }
        = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>IMAP UID within the folder.</summary>
    public uint Uid { get; init; }

    /// <summary>Sender e-mail address.</summary>
    public string? From { get; init; }

    /// <summary>Sender display name.</summary>
    public string? FromName { get; init; }

    /// <summary>Primary recipient addresses.</summary>
    public IReadOnlyList<string> To { get; init; } = [];

    /// <summary>Carbon-copy recipient addresses.</summary>
    public IReadOnlyList<string> Cc { get; init; } = [];

    /// <summary>The <see cref="To"/> recipients with their display names.</summary>
    public IReadOnlyList<MailContact> ToRecipients { get; init; } = [];

    /// <summary>The <see cref="Cc"/> recipients with their display names.</summary>
    public IReadOnlyList<MailContact> CcRecipients { get; init; } = [];

    /// <summary>
    /// Where replies go. IMAP servers report the sender here when the message has no Reply-To header, so reply to the
    /// first entry and fall back to <see cref="From"/>.
    /// </summary>
    public IReadOnlyList<MailContact> ReplyTo { get; init; } = [];

    /// <summary>The folder's UIDVALIDITY; <see cref="Uid"/> identifies this message only together with it.</summary>
    public uint UidValidity { get; init; }

    /// <summary>
    /// Content parts that are neither the chosen body nor attachments: images the HTML body shows through
    /// <c>cid:</c>, calendar data, signatures. Content is filled like <see cref="Attachments"/>.
    /// </summary>
    public IReadOnlyList<ReceivedAttachment> InlineParts { get; init; } = [];

    /// <summary>Message subject.</summary>
    public string? Subject { get; init; }

    /// <summary>Plain-text body. Null if the body was not fetched.</summary>
    public string? TextBody { get; init; }

    /// <summary>HTML body. Null if the body was not fetched.</summary>
    public string? HtmlBody { get; init; }

    /// <summary>Date the message was sent (from the Envelope).</summary>
    public DateTimeOffset Date { get; init; }

    /// <summary>IMAP flags currently set on this message.</summary>
    public MessageFlags Flags { get; init; } = MessageFlags.None;

    /// <summary>Full IMAP folder path where this message lives.</summary>
    public string? Folder { get; init; }

    /// <summary>Attachments found on the message.</summary>
    public IReadOnlyList<ReceivedAttachment> Attachments { get; init; } = [];

    /// <summary>True when a body, attachment or descriptor was omitted because a configured budget was exceeded.</summary>
    public bool ContentTruncated { get; init; }
}

/// <summary>An attachment on a received e-mail message.</summary>
public sealed record ReceivedAttachment
{
    /// <summary>IMAP MIME part identifier for on-demand <c>GetAttachmentAsync</c>.</summary>
    public string? PartSpecifier { get; init; }

    /// <summary>Encoded size reported by the IMAP server; not trusted as a decoded-byte limit.</summary>
    public long EncodedSize { get; init; }

    /// <summary>Content-ID without angle brackets, as used in <c>cid:</c> links; <c>null</c> when the part has none.</summary>
    public string? ContentId { get; init; }

    /// <summary>True for a part listed in <see cref="ReceivedMessage.InlineParts"/>.</summary>
    public bool IsInline { get; init; }

    /// <summary>Attachment file name as declared in the MIME part.</summary>
    public string? FileName { get; init; }

    /// <summary>MIME content type (e.g., "application/pdf").</summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// Decoded size in bytes when decoded; zero when a section is omitted before decoding;
    /// <c>0</c> on the attachment stubs of <c>FetchMessagesAsync</c> / <c>SearchAsync</c>, which do not decode.
    /// </summary>
    public long Size { get; init; }

    /// <summary>
    /// Raw decoded content. <c>null</c> when not downloaded (<c>FetchMessagesAsync</c> / <c>SearchAsync</c>) and when
    /// the attachment is <see cref="TooLarge"/>.
    /// </summary>
    public byte[]? Content { get; init; }

    /// <summary>
    /// <c>true</c> when the decoded attachment exceeds <see cref="ImapConfig.MaxAttachmentBytes"/>: <see cref="Content"/>
    /// is <c>null</c>, and the message itself is still returned. Size can be zero when a wire or aggregate budget prevented decoding. The
    /// decoder never holds more than the limit in memory.
    /// </summary>
    public bool TooLarge { get; init; }
}

/// <summary>IMAP message flags.</summary>
[Flags]
public enum MessageFlags
{
    /// <summary>No flags set.</summary>
    None = 0,
    /// <summary>Message has been read.</summary>
    Seen = 1,
    /// <summary>Message is flagged / starred.</summary>
    Flagged = 2,
    /// <summary>Message has been replied to.</summary>
    Answered = 4,
    /// <summary>Message is marked for deletion.</summary>
    Deleted = 8,
    /// <summary>Message is a draft.</summary>
    Draft = 16
}

// ── Folder ────────────────────────────────────────────────────────────────────

/// <summary>Represents an IMAP mailbox folder.</summary>
public sealed record MailFolder
{
    /// <summary>Short display name (e.g., "INBOX").</summary>
    public required string Name { get; init; }

    /// <summary>Full IMAP path (e.g., "INBOX/Sent").</summary>
    public required string FullName { get; init; }

    /// <summary>Total message count.</summary>
    public int MessageCount { get; init; }

    /// <summary>Unread message count.</summary>
    public int UnreadCount { get; init; }

    /// <summary>Whether this folder can be opened for message access.</summary>
    public bool CanSelect { get; init; }

    /// <summary>The folder's UIDVALIDITY, or 0 when not reported.</summary>
    public uint UidValidity { get; init; }

    /// <summary>The next UID the server expects to assign, or 0 when not reported.</summary>
    public uint UidNext { get; init; }

    /// <summary>The purpose the server declares for this folder (Sent, Trash, ...), or <c>null</c>.</summary>
    public MailSpecialFolder? SpecialUse { get; init; }
}

// ── Templates ─────────────────────────────────────────────────────────────────

/// <summary>
/// An e-mail template whose subject/body may contain variable placeholders
/// (<c>{{variable}}</c>, <c>${variable}</c>) plus conditionals and loops.
/// </summary>
public sealed record MailTemplate
{
    /// <summary>Unique template identifier used to load it by name.</summary>
    public required string Id { get; init; }

    /// <summary>Human-readable display name.</summary>
    public string? Name { get; init; }

    /// <summary>Optional description of the template's purpose.</summary>
    public string? Description { get; init; }

    /// <summary>Subject line template — may contain variable placeholders.</summary>
    public required string Subject { get; init; }

    /// <summary>Plain-text body template. Null omits text part.</summary>
    public string? TextBody { get; init; }

    /// <summary>HTML body template. Null omits HTML part.</summary>
    public string? HtmlBody { get; init; }

    /// <summary>
    /// Optional ID of a layout template to wrap this template in.
    /// The rendered body is passed to the layout as a <c>{{body}}</c> variable.
    /// </summary>
    public string? Layout { get; init; }

    /// <summary>Variable names expected by this template (informational).</summary>
    public IReadOnlyList<string> Variables { get; init; } = [];

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    /// <summary>UTC time of last modification.</summary>
    public DateTime? ModifiedAt { get; init; }

    /// <summary>
    /// Creates a simple template without a layout.
    /// </summary>
    public static MailTemplate Create(
        string id,
        string subject,
        string? textBody = null,
        string? htmlBody = null,
        string? name = null,
        IReadOnlyList<string>? variables = null) => new()
    {
        Id = id,
        Name = name ?? id,
        Subject = subject,
        TextBody = textBody,
        HtmlBody = htmlBody,
        Variables = variables ?? []
    };
}

/// <summary>The rendered output produced by the template engine.</summary>
public sealed record RenderedTemplate
{
    /// <summary>Rendered subject line with all variables substituted.</summary>
    public required string Subject { get; init; }

    /// <summary>Rendered plain-text body, or null when not present in the template.</summary>
    public string? TextBody { get; init; }

    /// <summary>Rendered HTML body, or null when not present in the template.</summary>
    public string? HtmlBody { get; init; }
}

// ── Send receipt ──────────────────────────────────────────────────────────────

/// <summary>
/// The success value of <c>SmtpService.SendAsync</c> and <c>MailLibrary.SendTemplatedAsync</c>.
/// </summary>
/// <param name="MessageId">The Message-ID header of the sent message, or null if none was assigned.</param>
/// <param name="SentAtUtc">UTC time the SMTP server accepted the message.</param>
public sealed record MailSendReceipt(string? MessageId, DateTime SentAtUtc);

// ── Search criteria ───────────────────────────────────────────────────────────

/// <summary>
/// Filter criteria for IMAP message searches.
/// All specified fields are ANDed together.
/// </summary>
public sealed class ImapSearchCriteria
{
    /// <summary>Subject contains filter (case-insensitive substring).</summary>
    public string? Subject { get; set; }

    /// <summary>From address contains filter.</summary>
    public string? From { get; set; }

    /// <summary>To address contains filter.</summary>
    public string? To { get; set; }

    /// <summary>Body contains filter.</summary>
    public string? Body { get; set; }

    /// <summary>Messages sent on or after this date.</summary>
    public DateTime? Since { get; set; }

    /// <summary>Messages sent strictly before this date.</summary>
    public DateTime? Before { get; set; }

    /// <summary>Flags that must be present on matching messages.</summary>
    public MessageFlags? HasFlags { get; set; }

    /// <summary>Flags that must be absent on matching messages.</summary>
    public MessageFlags? NotFlags { get; set; }

    /// <summary>When true, deleted messages are included in results.</summary>
    public bool IncludeDeleted { get; set; } = false;

    /// <summary>Message-ID to find, with or without angle brackets.</summary>
    public string? MessageId { get; set; }

    /// <summary>Headers that must contain the given text (name, value). An empty value matches any value.</summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of newest matches to skip, for paging.</summary>
    public int Skip { get; set; }

    /// <summary>Returns criteria that matches every message.</summary>
    public static ImapSearchCriteria All() => new();

    /// <summary>Returns criteria that matches only unread messages.</summary>
    public static ImapSearchCriteria Unread() => new() { NotFlags = MessageFlags.Seen };
}
