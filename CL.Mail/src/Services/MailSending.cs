using CL.Mail.Models;
using CodeLogic.Core.Results;
using MimeKit;

namespace CL.Mail.Services;

/// <summary>Sends a message and files the same bytes, so the copy carries the Message-ID that was sent.</summary>
internal static class MailSending
{
    public static async Task<Result<MailSendAndSaveResult>> SendAndSaveAsync(SmtpService smtp, ImapService imap,
        MailMessage message, string? folder, CancellationToken cancellationToken)
    {
        var composed = smtp.Compose(message);
        if (composed.IsFailure) return composed.Error!;
        using MimeMessage mime = composed.Value!;

        var sent = await smtp.SendMimeAsync(mime, cancellationToken).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;

        if (folder is null)
        {
            var found = await imap.GetSpecialFolderAsync(MailSpecialFolder.Sent, cancellationToken).ConfigureAwait(false);
            if (found.IsFailure) return new MailSendAndSaveResult(sent.Value!, null, found.Error);
            folder = found.Value!.FullName;
        }

        var saved = await imap.AppendMimeAsync(folder, mime, MessageFlags.Seen, cancellationToken).ConfigureAwait(false);
        return saved.IsFailure
            ? new MailSendAndSaveResult(sent.Value!, null, saved.Error)
            : new MailSendAndSaveResult(sent.Value!, saved.Value!, null);
    }
}
