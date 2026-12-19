using CL.Mail.Models;
using CodeLogic.Core.Results;
using MimeKit;

namespace CL.Mail.Services;

/// <summary>What a delivery status notification says about one recipient.</summary>
/// <param name="Address">The recipient the report is about.</param>
/// <param name="Action"><c>failed</c>, <c>delayed</c>, <c>delivered</c>, <c>relayed</c> or <c>expanded</c>.</param>
/// <param name="Status">Enhanced status code such as <c>5.1.1</c>.</param>
/// <param name="Diagnostic">The remote server's explanation.</param>
public sealed record MailBounceRecipient(string Address, string Action, string? Status, string? Diagnostic)
{
    /// <summary>True when delivery failed for good (action <c>failed</c> with a 5.x.x status).</summary>
    public bool IsPermanent => Action == "failed" && Status?.StartsWith('5') == true;
}

/// <summary>A parsed delivery status notification (RFC 3464).</summary>
/// <param name="OriginalMessageId">Message-ID of the mail that bounced, when the report includes it.</param>
/// <param name="ReportingServer">The server that wrote the report.</param>
/// <param name="Recipients">One entry per reported recipient.</param>
public sealed record MailBounce(string? OriginalMessageId, string? ReportingServer, IReadOnlyList<MailBounceRecipient> Recipients);

/// <summary>Recognises standard bounce messages. A server's free-text bounce without a status part is not recognised.</summary>
public static class MailBounceParser
{
    /// <summary>
    /// Parses a raw message as a delivery status notification. Fails with <see cref="MailErrorCodes.NotABounce"/> when it
    /// is something else.
    /// </summary>
    public static async Task<Result<MailBounce>> ParseAsync(Stream eml, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eml);
        try
        {
            var loaded = await MailParser.LoadAsync(eml, new MailReadLimits(), cancellationToken).ConfigureAwait(false);
            if (loaded.IsFailure) return loaded.Error!;
            using var mime = loaded.Value!;

            if (mime.Body is not Multipart report
                || !report.ContentType.IsMimeType("multipart", "report")
                || report.OfType<MessageDeliveryStatus>().FirstOrDefault() is not { } status)
                return MailErrors.NotFound(MailErrorCodes.NotABounce, "The message is not a delivery status notification");

            var groups = status.StatusGroups;
            var recipients = new List<MailBounceRecipient>();
            foreach (var group in groups.Skip(1))
            {
                var address = Field(group, "Final-Recipient") ?? Field(group, "Original-Recipient");
                if (address is null) continue;
                recipients.Add(new MailBounceRecipient(
                    AfterType(address).Trim().Trim('<', '>'),
                    (Field(group, "Action") ?? "").Trim().ToLowerInvariant(),
                    Field(group, "Status")?.Trim(),
                    Field(group, "Diagnostic-Code") is { } diagnostic ? AfterType(diagnostic).Trim() : null));
            }

            string? original = report.OfType<MessagePart>().FirstOrDefault()?.Message?.MessageId;
            if (original is null && report.OfType<MimePart>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "rfc822-headers")) is { Content: { } content })
            {
                using var decoded = new MemoryStream();
                await content.DecodeToAsync(decoded, cancellationToken).ConfigureAwait(false);
                decoded.Position = 0;
                var headers = await HeaderList.LoadAsync(decoded, cancellationToken).ConfigureAwait(false);
                original = headers[HeaderId.MessageId]?.Trim().Trim('<', '>');
            }

            var server = groups.Count > 0 ? Field(groups[0], "Reporting-MTA") : null;
            return new MailBounce(original, server is null ? null : AfterType(server).Trim(), recipients.AsReadOnly());
        }
        catch (OperationCanceledException) { return MailErrors.Cancelled(); }
        catch (Exception ex) when (ex is FormatException or IOException)
        {
            return MailErrors.Validation(MailErrorCodes.InvalidMessage, "The message could not be parsed", ex.GetType().Name);
        }

        static string? Field(HeaderList headers, string name) => headers[name];

        // "rfc822; user@example.com" and "smtp; 550 no such user" carry a type before the value.
        static string AfterType(string value) => value.IndexOf(';') is var at and >= 0 ? value[(at + 1)..] : value;
    }
}
