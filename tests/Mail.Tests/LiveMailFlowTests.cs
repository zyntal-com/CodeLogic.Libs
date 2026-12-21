using System.Text;
using CL.Mail.Models;
using CL.Mail.Services;
using CodeLogic.Core.Results;
using Xunit;

namespace Mail.Tests;

/// <summary>
/// Sending, POP3 and the Sent-folder copy against GreenMail, which shares one mailbox store between SMTP, POP3 and IMAP
/// and accepts any sign-in. Set CL_MAIL_TEST_GREENMAIL_HOST, _SMTP_PORT, _POP3_PORT and _IMAP_PORT; see
/// tests/Mail.Tests/docker-compose.yml.
/// </summary>
public sealed class LiveMailFlowTests
{
    private const string Env = "CL_MAIL_TEST_GREENMAIL_HOST";
    private const string Skip = "set CL_MAIL_TEST_GREENMAIL_* to run live SMTP and POP3 tests";

    private static string Host => Environment.GetEnvironmentVariable(Env) ?? "";

    private static int Port(string kind, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable($"CL_MAIL_TEST_GREENMAIL_{kind}_PORT"), out var port) ? port : fallback;

    private static string Address() => $"cl-{Guid.NewGuid():N}@example.com";

    private static SmtpConfig Smtp() => new()
    {
        Host = Host, Port = Port("SMTP", 3025), SecurityMode = MailSecurityMode.None, TimeoutSeconds = 30
    };

    private static ImapConfig Imap(string user) => new()
    {
        Host = Host, Port = Port("IMAP", 3143), SecurityMode = MailSecurityMode.None, Username = user, Password = "pass",
        TimeoutSeconds = 30
    };

    private static Pop3Config Pop3(string user) => new()
    {
        Host = Host, Port = Port("POP3", 3110), SecurityMode = MailSecurityMode.None, Username = user, Password = "pass",
        TimeoutSeconds = 30
    };

    private static async Task<T> Ok<T>(Task<Result<T>> task)
    {
        var result = await task;
        Assert.True(result.IsSuccess, result.Error?.ToString());
        return result.Value!;
    }

    private static MailMessage Message(string to, string subject) => new()
    {
        From = "sender@example.com", FromName = "Sender", To = [to], Subject = subject, TextBody = "body of " + subject,
        DataAttachments = [new MailAttachment { FileName = "n.txt", Content = "note"u8.ToArray() }]
    };

    [FactRequiresEnv(Env, Skip)]
    public async Task Pop3_lists_reads_downloads_and_deletes()
    {
        var user = Address();
        using var smtp = new SmtpService(Smtp());
        await Ok(smtp.SendAsync(Message(user, "first")));
        await Ok(smtp.SendAsync(Message(user, "second")));
        using var pop3 = new Pop3Service(Pop3(user));

        var listed = await Ok(pop3.ListMessagesAsync());
        var read = await Ok(pop3.GetMessageAsync(listed[0].UniqueId));
        using var raw = new MemoryStream();
        var length = await Ok(pop3.DownloadMessageAsync(listed[1].UniqueId, raw));
        using var discard = new MemoryStream();
        var tooSmall = await pop3.DownloadMessageAsync(listed[0].UniqueId, discard, maxBytes: 20);
        var unknown = await pop3.GetMessageAsync("no-such-id");

        Assert.Equal(2, listed.Count);
        Assert.All(listed, m => Assert.True(m.Size > 0));
        Assert.Equal("first", read.Message.Subject);
        Assert.Equal("body of first", read.Message.TextBody!.TrimEnd());
        Assert.Equal("note", Encoding.UTF8.GetString(Assert.Single(read.Message.Attachments).Content!));
        Assert.Equal(raw.Length, length);
        Assert.Contains("Subject: second", Encoding.UTF8.GetString(raw.ToArray()));
        Assert.Equal(MailErrorCodes.MessageTooLarge, tooSmall.Error!.Code);
        Assert.Equal(MailErrorCodes.MessageNotFound, unknown.Error!.Code);

        Assert.Equal(1, await Ok(pop3.DeleteMessagesAsync([listed[0].UniqueId, "no-such-id"])));
        Assert.Equal(listed[1].UniqueId, Assert.Single(await Ok(pop3.ListMessagesAsync())).UniqueId);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task A_batch_is_delivered()
    {
        var user = Address();
        using var smtp = new SmtpService(Smtp());

        var results = await smtp.SendManyAsync([Message(user, "a"), Message(user, "b"), Message(user, "c")]);
        using var imap = new ImapService(Imap(user));

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error?.ToString()));
        var inbox = await Ok(imap.FetchMessagesAfterAsync("INBOX", 0, includeBody: false));
        Assert.Equal(["a", "b", "c"], inbox.Messages.Select(m => m.Subject));
        Assert.Equal(results.Select(r => r.Value!.MessageId!.Trim('<', '>')), inbox.Messages.Select(m => m.MessageId!.Trim('<', '>')));
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task A_chosen_message_id_arrives_and_a_reply_is_matched_by_In_Reply_To()
    {
        var user = Address();
        var id = $"ticket-{Guid.NewGuid():N}@example.com";
        using var smtp = new SmtpService(Smtp());

        var sent = await Ok(smtp.SendAsync(Message(user, "question") with { MessageId = $"<{id}>" }));
        // No References, so In-Reply-To is all there is to thread on. GreenMail leaves it out of the envelope.
        await Ok(smtp.SendAsync(Message(user, "answer") with { Headers = new Dictionary<string, string> { ["In-Reply-To"] = $"<{id}>" } }));
        using var imap = new ImapService(Imap(user));
        var inbox = await Ok(imap.FetchMessagesAfterAsync("INBOX", 0, includeBody: false));

        Assert.Equal(id, sent.MessageId);
        Assert.Equal(id, inbox.Messages[0].MessageId!.Trim('<', '>'));
        Assert.Equal(id, inbox.Messages[1].InReplyTo);
        Assert.Null(inbox.Messages[1].References);
    }

    [FactRequiresEnv(Env, Skip)]
    public async Task Send_and_save_delivers_and_files_the_same_message()
    {
        var (me, you) = (Address(), Address());
        await using var host = await LibraryHost.StartAsync(c => c.Accounts["me"] = new MailAccountConfig
        {
            Smtp = Smtp(), Imap = Imap(me), DefaultFromEmail = me
        });
        var mail = host.Library;
        var message = mail.CreateMessage("me").To(you).Subject("filed").TextBody("t").Build();

        var withoutSent = await Ok(mail.SendAndSaveAsync(message, "me"));
        Assert.True((await mail.GetImap("me").CreateFolderAsync("Sent")).IsSuccess);
        var filed = await Ok(mail.SendAndSaveAsync(message, "me"));

        Assert.Null(withoutSent.Saved);
        Assert.Equal(MailErrorCodes.FolderNotFound, withoutSent.SaveError!.Code);
        Assert.Null(filed.SaveError);
        Assert.Equal("Sent", filed.Saved!.Folder);
        var copy = Assert.Single(await Ok(mail.GetImap("me").FetchMessagesAsync("Sent", 0, 10)));
        using var theirs = new ImapService(Imap(you));
        var delivered = await Ok(theirs.FetchMessagesAsync("INBOX", 0, 10));
        Assert.Contains(delivered, m => m.MessageId == copy.MessageId);
        Assert.Equal(filed.Receipt.MessageId!.Trim('<', '>'), copy.MessageId!.Trim('<', '>'));
    }
}
