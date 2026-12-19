using System.Text;
using CL.Mail.Models;
using CL.Mail.Services;
using Xunit;

namespace Mail.Tests;

/// <summary>
/// Against a real IMAP server that creates any user on first sign-in (Dovecot's container image does), so each test gets
/// an empty mailbox. Set CL_MAIL_TEST_IMAP_HOST, _PORT and _PASS; see tests/Mail.Tests/docker-compose.yml.
/// </summary>
public sealed class LiveImapTests
{
    private const string Env = "CL_MAIL_TEST_IMAP_HOST";
    private const string Skip = "set CL_MAIL_TEST_IMAP_* to run live IMAP tests";

    private readonly ImapConfig _config = new()
    {
        Host = Environment.GetEnvironmentVariable(Env) ?? "",
        Port = int.TryParse(Environment.GetEnvironmentVariable("CL_MAIL_TEST_IMAP_PORT"), out var port) ? port : 143,
        Username = $"cl-{Guid.NewGuid():N}",
        Password = Environment.GetEnvironmentVariable("CL_MAIL_TEST_IMAP_PASS") ?? "pass",
        SecurityMode = Enum.TryParse(Environment.GetEnvironmentVariable("CL_MAIL_TEST_IMAP_SECURITY"), out MailSecurityMode mode) ? mode : MailSecurityMode.SslTls,
        // The test server's certificate is self-signed.
        Tls = new MailTlsConfig { AllowInvalidCertificate = true },
        EnableIdle = true,
        TimeoutSeconds = 30
    };

    private ImapService Service() => new(_config);

