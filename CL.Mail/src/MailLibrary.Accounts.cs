using CL.Mail.Models;
using CL.Mail.Services;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.Mail;

// Named accounts, POP3, and sending with a copy in the Sent folder.
public sealed partial class MailLibrary
{
    private sealed record Account(MailAccountConfig Config, SmtpService? Smtp, ImapService? Imap, Pop3Service? Pop3);

    private Dictionary<string, Account> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private Pop3Service? _pop3;

    /// <summary>Names of the further accounts in <see cref="MailConfig.Accounts"/>.</summary>
    public IReadOnlyCollection<string> AccountNames => _accounts.Keys;

    /// <summary>Returns the <see cref="Pop3Service"/> of the default account.</summary>
    /// <exception cref="InvalidOperationException">POP3 is not configured or the library is not initialized.</exception>
    public Pop3Service Pop3 => _pop3 ?? throw new InvalidOperationException(
        "POP3 is not configured. Set the Pop3 section in config.mail.json.");

    /// <summary>Returns true when the default account has POP3 configured.</summary>
    public bool HasPop3 => _pop3 is not null;

    /// <summary>The SMTP service of an account; <c>null</c> or empty is the default account.</summary>
    /// <exception cref="InvalidOperationException">The account does not exist or has no SMTP settings.</exception>
    public SmtpService GetSmtp(string? account) => string.IsNullOrEmpty(account) ? Smtp
        : Find(account).Smtp ?? throw new InvalidOperationException($"Mail account '{account}' has no Smtp settings.");

    /// <summary>The IMAP service of an account; <c>null</c> or empty is the default account.</summary>
    /// <exception cref="InvalidOperationException">The account does not exist or has no IMAP settings.</exception>
    public ImapService GetImap(string? account) => string.IsNullOrEmpty(account) ? Imap
        : Find(account).Imap ?? throw new InvalidOperationException($"Mail account '{account}' has no Imap settings.");

    /// <summary>The POP3 service of an account; <c>null</c> or empty is the default account.</summary>
    /// <exception cref="InvalidOperationException">The account does not exist or has no POP3 settings.</exception>
    public Pop3Service GetPop3(string? account) => string.IsNullOrEmpty(account) ? Pop3
        : Find(account).Pop3 ?? throw new InvalidOperationException($"Mail account '{account}' has no Pop3 settings.");

    /// <summary>A <see cref="MailBuilder"/> whose default sender is the account's.</summary>
    public MailBuilder CreateMessage(string? account)
    {
        if (string.IsNullOrEmpty(account)) return CreateMessage();
        var config = Find(account).Config;
        return new MailBuilder(config.DefaultFromEmail, config.DefaultFromName);
    }

    /// <summary>
    /// Sends a message and stores the same bytes, with the same Message-ID, in the account's Sent folder over IMAP. A
    /// failure means nothing was sent. When only storing fails, the call succeeds and
    /// <see cref="MailSendAndSaveResult.SaveError"/> says why.
    /// </summary>
    /// <remarks>Some providers (Gmail, Microsoft 365) store sent mail themselves; there, use <c>SendAsync</c> alone.</remarks>
    /// <param name="message">The message.</param>
    /// <param name="account">Account name; <c>null</c> for the default account.</param>
    /// <param name="folder">Folder for the copy; <c>null</c> finds the Sent folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<Result<MailSendAndSaveResult>> SendAndSaveAsync(MailMessage message, string? account = null,
        string? folder = null, CancellationToken cancellationToken = default) =>
        MailSending.SendAndSaveAsync(GetSmtp(account), GetImap(account), message, folder, cancellationToken);

    private Account Find(string name) => _accounts.TryGetValue(name, out var account)
        ? account
        : throw new InvalidOperationException($"There is no mail account '{name}'.");

    private static Account BuildAccount(LibraryContext context, MailAccountConfig config)
    {
        var smtp = config.Smtp is null ? null : new SmtpService(config.Smtp, context.Logger);
        var imap = config.Imap is null ? null : new ImapService(config.Imap, context.Logger)
        {
            AttachmentBaseDirectory = config.Smtp?.AttachmentBaseDirectory
        };
        var pop3 = config.Pop3 is null ? null : new Pop3Service(config.Pop3, context.Logger);
        return new Account(config, smtp, imap, pop3);
    }

    /// <summary>Rebuilds the accounts that were added or changed and closes those removed or replaced.</summary>
    private async Task ApplyAccountsAsync(LibraryContext context, Dictionary<string, MailAccountConfig>? configured,
        CancellationToken cancellationToken)
    {
        var next = new Dictionary<string, Account>(StringComparer.OrdinalIgnoreCase);
        var stale = new List<Account>();
        foreach (var (name, config) in configured ?? [])
        {
            if (_accounts.TryGetValue(name, out var current) && ConfigDiff.ValueEquals(current.Config, config))
                next[name] = current;
            else
                next[name] = BuildAccount(context, config);
        }
        foreach (var (name, account) in _accounts)
            if (!next.TryGetValue(name, out var kept) || !ReferenceEquals(kept, account))
                stale.Add(account);
        _accounts = next;

        foreach (var account in stale)
        {
            if (account.Imap is not null)
            {
                await account.Imap.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                account.Imap.Dispose();
            }
            account.Pop3?.Dispose();
        }
    }

    private void DisposeAccounts()
    {
        foreach (var account in _accounts.Values)
        {
            account.Smtp?.Dispose();
            account.Imap?.Dispose();
            account.Pop3?.Dispose();
        }
        _accounts = new(StringComparer.OrdinalIgnoreCase);
        _pop3?.Dispose();
        _pop3 = null;
    }
}
