using CodeLogic.Core.Results;

namespace CL.Mail.Models;

/// <summary>An address with its display name, as a message header carries them.</summary>
/// <param name="Address">The e-mail address.</param>
/// <param name="Name">The display name, or <c>null</c>.</param>
public sealed record MailContact(string Address, string? Name = null);

/// <summary>
/// An attachment whose content is in memory. With <see cref="ContentId"/> set it is an inline part of the HTML body
/// (<c>&lt;img src="cid:logo"&gt;</c>).
/// </summary>
public sealed record MailAttachment
{
    /// <summary>File name shown to the recipient. It cannot contain a line break, NUL or a path separator.</summary>
    public required string FileName { get; init; }

    /// <summary>The raw content.</summary>
    public required byte[] Content { get; init; }

    /// <summary>MIME type such as <c>image/png</c>. <c>null</c> derives it from the file name.</summary>
    public string? ContentType { get; init; }

    /// <summary>Content-ID, without angle brackets, for a part the HTML body refers to. <c>null</c> for a normal attachment.</summary>
    public string? ContentId { get; init; }
}

/// <summary>Limits applied when a raw message is turned into a <see cref="ReceivedMessage"/>.</summary>
public sealed record MailReadLimits
{
    /// <summary>Most decoded body and attachment bytes kept (default 32 MiB). A raw message over twice this is refused.</summary>
    public long MaxMessageBytes { get; init; } = 32 * 1024 * 1024;

    /// <summary>Most decoded bytes of one text or HTML body (default 1 MiB).</summary>
    public long MaxBodyBytes { get; init; } = 1024 * 1024;

    /// <summary>Most decoded bytes of one attachment (default 25 MiB).</summary>
    public long MaxAttachmentBytes { get; init; } = ImapConfig.DefaultMaxAttachmentBytes;

    /// <summary>Most attachment and inline-part descriptors, each (default 100).</summary>
    public int MaxAttachments { get; init; } = 100;
}

/// <summary>The counters of a folder.</summary>
/// <param name="FullName">Folder path.</param>
/// <param name="UidValidity">UIDs stored earlier are valid only while this value is unchanged.</param>
/// <param name="UidNext">The UID the next message is expected to get, or 0 when the server does not say.</param>
/// <param name="MessageCount">Messages in the folder.</param>
/// <param name="UnreadCount">Messages without the Seen flag.</param>
public sealed record MailFolderStatus(string FullName, uint UidValidity, uint UidNext, int MessageCount, int UnreadCount);

/// <summary>A batch of the messages that follow a known UID, oldest first.</summary>
public sealed record MailFolderPage
{
    /// <summary>The folder's UIDVALIDITY. Store it together with <see cref="LastUid"/>.</summary>
    public uint UidValidity { get; init; }

    /// <summary>Messages in ascending UID order.</summary>
    public IReadOnlyList<ReceivedMessage> Messages { get; init; } = [];

    /// <summary>The highest UID covered; pass it to the next call. Unchanged when there was nothing new.</summary>
    public uint LastUid { get; init; }

    /// <summary>True when more messages follow <see cref="LastUid"/>.</summary>
    public bool HasMore { get; init; }
}

/// <summary>The folders most servers keep for a purpose.</summary>
public enum MailSpecialFolder
{
    /// <summary>Copies of sent mail.</summary>
    Sent,
    /// <summary>Unsent drafts.</summary>
    Drafts,
    /// <summary>Deleted mail.</summary>
    Trash,
    /// <summary>Spam.</summary>
    Junk,
    /// <summary>Archived mail.</summary>
    Archive
}

/// <summary>The outcome of storing a message in a folder.</summary>
/// <param name="Folder">Folder the message was stored in.</param>
/// <param name="Uid">Its UID, or <c>null</c> when the server does not report one (no UIDPLUS).</param>
/// <param name="MessageId">The stored Message-ID, or <c>null</c> for a raw message.</param>
public sealed record MailAppendResult(string Folder, uint? Uid, string? MessageId);

/// <summary>
/// The outcome of <c>MailLibrary.SendAndSaveAsync</c>. The mail is sent whenever this is returned;
/// <see cref="SaveError"/> only says that the copy could not be stored, so do not send again.
/// </summary>
/// <param name="Receipt">The send receipt.</param>
/// <param name="Saved">The stored copy, or <c>null</c> when saving failed.</param>
/// <param name="SaveError">Why saving failed, or <c>null</c>.</param>
public sealed record MailSendAndSaveResult(MailSendReceipt Receipt, MailAppendResult? Saved, Error? SaveError);

/// <summary>A message on a POP3 server.</summary>
/// <param name="UniqueId">The server's UIDL identifier, stable across sessions.</param>
/// <param name="Size">Raw size in bytes.</param>
public sealed record Pop3MessageInfo(string UniqueId, long Size);

/// <summary>A message read over POP3. <see cref="ReceivedMessage.Uid"/> and <see cref="ReceivedMessage.Folder"/> are not used.</summary>
/// <param name="UniqueId">The server's UIDL identifier.</param>
/// <param name="Message">The parsed message.</param>
public sealed record Pop3Message(string UniqueId, ReceivedMessage Message);
