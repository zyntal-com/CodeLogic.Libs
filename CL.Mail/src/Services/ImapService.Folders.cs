using CL.Mail.Models;
using CodeLogic.Core.Results;
using MailKit;
using MailKit.Net.Imap;
using ModelMailFolder = CL.Mail.Models.MailFolder;

namespace CL.Mail.Services;

// Folder operations: list, create, delete, rename.
public sealed partial class ImapService
{
    /// <summary>
    /// Lists every folder of the account, at any depth, subscribed or not, with INBOX first. A folder that only holds
    /// other folders has <see cref="ModelMailFolder.CanSelect"/> false. Shared and public folders are not listed.
    /// </summary>
    public async Task<Result<IReadOnlyList<ModelMailFolder>>> ListFoldersAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var _ = await LockAsync(cancellationToken).ConfigureAwait(false);
            var client = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

            var others = await AllFoldersAsync(client, cancellationToken).ConfigureAwait(false);
            var folders = new List<ModelMailFolder>();

            // INBOX
            var inbox = client.Inbox ?? throw new InvalidOperationException("IMAP client Inbox is null");
            await inbox.StatusAsync(CounterItems, cancellationToken).ConfigureAwait(false);
            folders.Add(ToModel(inbox, inbox.Count, inbox.Unread, canSelect: true));

            foreach (var f in others)
            {
                try
                {
                    var canSelect = !f.Attributes.HasFlag(FolderAttributes.NoSelect);
                    var msgCount = 0; var unread = 0;
                    if (canSelect)
                    {
                        await f.StatusAsync(CounterItems, cancellationToken).ConfigureAwait(false);
                        msgCount = f.Count; unread = f.Unread;
                    }
                    folders.Add(ToModel(f, msgCount, unread, canSelect));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.Warning($"Could not stat folder '{f.FullName}': {ex.Message}");
                }
            }

            return Result<IReadOnlyList<ModelMailFolder>>.Success(folders.AsReadOnly());
        }
        catch (Exception ex)
        {
            return Fail(ex, "Error listing folders");
        }
    }

    /// <summary>Every existing folder of the personal namespace but INBOX. Caller holds the gate.</summary>
    private static async Task<List<IMailFolder>> AllFoldersAsync(ImapClient client, CancellationToken cancellationToken)
    {
        var folders = await client.GetFoldersAsync(client.PersonalNamespaces[0], false, cancellationToken).ConfigureAwait(false);
        return folders.Where(folder => !folder.Attributes.HasFlag(FolderAttributes.NonExistent)
            && !folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private const StatusItems CounterItems = StatusItems.Count | StatusItems.Unread | StatusItems.UidValidity | StatusItems.UidNext;

    private static ModelMailFolder ToModel(IMailFolder folder, int count, int unread, bool canSelect) => new()
    {
        Name = folder.Name,
        FullName = folder.FullName,
        MessageCount = count,
        UnreadCount = unread,
        CanSelect = canSelect,
        UidValidity = canSelect ? folder.UidValidity : 0,
        UidNext = canSelect && folder.UidNext is { } next && next.IsValid ? next.Id : 0,
        SpecialUse = SpecialUseOf(folder.Attributes)
    };

    /// <summary>Creates a new mail folder by name.</summary>
    public async Task<Result> CreateFolderAsync(string name, CancellationToken cancellationToken = default)
    {
        try
        {
            using var _ = await LockAsync(cancellationToken).ConfigureAwait(false);
            var client = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            var personal = client.GetFolder(client.PersonalNamespaces[0]);
            await personal.CreateAsync(name, true, cancellationToken).ConfigureAwait(false);
            _logger?.Info($"Created folder: {name}");
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Error creating folder '{name}'");
        }
    }

    /// <summary>Deletes a folder by its full IMAP path.</summary>
    public async Task<Result> DeleteFolderAsync(string fullName, CancellationToken cancellationToken = default)
    {
        try
        {
            using var _ = await LockAsync(cancellationToken).ConfigureAwait(false);
            var client = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            var folder = await GetImapFolderAsync(client, fullName, FolderAccess.None, cancellationToken).ConfigureAwait(false);
            if (folder is null) return MailErrors.NotFound(MailErrorCodes.FolderNotFound, $"Folder '{fullName}' not found");
            await folder.DeleteAsync(cancellationToken).ConfigureAwait(false);
            _logger?.Info($"Deleted folder: {fullName}");
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Error deleting folder '{fullName}'");
        }
    }

    /// <summary>Renames a folder.</summary>
    public async Task<Result> RenameFolderAsync(string oldName, string newName, CancellationToken cancellationToken = default)
    {
        try
        {
            using var _ = await LockAsync(cancellationToken).ConfigureAwait(false);
            var client = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            var folder = await GetImapFolderAsync(client, oldName, FolderAccess.None, cancellationToken).ConfigureAwait(false);
            if (folder is null) return MailErrors.NotFound(MailErrorCodes.FolderNotFound, $"Folder '{oldName}' not found");
            if (folder.ParentFolder is null) return MailErrors.Internal(MailErrorCodes.ImapError, $"Folder '{oldName}' has no parent folder");
            await folder.RenameAsync(folder.ParentFolder, newName, cancellationToken).ConfigureAwait(false);
            _logger?.Info($"Renamed folder: {oldName} → {newName}");
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Error renaming folder '{oldName}'");
        }
    }
}
