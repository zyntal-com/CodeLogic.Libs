using CL.Mail.Models;
using MailKit;
using MimeKit;
using MimeKit.Utils;

namespace CL.Mail.Services;

/// <summary>Fetches individual bounded MIME sections; never downloads the complete message.</summary>
internal static class ImapMessageReader
{
    private const int MaxHeaderValueLength = 2000;
    private const int MaxReferencesLength = 8000;

    // The only headers ReceivedMessage.Headers exposes, in their canonical spelling.
    private static readonly string[] AllowedHeaders =
        ["Auto-Submitted", "Precedence", "X-Auto-Response-Suppress", "Authentication-Results", "List-Id", "Return-Path"];

    /// <summary>What to fetch for a <see cref="ReceivedMessage"/>: only the named header fields, never the header block.</summary>
    internal static FetchRequest SummaryRequest(bool includeStructure)
    {
        var items = MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags;
        if (includeStructure) items |= MessageSummaryItems.BodyStructure;
        return new FetchRequest(items, ["References", "In-Reply-To", .. AllowedHeaders]);
    }

    internal static async Task<ReceivedMessage> ReadAsync(IMessageSummary summary, string folder, ImapConfig config,
        bool includeBody, bool includeAttachments, Func<BodyPartBasic, int, CancellationToken, Task<Stream>> open, CancellationToken ct)
    {
        var remaining = (long)Math.Clamp(config.MaxMessageBytes, 1, 134_217_728);
        var truncated = false;
        string? text = null, html = null;
        if (includeBody)
        {
            text = await BodyAsync(summary.TextBody).ConfigureAwait(false);
            html = await BodyAsync(summary.HtmlBody).ConfigureAwait(false);
        }
        var attachments = await PartsAsync(summary.Attachments, inline: false).ConfigureAwait(false);
        var inlineParts = await PartsAsync(InlineParts(summary), inline: true).ConfigureAwait(false);
        var env = summary.Envelope ?? throw new InvalidDataException("The message has no envelope.");
        return new ReceivedMessage
        {
            MessageId = env.MessageId, Uid = summary.UniqueId.Id,
            From = env.From?.Mailboxes.FirstOrDefault()?.Address, FromName = env.From?.Mailboxes.FirstOrDefault()?.Name,
            To = env.To?.Mailboxes.Select(m => m.Address).ToList() ?? [], Cc = env.Cc?.Mailboxes.Select(m => m.Address).ToList() ?? [],
            Subject = env.Subject, Date = env.Date ?? DateTimeOffset.MinValue,
            InReplyTo = string.IsNullOrEmpty(env.InReplyTo) ? ReadInReplyTo(summary.Headers) : env.InReplyTo, References = ReadReferences(summary.Headers), Headers = ReadHeaders(summary.Headers),
            Flags = ImapService.ConvertFlags(summary.Flags ?? MailKit.MessageFlags.None),
            Folder = folder, TextBody = text, HtmlBody = html, Attachments = attachments, ContentTruncated = truncated,
            InlineParts = inlineParts, ToRecipients = MailParser.Contacts(env.To), CcRecipients = MailParser.Contacts(env.Cc),
            ReplyTo = MailParser.Contacts(env.ReplyTo)
        };

        async Task<List<ReceivedAttachment>> PartsAsync(IEnumerable<BodyPartBasic> parts, bool inline)
        {
            var items = new List<ReceivedAttachment>();
            foreach (var part in parts)
            {
                if (items.Count >= Math.Clamp(config.MaxAttachments, 1, 1000)) { truncated = true; break; }
                var item = Stub(part);
                if (includeAttachments)
                {
                    item = await ReadPartAsync(part, Math.Min(Math.Max(1, config.MaxAttachmentBytes), remaining), open, ct).ConfigureAwait(false);
                    if (item.Content is { } bytes) remaining -= bytes.Length;
                    truncated |= item.TooLarge;
                }
                items.Add(item with { IsInline = inline });
            }
            return items;
        }

        async Task<string?> BodyAsync(BodyPartText? body)
        {
            if (body is null) return null;
            var value = await ReadPartAsync(body, Math.Min(Math.Clamp(config.MaxBodyBytes, 1, 16_777_216), remaining), open, ct).ConfigureAwait(false);
            if (value.Content is not { } bytes) { truncated = true; return null; }
            remaining -= bytes.Length;
            System.Text.Encoding encoding;
            try { encoding = System.Text.Encoding.GetEncoding(body.ContentType.Charset ?? "utf-8"); }
            catch (ArgumentException) { encoding = System.Text.Encoding.UTF8; }
            return encoding.GetString(bytes);
        }
    }

