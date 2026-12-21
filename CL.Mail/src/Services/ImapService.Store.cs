using CL.Mail.Models;
using CodeLogic.Core.Results;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;
using ModelMailFolder = CL.Mail.Models.MailFolder;
using ModelMsgFlags = CL.Mail.Models.MessageFlags;

namespace CL.Mail.Services;

// Raw messages, saving sent mail and drafts, and the special-purpose folders.
public sealed partial class ImapService
{
    /// <summary>
    /// Writes the raw message (<c>.eml</c>) to <paramref name="destination"/> without marking it read. Parse it with
    /// <see cref="MailParser"/>, <see cref="SecureMailReader"/> or <see cref="MailBounceParser"/>.
    /// </summary>
    /// <param name="folder">IMAP folder.</param>
    /// <param name="uid">Message UID.</param>
    /// <param name="destination">Stream the bytes are written to.</param>
    /// <param name="maxBytes">Largest message to download; <c>null</c> uses <see cref="ImapConfig.MaxMessageBytes"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of bytes written.</returns>
    public async Task<Result<long>> DownloadMessageAsync(string folder, uint uid, Stream destination, long? maxBytes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var limit = Math.Clamp(maxBytes ?? _config.MaxMessageBytes, 1, int.MaxValue - 1);
        if (uid == 0) return MailErrors.NotFound(MailErrorCodes.MessageNotFound, "Message UID 0 does not exist");

        return await OnFolderAsync<long>(folder, FolderAccess.ReadOnly, $"Error downloading UID {uid}", async (_, target) =>
        {
            var summary = (await target.FetchAsync([new UniqueId(uid)], MessageSummaryItems.UniqueId | MessageSummaryItems.Size,
                cancellationToken).ConfigureAwait(false)).FirstOrDefault();
            if (summary is null) return MailErrors.NotFound(MailErrorCodes.MessageNotFound, $"Message UID {uid} not found");
            var tooLarge = MailErrors.Validation(MailErrorCodes.MessageTooLarge, $"Message UID {uid} is larger than {limit} bytes");
            if (summary.Size > limit) return tooLarge;

            // The declared size is not trusted: the transfer is limited as well.
            try
            {
                var content = await target.GetStreamAsync(new UniqueId(uid), string.Empty, cancellationToken,
                    new ImapTransferLimit(limit)).ConfigureAwait(false);
                await using var lifetime = content.ConfigureAwait(false);
                if (content.Length > limit) return tooLarge;
                await content.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                return content.Length;
            }
            catch (ImapBudgetException) { return tooLarge; }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stores a composed message in a folder, for example a copy in Sent or a draft. The message is validated and built
    /// as for sending; a draft may lack recipients. It gets <see cref="MailMessage.MessageId"/>, or a new Message-ID when
    /// that is unset; to file exactly what was sent use <c>MailLibrary.SendAndSaveAsync</c>.
    /// </summary>
    public async Task<Result<MailAppendResult>> AppendAsync(string folder, MailMessage message,
        ModelMsgFlags flags = ModelMsgFlags.Seen, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (SmtpService.ValidateMessage(message, AttachmentBaseDirectory, flags.HasFlag(ModelMsgFlags.Draft)) is { } invalid)
            return invalid;
        var composed = SmtpService.CreateMime(message, dkim: null, _logger);
        if (composed.IsFailure) return composed.Error!;
        using var mime = composed.Value!;
        return await AppendMimeAsync(folder, mime, flags, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stores a raw message (<c>.eml</c>) in a folder, for example to restore an archive.</summary>
    public async Task<Result<MailAppendResult>> AppendRawAsync(string folder, Stream eml,
        ModelMsgFlags flags = ModelMsgFlags.Seen, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eml);
        var loaded = await MailParser.LoadAsync(eml, new MailReadLimits { MaxMessageBytes = _config.MaxMessageBytes }, cancellationToken)
            .ConfigureAwait(false);
        if (loaded.IsFailure) return loaded.Error!;
        using var mime = loaded.Value!;
        var stored = await AppendMimeAsync(folder, mime, flags, cancellationToken).ConfigureAwait(false);
        return stored.IsFailure ? stored : stored.Value! with { MessageId = null };
    }

    internal async Task<Result<MailAppendResult>> AppendMimeAsync(string folder, MimeMessage mime, ModelMsgFlags flags,
        CancellationToken cancellationToken) =>
        await OnFolderAsync<MailAppendResult>(folder, FolderAccess.None, $"Error saving a message to '{folder}'", async (_, target) =>
        {
            var uid = await target.AppendAsync(mime, ToMailKitFlags(flags), cancellationToken).ConfigureAwait(false);
            return new MailAppendResult(target.FullName, uid?.Id, mime.MessageId);
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Finds the folder the server uses for a purpose: the one it declares (SPECIAL-USE), else one with a usual name
    /// such as <c>Sent Items</c>. The counters of the result are not filled; use <see cref="GetFolderStatusAsync"/>.
    /// </summary>
    public async Task<Result<ModelMailFolder>> GetSpecialFolderAsync(MailSpecialFolder kind, CancellationToken cancellationToken = default)
    {
        try
        {
            using var _ = await LockAsync(cancellationToken).ConfigureAwait(false);
            var client = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            var folders = await AllFoldersAsync(client, cancellationToken).ConfigureAwait(false);
            var selectable = folders.Where(f => !f.Attributes.HasFlag(FolderAttributes.NoSelect)).ToList();

            var found = selectable.FirstOrDefault(f => SpecialUseOf(f.Attributes) == kind);
            if (found is null && (client.Capabilities.Contains(ImapCapability.SpecialUse) || client.Capabilities.Contains(ImapCapability.XList)))
                found = client.GetFolder(ToSpecialFolder(kind));
            // By name only at the top or directly under INBOX: a "Sent" deeper down is somebody's own folder.
            var root = client.PersonalNamespaces[0].Path.TrimEnd(client.PersonalNamespaces[0].DirectorySeparator);
            var candidates = selectable
                .Where(f => Depth(f) is 0 or 1)
                .OrderBy(Depth)
                .ToList();
            found ??= UsualNames(kind)
                .Select(name => candidates.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(f => f is not null);

            int Depth(IMailFolder folder)
            {
                var parent = folder.ParentFolder?.FullName ?? "";
                if (parent.Length == 0 || parent.Equals(root, StringComparison.OrdinalIgnoreCase)) return 0;
                return parent.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
            }

            return found is null
                ? MailErrors.NotFound(MailErrorCodes.FolderNotFound, $"The server has no {kind} folder")
                : new ModelMailFolder { Name = found.Name, FullName = found.FullName, CanSelect = true, SpecialUse = kind };
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Error finding the {kind} folder");
        }
    }

    private static MailSpecialFolder? SpecialUseOf(FolderAttributes attributes) =>
        attributes.HasFlag(FolderAttributes.Sent) ? MailSpecialFolder.Sent
        : attributes.HasFlag(FolderAttributes.Drafts) ? MailSpecialFolder.Drafts
        : attributes.HasFlag(FolderAttributes.Trash) ? MailSpecialFolder.Trash
        : attributes.HasFlag(FolderAttributes.Junk) ? MailSpecialFolder.Junk
        : attributes.HasFlag(FolderAttributes.Archive) ? MailSpecialFolder.Archive
        : null;

    private static SpecialFolder ToSpecialFolder(MailSpecialFolder kind) => kind switch
    {
        MailSpecialFolder.Sent => SpecialFolder.Sent,
        MailSpecialFolder.Drafts => SpecialFolder.Drafts,
        MailSpecialFolder.Trash => SpecialFolder.Trash,
        MailSpecialFolder.Junk => SpecialFolder.Junk,
        MailSpecialFolder.Archive => SpecialFolder.Archive,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown special folder")
    };

    private static string[] UsualNames(MailSpecialFolder kind) => kind switch
    {
        MailSpecialFolder.Sent => ["Sent", "Sent Items", "Sent Messages", "Sent Mail"],
        MailSpecialFolder.Drafts => ["Drafts", "Draft"],
        MailSpecialFolder.Trash => ["Trash", "Deleted Items", "Deleted Messages", "Bin"],
        MailSpecialFolder.Junk => ["Junk", "Spam", "Junk Email", "Junk E-mail"],
        MailSpecialFolder.Archive => ["Archive", "Archives"],
        _ => []
    };
}
