using CL.Mail.Models;
using CodeLogic.Core.Results;
using MailKit;
using MailKit.Search;

namespace CL.Mail.Services;

// Incremental reading: folder counters and the messages that follow a known UID.
public sealed partial class ImapService
{
    /// <summary>The counters of a folder, including its UIDVALIDITY and next UID.</summary>
    public async Task<Result<MailFolderStatus>> GetFolderStatusAsync(string folder, CancellationToken cancellationToken = default) =>
        await OnFolderAsync<MailFolderStatus>(folder, FolderAccess.None, $"Error reading the status of '{folder}'", async (_, target) =>
        {
            // STATUS is not meant for the selected folder.
            if (target.IsOpen) await target.CloseAsync(false, cancellationToken).ConfigureAwait(false);
            await target.StatusAsync(CounterItems, cancellationToken).ConfigureAwait(false);
            return new MailFolderStatus(target.FullName, target.UidValidity,
                target.UidNext is { } next && next.IsValid ? next.Id : 0, target.Count, target.Unread);
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Fetches the messages with a UID above <paramref name="afterUid"/>, oldest first, so a poller never misses or
    /// repeats one. Start with 0, then pass <see cref="MailFolderPage.LastUid"/> and
    /// <see cref="MailFolderPage.UidValidity"/> to the next call.
    /// </summary>
    /// <param name="folder">IMAP folder path.</param>
    /// <param name="afterUid">The highest UID already handled.</param>
    /// <param name="uidValidity">The UIDVALIDITY that <paramref name="afterUid"/> belongs to; <c>null</c> skips the check.</param>
    /// <param name="maxCount">Most messages to return.</param>
    /// <param name="includeBody">Fetch bodies and list attachments.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The batch, or a <see cref="ConflictError"/> with code <see cref="MailErrorCodes.UidValidityChanged"/> when the
    /// folder was recreated: then start again from 0. Its <see cref="Error.Details"/> is the current UIDVALIDITY.
    /// </returns>
    public async Task<Result<MailFolderPage>> FetchMessagesAfterAsync(string folder, uint afterUid, uint? uidValidity = null,
        int maxCount = 100, bool includeBody = false, CancellationToken cancellationToken = default) =>
        await OnFolderAsync<MailFolderPage>(folder, FolderAccess.ReadOnly, $"Error fetching new messages from '{folder}'", async (client, target) =>
        {
            // A folder selected by an earlier call knows about new mail only after the server is asked.
            await client.NoOpAsync(cancellationToken).ConfigureAwait(false);
            if (uidValidity is { } expected && expected != target.UidValidity)
                return MailErrors.Conflict(MailErrorCodes.UidValidityChanged,
                    $"The UIDs of '{folder}' are no longer valid", target.UidValidity.ToString(System.Globalization.CultureInfo.InvariantCulture));

            var newer = await UidsAboveAsync(target, afterUid, cancellationToken).ConfigureAwait(false);
            var batch = newer.Take(Math.Clamp(maxCount, 1, 1000)).ToList();
            var messages = new List<ReceivedMessage>();
            if (batch.Count > 0)
            {
                var summaries = await target.FetchAsync(batch, ImapMessageReader.SummaryRequest(includeBody), cancellationToken).ConfigureAwait(false);
                foreach (var summary in summaries.OrderBy(s => s.UniqueId.Id))
                    messages.Add(await ConvertSummaryAsync(target, summary, includeBody, cancellationToken).ConfigureAwait(false));
            }

            return new MailFolderPage
            {
                UidValidity = target.UidValidity,
                Messages = messages.AsReadOnly(),
                LastUid = batch.Count > 0 ? batch[^1].Id : afterUid,
                HasMore = newer.Count > batch.Count
            };
        }, cancellationToken).ConfigureAwait(false);

    private static async Task<List<UniqueId>> UidsAboveAsync(IMailFolder folder, uint afterUid, CancellationToken cancellationToken)
    {
        if (afterUid >= uint.MaxValue - 1 || folder.Count == 0) return [];
        var range = new UniqueIdRange(new UniqueId(afterUid + 1), UniqueId.MaxValue);
        var found = await folder.SearchAsync(SearchQuery.Uids(range), cancellationToken).ConfigureAwait(false);
        // "n:*" always includes the last message, even when its UID is below n.
        return found.Where(uid => uid.Id > afterUid).OrderBy(uid => uid.Id).ToList();
    }
}