    internal static IReadOnlyDictionary<string, string> ReadHeaders(HeaderList? headers)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers ?? [])
        {
            var name = AllowedHeaders.FirstOrDefault(a => a.Equals(header.Field, StringComparison.OrdinalIgnoreCase));
            if (name is not null && !values.ContainsKey(name)) values.Add(name, Clean(header.Value));
        }
        return values.AsReadOnly();

        static string Clean(string raw)
        {
            var value = raw.Trim();   // Header.Value is already decoded and unfolded
            if (value.Length <= MaxHeaderValueLength) return value;
            var length = char.IsHighSurrogate(value[MaxHeaderValueLength - 1]) ? MaxHeaderValueLength - 1 : MaxHeaderValueLength;
            return value[..length].TrimEnd();
        }
    }

    // Some servers (GreenMail) leave In-Reply-To out of the envelope although the message has the header.
    private static string? ReadInReplyTo(HeaderList? headers) =>
        headers?[HeaderId.InReplyTo] is { } header ? MimeUtils.EnumerateReferences(header).FirstOrDefault() : null;

    internal static string? ReadReferences(HeaderList? headers)
    {
        if (headers?[HeaderId.References] is not { } header) return null;
        var ids = MimeUtils.EnumerateReferences(header).Select(id => $"<{id}>").ToList();
        if (ids.Count == 0) return null;
        var all = string.Join(' ', ids);
        if (all.Length <= MaxReferencesLength) return all;

        // Keep the thread root and the newest IDs, which are what a reply is matched on.
        var room = MaxReferencesLength - ids[0].Length;
        if (room < 0) return null;
        var first = ids.Count;
        while (first > 1 && ids[first - 1].Length + 1 <= room) room -= ids[--first].Length + 1;
        return string.Join(' ', ids.Skip(first).Prepend(ids[0]));
    }

    /// <summary>The leaf parts that are neither attachments nor one of the two bodies.</summary>
    internal static IEnumerable<BodyPartBasic> InlineParts(IMessageSummary summary)
    {
        if (summary.Body is null) return [];
        var text = summary.TextBody?.PartSpecifier;
        var html = summary.HtmlBody?.PartSpecifier;
        return summary.BodyParts.Where(part => !part.IsAttachment
            && part.PartSpecifier != text && part.PartSpecifier != html);
    }

    /// <summary>
    /// The IMAP section holding a part's content. The only part of a message that is not multipart has no number: asking
    /// for the empty section would return the whole message, headers and all.
    /// </summary>
    internal static string Section(BodyPartBasic part) => string.IsNullOrEmpty(part.PartSpecifier) ? "TEXT" : part.PartSpecifier;

    internal static ReceivedAttachment Stub(BodyPartBasic part) => new()
    {
        FileName = part.FileName, PartSpecifier = Section(part), ContentType = part.ContentType.MimeType, EncodedSize = part.Octets,
        ContentId = part.ContentId?.Trim().Trim('<', '>')
    };

    internal static async Task<ReceivedAttachment> ReadPartAsync(BodyPartBasic part, long budget,
        Func<BodyPartBasic, int, CancellationToken, Task<Stream>> open, CancellationToken ct)
    {
        var stub = Stub(part);
        if (budget <= 0) return stub with { TooLarge = true };
        budget = Math.Min(budget, 134_217_728);
        var wireLimit = (int)Math.Min(int.MaxValue, budget * 4 + 4096);
        // This is only an early refusal: bytes read and decoded are independently limited below.
        if (part.Octets > wireLimit) return stub with { TooLarge = true };
        try
        {
            var stream = await open(part, wireLimit, ct).ConfigureAwait(false);
            await using var streamLifetime = stream.ConfigureAwait(false);
            using var bounded = new ImapBoundedReadStream(stream, wireLimit);
            using var fallback = stream.CanSeek ? null : new MemoryStream();
            if (fallback is not null)
            {
                await bounded.CopyToAsync(fallback, ct).ConfigureAwait(false);
                fallback.Position = 0;
            }
            using var mime = new MimePart(part.ContentType) { Content = new MimeContent(fallback ?? (Stream)bounded, Encoding(part.ContentTransferEncoding)) };
            var decoded = await ImapService.ReadAttachmentAsync(mime, budget, ct).ConfigureAwait(false);
            return stub with { Size = decoded.Size, Content = decoded.Content, TooLarge = decoded.TooLarge };
        }
        catch (ImapBudgetException) { return stub with { TooLarge = true }; }
    }

    private static ContentEncoding Encoding(string? name) => name?.ToLowerInvariant() switch
    {
        "base64" => ContentEncoding.Base64, "quoted-printable" => ContentEncoding.QuotedPrintable,
        "7bit" => ContentEncoding.SevenBit, "8bit" => ContentEncoding.EightBit, "binary" => ContentEncoding.Binary,
        "x-uuencode" or "uuencode" => ContentEncoding.UUEncode, _ => ContentEncoding.Unspecified
    };
}