    private static Stream Eml(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n")));

    private static string Simple(string subject, string body = "Hello there.", string headers = "") =>
        $"""
        From: Sender Person <sender@example.com>
        To: Receiver <receiver@example.com>
        Subject: {subject}
        Date: Mon, 1 Jun 2026 10:00:00 +0000
        Message-ID: <{subject}@example.com>
        {headers}Content-Type: text/plain; charset=utf-8

        {body}
        """.Replace("\r\n\r\nContent-Type", "\r\nContent-Type");

    private static async Task<uint> Add(ImapService imap, string eml, CL.Mail.Models.MessageFlags flags = CL.Mail.Models.MessageFlags.None, string folder = "INBOX")
    {
        using var raw = Eml(eml);
        var added = await imap.AppendRawAsync(folder, raw, flags);
        Assert.True(added.IsSuccess, added.Error?.ToString());
        return added.Value!.Uid!.Value;
    }

    private static async Task<T> Ok<T>(Task<CodeLogic.Core.Results.Result<T>> task)
    {
        var result = await task;
        Assert.True(result.IsSuccess, result.Error?.ToString());
        return result.Value!;
    }

    private const string Mixed = """
        From: Sender <sender@example.com>
        To: "Ann Example" <ann@example.com>, bob@example.com
        Cc: "Cara" <cara@example.com>
        Reply-To: "Support" <support@example.com>
        Subject: mixed
        Message-ID: <mixed@example.com>
        MIME-Version: 1.0
        Content-Type: multipart/mixed; boundary=outer

        --outer
        Content-Type: multipart/related; boundary=inner

        --inner
        Content-Type: text/html; charset=utf-8

        <p>Logo: <img src="cid:logo@x"></p>
        --inner
        Content-Type: image/png
        Content-ID: <logo@x>
        Content-Transfer-Encoding: base64

        iVBORw0KGgo=
        --inner--
        --outer
        Content-Type: application/pdf; name=a.pdf
        Content-Disposition: attachment; filename=a.pdf
        Content-Transfer-Encoding: base64

        JVBERi0=
        --outer--
        """;

    [FactRequiresEnv(Env, Skip)]
    public async Task A_plain_message_has_only_its_text_as_the_body()
    {
        using var imap = Service();
        var uid = await Add(imap, Simple("plain", "Just the body."));

        var message = await Ok(imap.GetMessageAsync("INBOX", uid));

        Assert.Equal("Just the body.", message.TextBody!.TrimEnd());
        Assert.Empty(message.Attachments);
        Assert.Empty(message.InlineParts);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task A_message_that_is_one_attachment_gives_its_content()
    {
        using var imap = Service();
        var uid = await Add(imap, """
            From: a@example.com
            To: b@example.com
            Subject: only a file
            MIME-Version: 1.0
            Content-Type: application/octet-stream; name=data.bin
            Content-Disposition: attachment; filename=data.bin
            Content-Transfer-Encoding: base64

            AQIDBA==
            """);

        var message = await Ok(imap.GetMessageAsync("INBOX", uid));
        var attachment = Assert.Single(message.Attachments);
        var again = await Ok(imap.GetAttachmentAsync("INBOX", uid, attachment.PartSpecifier!));

        Assert.Equal([1, 2, 3, 4], attachment.Content);
        Assert.Equal([1, 2, 3, 4], again.Content);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Names_reply_to_inline_images_and_uid_validity_are_read()
    {
        using var imap = Service();
        var uid = await Add(imap, Mixed);

        var message = await Ok(imap.GetMessageAsync("INBOX", uid));

        Assert.Equal([new MailContact("ann@example.com", "Ann Example"), new MailContact("bob@example.com", null)], message.ToRecipients);
        Assert.Equal(new MailContact("cara@example.com", "Cara"), Assert.Single(message.CcRecipients));
        Assert.Equal(new MailContact("support@example.com", "Support"), Assert.Single(message.ReplyTo));
        Assert.NotEqual(0u, message.UidValidity);
        Assert.Contains("cid:logo@x", message.HtmlBody);
        var image = Assert.Single(message.InlineParts);
        Assert.True(image.IsInline);
        Assert.Equal("logo@x", image.ContentId);
        Assert.Equal(8, image.Content!.Length);
        Assert.Equal("a.pdf", Assert.Single(message.Attachments).FileName);
        Assert.Equal(image.Content, (await Ok(imap.GetAttachmentAsync("INBOX", uid, image.PartSpecifier!))).Content);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Delete_leaves_messages_other_clients_marked()
    {
        using var imap = Service();
        var marked = await Add(imap, Simple("marked"), CL.Mail.Models.MessageFlags.Deleted);
        var target = await Add(imap, Simple("target"));
        var kept = await Add(imap, Simple("kept"));

        Assert.True((await imap.DeleteMessageAsync("INBOX", target)).IsSuccess);

        var rest = await Ok(imap.FetchMessagesAfterAsync("INBOX", 0));
        Assert.Equal([marked, kept], rest.Messages.Select(m => m.Uid));
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Idle_reports_new_mail_at_once_with_its_uids()
    {
        using var watcher = Service();
        using var sender = Service();
        var old = await Add(sender, Simple("already-there"));
        var events = System.Threading.Channels.Channel.CreateUnbounded<NewMailEventArgs>();
        watcher.NewMailReceived += (_, e) => events.Writer.TryWrite(e);
        Assert.True((await watcher.StartIdleAsync("INBOX")).IsSuccess);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Task.Delay(1000);
        var first = await Add(sender, Simple("first"));
        var one = await events.Reader.ReadAsync(timeout.Token);
        Assert.Equal([first], one.NewUids);
        Assert.NotEqual(0u, one.UidValidity);

        // The count does not grow when one message goes as another arrives; the UID still shows it.
        Assert.True((await sender.DeleteMessageAsync("INBOX", old)).IsSuccess);
        var second = await Add(sender, Simple("second"));
        var two = await events.Reader.ReadAsync(timeout.Token);
        Assert.Equal([second], two.NewUids);

        // A call on another folder closes the watched one; mail arriving then is still reported.
        Assert.True((await watcher.CreateFolderAsync("Other")).IsSuccess);
        await Ok(watcher.FetchMessagesAsync("Other", 0, 1));
        var third = await Add(sender, Simple("third"));
        var three = await events.Reader.ReadAsync(timeout.Token);
        Assert.Equal([third], three.NewUids);
        watcher.StopIdle();
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Messages_after_a_uid_come_oldest_first_in_batches()
    {
        using var imap = Service();
        var uids = new List<uint>();
        for (var i = 0; i < 5; i++) uids.Add(await Add(imap, Simple($"m{i}")));

        var first = await Ok(imap.FetchMessagesAfterAsync("INBOX", 0, maxCount: 3));
        var second = await Ok(imap.FetchMessagesAfterAsync("INBOX", first.LastUid, first.UidValidity, maxCount: 3));
        var none = await Ok(imap.FetchMessagesAfterAsync("INBOX", second.LastUid, first.UidValidity));
        var wrong = await imap.FetchMessagesAfterAsync("INBOX", 0, first.UidValidity + 1);
        var status = await Ok(imap.GetFolderStatusAsync("INBOX"));

        Assert.Equal(uids[..3], first.Messages.Select(m => m.Uid));
        Assert.True(first.HasMore);
        Assert.Equal(uids[3..], second.Messages.Select(m => m.Uid));
        Assert.False(second.HasMore);
        Assert.Empty(none.Messages);
        Assert.Equal(uids[^1], none.LastUid);
        Assert.Equal(MailErrorCodes.UidValidityChanged, wrong.Error!.Code);
        Assert.Equal((first.UidValidity, 5, 5), (status.UidValidity, status.MessageCount, status.UnreadCount));
        Assert.True(status.UidNext > uids[^1]);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task A_folder_already_selected_and_empty_still_shows_new_mail()
    {
        using var reader = Service();
        using var sender = Service();
        var empty = await Ok(reader.FetchMessagesAfterAsync("INBOX", 0));

        var first = await Add(sender, Simple("first"));
        var polled = await Ok(reader.FetchMessagesAfterAsync("INBOX", 0));
        await Add(sender, Simple("second"));
        var page = await Ok(reader.FetchMessagesAsync("INBOX", 0, 10));

        Assert.Empty(empty.Messages);
        Assert.Equal(first, Assert.Single(polled.Messages).Uid);
        Assert.Equal(["second", "first"], page.Select(m => m.Subject));
    }

    /// <summary>Folders as another mail program might leave them: nested, subscribed or not.</summary>
    private async Task Arrange(Func<MailKit.Net.Imap.ImapClient, MailKit.IMailFolder, Task> arrange)
    {
        using var client = new MailKit.Net.Imap.ImapClient { ServerCertificateValidationCallback = (_, _, _, _) => true };
        await client.ConnectAsync(_config.Host, _config.Port, ImapService.MapSecurity(_config.SecurityMode));
        await client.AuthenticateAsync(_config.Username, _config.Password);
        await arrange(client, client.GetFolder(client.PersonalNamespaces[0]));
        await client.DisconnectAsync(true);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Every_folder_is_listed_once_nested_and_unsubscribed_included()
    {
        using var imap = Service();
        Assert.True((await imap.CreateFolderAsync("Unsubscribed")).IsSuccess);
        await Arrange(async (client, root) =>
        {
            var work = await root.CreateAsync("Work", true);
            var year = await work!.CreateAsync("2026", true);
            await year!.CreateAsync("Invoices", true);
            await work.SubscribeAsync();
            await client.Inbox.SubscribeAsync();
        });

        var folders = await Ok(imap.ListFoldersAsync());

        var names = folders.Select(f => f.FullName).ToList();
        Assert.Contains("Unsubscribed", names);
        Assert.Contains("Work/2026/Invoices", names);
        Assert.Single(names, n => n.Equals("INBOX", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        var nested = folders.Single(f => f.FullName == "Work/2026/Invoices");
        Assert.Equal("Invoices", nested.Name);
        Assert.True(nested.CanSelect);
        Assert.NotEqual(0u, nested.UidValidity);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task A_special_folder_is_found_under_the_inbox_but_not_in_an_unrelated_folder()
    {
        using var imap = Service();
        await Arrange(async (client, root) =>
        {
            var work = await root.CreateAsync("Work", true);
            await work!.CreateAsync("Archive", true);
        });

        var unrelated = await imap.GetSpecialFolderAsync(MailSpecialFolder.Archive);
        await Arrange(async (client, _) => await client.Inbox.CreateAsync("Archive", true));
        var found = await Ok(imap.GetSpecialFolderAsync(MailSpecialFolder.Archive));

        Assert.Equal(MailErrorCodes.FolderNotFound, unrelated.Error!.Code);
        Assert.Equal("INBOX/Archive", found.FullName);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Search_finds_by_message_id_and_header_and_pages()
    {
        using var imap = Service();
        var one = await Add(imap, Simple("one", headers: "X-Ticket: 41\r\n"));
        var two = await Add(imap, Simple("two", headers: "X-Ticket: 42\r\n"));
        var gone = await Add(imap, Simple("gone"), CL.Mail.Models.MessageFlags.Deleted);

        var byId = await Ok(imap.SearchAsync("INBOX", new ImapSearchCriteria { MessageId = "<two@example.com>" }));
        var byHeader = await Ok(imap.SearchAsync("INBOX", new ImapSearchCriteria { Headers = { ["X-Ticket"] = "41" } }));
        var page = await Ok(imap.SearchAsync("INBOX", new ImapSearchCriteria { Skip = 1 }, maxResults: 1));
        var deleted = await Ok(imap.SearchAsync("INBOX", new ImapSearchCriteria { HasFlags = CL.Mail.Models.MessageFlags.Deleted }));

        Assert.Equal(two, Assert.Single(byId).Uid);
        Assert.Equal(one, Assert.Single(byHeader).Uid);
        Assert.Equal(one, Assert.Single(page).Uid);
        Assert.Equal(gone, Assert.Single(deleted).Uid);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Many_messages_are_copied_flagged_moved_and_deleted_at_once()
    {
        using var imap = Service();
        var a = await Add(imap, Simple("a"));
        var b = await Add(imap, Simple("b"));
        Assert.True((await imap.CreateFolderAsync("Work")).IsSuccess);

        var copied = await Ok(imap.CopyMessagesAsync("INBOX", [a, b, b, 0], "Work"));
        await Ok(imap.SetMessagesFlagsAsync("Work", copied.Values, CL.Mail.Models.MessageFlags.Flagged));
        var flagged = await Ok(imap.SearchAsync("Work", new ImapSearchCriteria { HasFlags = CL.Mail.Models.MessageFlags.Flagged }));
        Assert.Equal(2, flagged.Count);
        await Ok(imap.DeleteMessagesAsync("Work", copied.Values));
        var moved = await Ok(imap.MoveMessagesAsync("INBOX", [a, b], "Work"));

        Assert.Equal([a, b], copied.Keys.Order());
        Assert.Equal([a, b], moved.Keys.Order());
        Assert.Empty(await Ok(imap.FetchMessagesAsync("INBOX", 0, 10)));
        Assert.Equal(moved.Values.Order(), (await Ok(imap.FetchMessagesAfterAsync("Work", 0))).Messages.Select(m => m.Uid));
        Assert.Equal(MailErrorCodes.FolderNotFound, (await imap.MoveMessagesAsync("INBOX", [a], "Nope")).Error!.Code);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Raw_download_is_exact_parses_and_respects_the_limit()
    {
        using var imap = Service();
        var uid = await Add(imap, Mixed);

        using var raw = new MemoryStream();
        var length = await Ok(imap.DownloadMessageAsync("INBOX", uid, raw));
        raw.Position = 0;
        var parsed = await MailParser.ParseAsync(raw);
        using var discard = new MemoryStream();
        var tooSmall = await imap.DownloadMessageAsync("INBOX", uid, discard, maxBytes: 50);
        var missing = await imap.DownloadMessageAsync("INBOX", 999, discard);
        var message = await Ok(imap.GetMessageAsync("INBOX", uid));

        Assert.Equal(raw.Length, length);
        Assert.Equal("mixed@example.com", parsed.Value!.MessageId);
        Assert.Equal(message.HtmlBody!.Trim(), parsed.Value.HtmlBody!.Trim());
        Assert.Equal(MailErrorCodes.MessageTooLarge, tooSmall.Error!.Code);
        Assert.Equal(MailErrorCodes.MessageNotFound, missing.Error!.Code);
        Assert.Equal(CL.Mail.Models.MessageFlags.None, message.Flags & CL.Mail.Models.MessageFlags.Seen);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task A_composed_message_and_a_draft_are_saved_to_special_folders()
    {
        using var imap = Service();
        Assert.True((await imap.CreateFolderAsync("Sent")).IsSuccess || true);
        var sent = await Ok(imap.GetSpecialFolderAsync(MailSpecialFolder.Sent));
        var message = new MailBuilder("me@example.com", "Me").To("you@example.com").Subject("saved").TextBody("body")
            .Attach("n.txt", "note"u8.ToArray()).Build();

        var saved = await Ok(imap.AppendAsync(sent.FullName, message));
        var draft = await Ok(imap.AppendAsync(sent.FullName, message with { To = [] }, CL.Mail.Models.MessageFlags.Draft));
        var read = await Ok(imap.GetMessageAsync(sent.FullName, saved.Uid!.Value));
        var refused = await imap.AppendAsync(sent.FullName, message with { To = [] });

        Assert.Equal(saved.MessageId, read.MessageId);
        Assert.Equal(CL.Mail.Models.MessageFlags.Seen, read.Flags);
        Assert.Equal("note", Encoding.UTF8.GetString(Assert.Single(read.Attachments).Content!));
        Assert.NotNull(draft.Uid);
        Assert.Equal(MailErrorCodes.InvalidRecipient, refused.Error!.Code);
        Assert.Contains(await Ok(imap.ListFoldersAsync()), f => f.FullName == "INBOX" && f.UidValidity != 0);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task An_untrusted_certificate_is_refused_unless_it_is_the_pinned_one()
    {
        if (_config.SecurityMode == MailSecurityMode.None) return;
        string? fingerprint = null;
        using (var probe = new System.Net.Sockets.TcpClient(_config.Host, _config.Port))
        using (var tls = new System.Net.Security.SslStream(probe.GetStream(), false, (_, certificate, _, _) =>
        {
            fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(certificate!.GetRawCertData()));
            return true;
        }))
        {
            if (_config.SecurityMode == MailSecurityMode.SslTls) await tls.AuthenticateAsClientAsync(_config.Host);
            else return;
        }

        async Task<bool> Connects(MailTlsConfig tls)
        {
            _config.Tls = tls;
            using var imap = Service();
            return (await imap.ConnectAsync()).IsSuccess;
        }

        Assert.False(await Connects(new MailTlsConfig { CheckCertificateRevocation = false }));
        Assert.True(await Connects(new MailTlsConfig { PinnedCertificateSha256 = [fingerprint!] }));
        Assert.False(await Connects(new MailTlsConfig { AllowInvalidCertificate = true, PinnedCertificateSha256 = [new string('0', 64)] }));
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task A_wrong_password_is_unauthorized()
    {
        _config.Password = "wrong";
        using var imap = Service();

        var result = await imap.ConnectAsync();

        Assert.Equal(MailErrorCodes.ImapAuthenticationFailed, result.Error!.Code);
    }
}
