using CL.Mail.Models;
using CodeLogic.Core.Results;
using MimeKit;

namespace CL.Mail.Services;

/// <summary>Turns a raw message (an <c>.eml</c> file, a downloaded or POP3 message) into a <see cref="ReceivedMessage"/>.</summary>
public static class MailParser
{
    /// <summary>
    /// Parses one message within the given limits. A body or attachment over a limit is left out and marks the message
    /// <see cref="ReceivedMessage.ContentTruncated"/>.
    /// </summary>
    /// <param name="eml">The raw message; read to its end.</param>
    /// <param name="limits">Size limits; <c>null</c> uses the defaults.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<Result<ReceivedMessage>> ParseAsync(Stream eml, MailReadLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eml);
        limits ??= new MailReadLimits();
        try
        {
            var loaded = await LoadAsync(eml, limits, cancellationToken).ConfigureAwait(false);
            if (loaded.IsFailure) return loaded.Error!;
            using var mime = loaded.Value!;
            return await ConvertAsync(mime, limits, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return MailErrors.Cancelled(); }
        catch (Exception ex) when (ex is FormatException or IOException)
        {
            return MailErrors.Validation(MailErrorCodes.InvalidMessage, "The message could not be parsed", ex.GetType().Name);
        }
    }

    /// <summary>Loads a message, reading no more than twice the decoded budget.</summary>
    internal static async Task<Result<MimeMessage>> LoadAsync(Stream eml, MailReadLimits limits, CancellationToken cancellationToken)
    {
        var most = Math.Clamp(limits.MaxMessageBytes, 1, 134_217_728) * 2 + 65_536;
        using var raw = new MemoryStream();
        var buffer = new byte[81_920];
        int read;
        try
        {
            while ((read = await eml.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (raw.Length + read > most)
                    return MailErrors.Validation(MailErrorCodes.MessageTooLarge, "The message is larger than the limit allows");
                raw.Write(buffer, 0, read);
            }
        }
        catch (OperationCanceledException) { return MailErrors.Cancelled(); }
        catch (IOException ex)
        {
            return MailErrors.Validation(MailErrorCodes.InvalidMessage, "The message could not be read", ex.GetType().Name);
        }
        if (raw.Length == 0) return MailErrors.Validation(MailErrorCodes.InvalidMessage, "The message is empty");
        raw.Position = 0;
        try
        {
            var mime = await MimeMessage.LoadAsync(raw, cancellationToken).ConfigureAwait(false);
            if (mime.Headers.Count == 0)
            {
                mime.Dispose();
                return MailErrors.Validation(MailErrorCodes.InvalidMessage, "The data has no message headers");
            }
            return mime;
        }
        catch (OperationCanceledException) { return MailErrors.Cancelled(); }
        catch (FormatException ex)
        {
            return MailErrors.Validation(MailErrorCodes.InvalidMessage, "The message could not be parsed", ex.GetType().Name);
        }
    }

    internal static async Task<ReceivedMessage> ConvertAsync(MimeMessage mime, MailReadLimits limits, CancellationToken cancellationToken)
    {
        var remaining = Math.Clamp(limits.MaxMessageBytes, 1, 134_217_728);
        var truncated = false;
        string? text = null, html = null;
        var attachments = new List<ReceivedAttachment>();
        var inline = new List<ReceivedAttachment>();
        var most = Math.Clamp(limits.MaxAttachments, 1, 1000);

        foreach (var entity in mime.BodyParts)
        {
            if (entity is TextPart body && !body.IsAttachment && (body.IsPlain && text is null || body.IsHtml && html is null))
            {
                var value = body.Text;
                var size = (long)System.Text.Encoding.UTF8.GetByteCount(value);
                if (size > Math.Min(limits.MaxBodyBytes, remaining)) { truncated = true; continue; }
                remaining -= size;
                if (body.IsPlain) text = value; else html = value;
                continue;
            }

            var list = entity.IsAttachment ? attachments : inline;
            if (list.Count >= most) { truncated = true; continue; }
            var item = await ReadAsync(entity, Math.Min(limits.MaxAttachmentBytes, remaining), cancellationToken).ConfigureAwait(false);
            if (item.Content is { } bytes) remaining -= bytes.Length;
            truncated |= item.TooLarge;
            list.Add(item with { IsInline = !entity.IsAttachment, ContentId = entity.ContentId });
        }

        var from = mime.From.Mailboxes.FirstOrDefault();
        var replyTo = mime.ReplyTo.Count > 0 ? mime.ReplyTo : mime.From;
        return new ReceivedMessage
        {
            MessageId = mime.MessageId,
            InReplyTo = mime.InReplyTo,
            References = ImapMessageReader.ReadReferences(mime.Headers),
            Headers = ImapMessageReader.ReadHeaders(mime.Headers),
            From = from?.Address,
            FromName = from?.Name,
            To = mime.To.Mailboxes.Select(m => m.Address).ToList(),
            Cc = mime.Cc.Mailboxes.Select(m => m.Address).ToList(),
            ToRecipients = Contacts(mime.To),
            CcRecipients = Contacts(mime.Cc),
            ReplyTo = Contacts(replyTo),
            Subject = mime.Subject,
            Date = mime.Date,
            TextBody = text,
            HtmlBody = html,
            Attachments = attachments,
            InlineParts = inline,
            ContentTruncated = truncated
        };
    }

    internal static IReadOnlyList<MailContact> Contacts(InternetAddressList? list) =>
        list?.Mailboxes.Select(m => new MailContact(m.Address, m.Name)).ToList() ?? [];

    private static async Task<ReceivedAttachment> ReadAsync(MimeEntity entity, long budget, CancellationToken cancellationToken)
    {
        if (budget <= 0)
            return new ReceivedAttachment { FileName = NameOf(entity), ContentType = entity.ContentType.MimeType, TooLarge = true };

        if (entity is MimePart part)
            return await ImapService.ReadAttachmentAsync(part, budget, cancellationToken).ConfigureAwait(false);

        // An attached message: its content is the message itself.
        using var content = new MemoryStream();
        if (entity is MessagePart { Message: { } message })
            await message.WriteToAsync(content, cancellationToken).ConfigureAwait(false);
        var fits = content.Length <= budget;
        return new ReceivedAttachment
        {
            FileName = NameOf(entity),
            ContentType = entity.ContentType.MimeType,
            Size = content.Length,
            Content = fits ? content.ToArray() : null,
            TooLarge = !fits
        };

        static string? NameOf(MimeEntity e) => e.ContentDisposition?.FileName ?? e.ContentType.Name;
    }
}
