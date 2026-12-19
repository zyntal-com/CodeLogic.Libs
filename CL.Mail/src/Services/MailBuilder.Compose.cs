using System.Globalization;
using System.Net;
using System.Text;
using CL.Mail.Models;
using MimeKit;

namespace CL.Mail.Services;

// In-memory attachments, inline images, calendar invitations, signing, and replying to or forwarding received mail.
public sealed partial class MailBuilder
{
    private readonly List<MailAttachment> _dataAttachments = [];
    private MailCalendarInvite? _calendar;
    private MailProtection? _protection;

    /// <summary>Attaches content held in memory.</summary>
    /// <param name="fileName">File name shown to the recipient.</param>
    /// <param name="content">The raw content.</param>
    /// <param name="contentType">MIME type; <c>null</c> derives it from the file name.</param>
    public MailBuilder Attach(string fileName, byte[] content, string? contentType = null)
    {
        _dataAttachments.Add(new MailAttachment { FileName = fileName, Content = content, ContentType = contentType });
        return this;
    }

    /// <summary>Attaches the rest of a stream. It is read now, so the stream can be closed right after.</summary>
    public MailBuilder Attach(string fileName, Stream content, string? contentType = null) =>
        Attach(fileName, ReadAll(content), contentType);

    /// <summary>
    /// Adds an image or other resource the HTML body shows: <c>Embed("logo", "logo.png", bytes)</c> with
    /// <c>&lt;img src="cid:logo"&gt;</c>.
    /// </summary>
    public MailBuilder Embed(string contentId, string fileName, byte[] content, string? contentType = null)
    {
        _dataAttachments.Add(new MailAttachment { FileName = fileName, Content = content, ContentType = contentType, ContentId = contentId });
        return this;
    }

    /// <summary>Sends a calendar invitation with the message.</summary>
    public MailBuilder Calendar(MailCalendarInvite invite) { _calendar = invite; return this; }

    /// <summary>Signs and/or encrypts the message (<see cref="SmimeProtection"/> or <see cref="PgpProtection"/>).</summary>
    public MailBuilder Protect(MailProtection protection) { _protection = protection; return this; }

    /// <summary>Sets the In-Reply-To header; the ID may have angle brackets or not.</summary>
    public MailBuilder InReplyTo(string messageId) => Header("In-Reply-To", Bracket(messageId));

    /// <summary>Sets the References header, oldest first.</summary>
    public MailBuilder References(params IEnumerable<string> messageIds) => Header("References", string.Join(' ', messageIds.Select(Bracket)));

    /// <summary>
    /// Prefills a reply to a received message: recipients (its Reply-To, else its sender), a <c>Re:</c> subject and the
    /// threading headers. Add the body yourself; <see cref="Quote"/> gives the original as quoted text.
    /// </summary>
    /// <param name="original">The message being answered.</param>
    /// <param name="replyAll">Also copies the other To and Cc recipients.</param>
    /// <param name="ownAddresses">Your addresses and aliases, left out of the copies. The sender address already is.</param>
    public MailBuilder ReplyingTo(ReceivedMessage original, bool replyAll = false, params IEnumerable<string> ownAddresses)
    {
        ArgumentNullException.ThrowIfNull(original);
        var skip = new HashSet<string>(ownAddresses, StringComparer.OrdinalIgnoreCase);
        if (_from is not null) skip.Add(_from);
        if (_defaultFrom is not null) skip.Add(_defaultFrom);

        var recipients = original.ReplyTo.Count > 0 ? original.ReplyTo
            : original.From is { } from ? [new MailContact(from, original.FromName)] : [];
        foreach (var contact in recipients)
        {
            To(Format(contact));
            skip.Add(contact.Address);
        }

        if (replyAll)
            foreach (var contact in Recipients(original.ToRecipients, original.To).Concat(Recipients(original.CcRecipients, original.Cc)))
                if (skip.Add(contact.Address))
                    Cc(Format(contact));

        Subject(Prefixed("Re:", original.Subject));

        if (original.MessageId is { Length: > 0 } id)
        {
            InReplyTo(id);
            var earlier = original.References
                ?? (original.InReplyTo is { Length: > 0 } parent ? Bracket(parent) : null);
            Header("References", earlier is null ? Bracket(id) : $"{earlier} {Bracket(id)}");
        }
        return this;

        static IEnumerable<MailContact> Recipients(IReadOnlyList<MailContact> named, IReadOnlyList<string> plain) =>
            named.Count > 0 ? named : plain.Select(address => new MailContact(address));
    }

