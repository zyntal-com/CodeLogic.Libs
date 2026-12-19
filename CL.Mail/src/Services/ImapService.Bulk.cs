using CL.Mail.Models;
using CodeLogic.Core.Results;
using MailKit;
using ModelMsgFlags = CL.Mail.Models.MessageFlags;

namespace CL.Mail.Services;

// The message operations for many UIDs in one command.
public sealed partial class ImapService
{
    /// <summary>Moves several messages.</summary>
    /// <returns>
    /// Old UID to new UID in the destination; empty when the server does not report them (no UIDPLUS). UIDs that do not
    /// exist are ignored.
    /// </returns>
    public Task<Result<IReadOnlyDictionary<uint, uint>>> MoveMessagesAsync(string source, IEnumerable<uint> uids,
        string destination, CancellationToken cancellationToken = default) =>
        TransferAsync(source, uids, destination, move: true, cancellationToken);

    /// <summary>Copies several messages. Returns old UID to new UID like <see cref="MoveMessagesAsync"/>.</summary>
    public Task<Result<IReadOnlyDictionary<uint, uint>>> CopyMessagesAsync(string source, IEnumerable<uint> uids,
        string destination, CancellationToken cancellationToken = default) =>
        TransferAsync(source, uids, destination, move: false, cancellationToken);

    private async Task<Result<IReadOnlyDictionary<uint, uint>>> TransferAsync(string source, IEnumerable<uint> uids,
        string destination, bool move, CancellationToken cancellationToken)
    {
        var set = ToUniqueIds(uids);
        var access = move ? FolderAccess.ReadWrite : FolderAccess.ReadOnly;
        return await OnFolderAsync<IReadOnlyDictionary<uint, uint>>(source, access, $"Error {(move ? "moving" : "copying")} messages",
            async (client, folder) =>
            {
                var target = await GetImapFolderAsync(client, destination, FolderAccess.None, cancellationToken).ConfigureAwait(false);
                if (target is null) return MailErrors.NotFound(MailErrorCodes.FolderNotFound, $"Destination '{destination}' not found");

                var moved = new Dictionary<uint, uint>();
                if (set.Count > 0)
                {
                    var map = move
                        ? await folder.MoveToAsync(set, target, cancellationToken).ConfigureAwait(false)
                        : await folder.CopyToAsync(set, target, cancellationToken).ConfigureAwait(false);
                    foreach (var pair in map) moved[pair.Key.Id] = pair.Value.Id;
                    _logger?.Info($"{(move ? "Moved" : "Copied")} {set.Count} message(s) from '{source}' to '{destination}'");
                }
                return moved;
            }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Permanently deletes several messages, leaving other messages marked \Deleted alone.</summary>
    /// <returns>The number of UIDs the command covered.</returns>
    public async Task<Result<int>> DeleteMessagesAsync(string folder, IEnumerable<uint> uids, CancellationToken cancellationToken = default)
    {
        var set = ToUniqueIds(uids);
        return await OnFolderAsync<int>(folder, FolderAccess.ReadWrite, $"Error deleting messages from '{folder}'", async (_, target) =>
        {
            if (set.Count > 0)
            {
                await target.AddFlagsAsync(set, MailKit.MessageFlags.Deleted, true, cancellationToken).ConfigureAwait(false);
                await target.ExpungeAsync(set, cancellationToken).ConfigureAwait(false);
                _logger?.Info($"Deleted {set.Count} message(s) from '{folder}'");
            }
            return set.Count;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds or removes flags on several messages.</summary>
    /// <returns>The number of UIDs the command covered.</returns>
    public async Task<Result<int>> SetMessagesFlagsAsync(string folder, IEnumerable<uint> uids, ModelMsgFlags flags,
        bool add = true, CancellationToken cancellationToken = default)
    {
        var set = ToUniqueIds(uids);
        return await OnFolderAsync<int>(folder, FolderAccess.ReadWrite, $"Error setting flags in '{folder}'", async (_, target) =>
        {
            if (set.Count > 0)
            {
                if (add) await target.AddFlagsAsync(set, ToMailKitFlags(flags), true, cancellationToken).ConfigureAwait(false);
                else await target.RemoveFlagsAsync(set, ToMailKitFlags(flags), true, cancellationToken).ConfigureAwait(false);
            }
            return set.Count;
        }, cancellationToken).ConfigureAwait(false);
    }

    // UID 0 does not exist; duplicates would only bloat the command.
    private static List<UniqueId> ToUniqueIds(IEnumerable<uint> uids)
    {
        ArgumentNullException.ThrowIfNull(uids);
        return uids.Where(uid => uid != 0).Distinct().Order().Select(uid => new UniqueId(uid)).ToList();
    }
}