    /// <summary>
    /// Prefills a forward of a received message: a <c>Fwd:</c> subject, the original below <paramref name="note"/>, its
    /// attachments and inline images. Add the recipients yourself. Fetch the original with <c>GetMessageAsync</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// An attachment has no content (not fetched, or too large), so forwarding would lose it.
    /// </exception>
    public MailBuilder Forwarding(ReceivedMessage original, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.ContentTruncated)
            throw new InvalidOperationException("The original was not read in full: raise the size limits before forwarding it.");
        var parts = original.Attachments.Concat(original.InlineParts.Where(part => part.ContentId is not null)).ToList();
        if (parts.Any(part => part.Content is null))
            throw new InvalidOperationException("An attachment has no content: fetch the message with GetMessageAsync, or raise the size limits.");

        var header = new[]
        {
            "---------- Forwarded message ----------",
            $"From: {(original.From is null ? "" : Format(new MailContact(original.From, original.FromName)))}",
            $"Date: {Day(original.Date)}",
            $"Subject: {OneLine(original.Subject)}",
            $"To: {OneLine(string.Join(", ", original.To))}"
        };
        var intro = string.IsNullOrEmpty(note) ? "" : note + "\n\n";

        Subject(Prefixed("Fwd:", original.Subject));
        TextBody($"{intro}{string.Join('\n', header)}\n\n{original.TextBody}");
        if (original.HtmlBody is { } html)
            HtmlBody($"<div style=\"white-space:pre-wrap\">{WebUtility.HtmlEncode(intro + string.Join('\n', header))}</div><br>{html}");

        foreach (var part in parts)
        {
            var name = Path.GetFileName((part.FileName ?? "attachment").Replace('\\', '/').Replace("\r", "").Replace("\n", "").Replace("\0", ""));
            if (name.Length == 0) name = "attachment";
            if (part.IsInline && original.HtmlBody is not null && part.ContentId is { } contentId)
                Embed(contentId, name, part.Content!, part.ContentType);
            else
                Attach(name, part.Content!, part.ContentType);
        }
        return this;
    }

    /// <summary>The original's text as a quoted block with an attribution line, to put under a reply.</summary>
    public static string Quote(ReceivedMessage original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var text = new StringBuilder($"On {Day(original.Date)}, {OneLine(original.FromName ?? original.From ?? "someone")} wrote:");
        foreach (var line in (original.TextBody ?? "").ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
            text.Append('\n').Append(line.StartsWith('>') ? ">" : "> ").Append(line);
        return text.ToString();
    }

    private static string Day(DateTimeOffset date) => date.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture);

    private static string Bracket(string id) => $"<{id.Trim().Trim('<', '>')}>";

    private static string Format(MailContact contact) =>
        string.IsNullOrWhiteSpace(contact.Name) ? contact.Address : new MailboxAddress(OneLine(contact.Name), contact.Address).ToString();

    // Received names and subjects can decode to line breaks, which would read as lines of your own.
    private static string OneLine(string? value) =>
        string.Concat((value ?? "").Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c));

    private static string Prefixed(string prefix, string? subject)
    {
        var clean = (subject ?? "").ReplaceLineEndings(" ").Trim();
        return clean.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? clean : $"{prefix} {clean}".TrimEnd();
    }

    private static byte[] ReadAll(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var copy = new MemoryStream();
        content.CopyTo(copy);
        return copy.ToArray();
    }
}
