using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CL.Mail.Models;
using CL.Mail.Services;
using CodeLogic.Core.Results;
using MimeKit;
using MimeKit.Cryptography;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Security;
using Xunit;

namespace Mail.Tests;

internal static class Sample
{
    public static MailMessage Message(string subject = "subject") => new()
    {
        From = "sender@example.com", To = ["to@example.com"], Subject = subject, TextBody = "body text"
    };

    public static Stream Eml(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n")));

    public static async Task<ReceivedMessage> Parse(MimeMessage mime)
    {
        using var raw = new MemoryStream();
        await mime.WriteToAsync(raw);
        raw.Position = 0;
        var parsed = await MailParser.ParseAsync(raw);
        Assert.True(parsed.IsSuccess, parsed.Error?.ToString());
        return parsed.Value!;
    }

    public static MimeMessage Compose(MailMessage message, MailDkimConfig? dkim = null)
    {
        var composed = SmtpService.CreateMime(message, dkim, null);
        Assert.True(composed.IsSuccess, composed.Error?.ToString());
        return composed.Value!;
    }

    public static async Task<byte[]> Raw(MailMessage message)
    {
        using var mime = Compose(message);
        using var raw = new MemoryStream();
        await mime.WriteToAsync(raw);
        return raw.ToArray();
    }
}

/// <summary>Attachments from memory, inline images, invitations, replies and forwards.</summary>
public sealed class ComposingTests
{
    [Fact]
    public async Task Bytes_streams_and_inline_images_arrive()
    {
        using var content = new MemoryStream([2, 3]);
        var message = new MailBuilder("a@example.com").To("b@example.com").Subject("s").TextBody("t")
            .HtmlBody("<img src=\"cid:logo\">")
            .Attach("a.txt", "one"u8.ToArray())
            .Attach("b.bin", content, "application/octet-stream")
            .Embed("logo", "logo.png", [1, 2, 3])
            .Build();

        using var mime = Sample.Compose(message);
        var parsed = await Sample.Parse(mime);

        Assert.Equal(["a.txt", "b.bin"], parsed.Attachments.Select(a => a.FileName));
        Assert.Equal([2, 3], parsed.Attachments[1].Content);
        var image = Assert.Single(parsed.InlineParts);
        Assert.Equal(("logo", "image/png"), (image.ContentId, image.ContentType));
        Assert.Equal([1, 2, 3], image.Content);
    }

    [Theory]
    [InlineData("../evil.txt", null, null)]
    [InlineData("a.txt", "not a type", null)]
    [InlineData("a.png", null, "with space")]
    [InlineData("a\r\nBcc.txt", null, null)]
    public void A_malformed_in_memory_attachment_is_refused(string name, string? type, string? contentId)
    {
        var message = Sample.Message() with
        {
            HtmlBody = "<p/>", DataAttachments = [new MailAttachment { FileName = name, Content = [1], ContentType = type, ContentId = contentId }]
        };

        var error = SmtpService.ValidateMessage(message, null, draft: false);

        Assert.Equal(MailErrorCodes.InvalidAttachment, error!.Code);
    }

    [Fact]
    public void Bcc_alone_is_enough_and_no_recipient_is_not()
    {
        var message = new MailBuilder("a@example.com").Bcc("hidden@example.com").Subject("s").TextBody("t").Build();

        Assert.Null(SmtpService.ValidateMessage(message, null, draft: false));
        Assert.Equal(MailErrorCodes.InvalidRecipient, SmtpService.ValidateMessage(message with { Bcc = [] }, null, false)!.Code);
        Assert.Throws<InvalidOperationException>(() => new MailBuilder("a@example.com").Subject("s").TextBody("t").Build());
    }

    private static readonly ReceivedMessage Original = new()
    {
        MessageId = "c@x", References = "<a@x> <b@x>", Subject = "Printer", From = "ann@example.com", FromName = "Ann",
        ReplyTo = [new MailContact("desk@example.com", "Desk")],
        To = ["me@example.com", "bob@example.com"], Cc = ["alias@example.com", "desk@example.com", "cara@example.com"],
        TextBody = "line one\n> older", Date = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero)
    };

    [Fact]
    public void A_reply_goes_to_reply_to_and_threads()
    {
        var reply = new MailBuilder("me@example.com").ReplyingTo(Original).TextBody("ok").Build();

        Assert.Equal("Desk <desk@example.com>", Assert.Single(reply.To).Replace("\"", ""));
        Assert.Empty(reply.Cc);
        Assert.Equal("Re: Printer", reply.Subject);
        Assert.Equal("<c@x>", reply.Headers["In-Reply-To"]);
        Assert.Equal("<a@x> <b@x> <c@x>", reply.Headers["References"]);
        Assert.Null(SmtpService.ValidateMessage(reply, null, false));
    }

    [Fact]
    public void Reply_all_leaves_out_your_own_addresses_and_duplicates()
    {
        var reply = new MailBuilder("me@example.com")
            .ReplyingTo(Original with { Subject = "RE: Printer" }, replyAll: true, "alias@example.com").TextBody("ok").Build();

        Assert.Equal(["bob@example.com", "cara@example.com"], reply.Cc);
        Assert.Equal("RE: Printer", reply.Subject);
        Assert.Equal("On 2026-06-01 10:00 +00:00, Ann wrote:\n> line one\n>> older", MailBuilder.Quote(Original));
    }

    [Fact]
    public async Task A_forward_keeps_text_html_attachments_and_images()
    {
        var original = Original with
        {
            HtmlBody = "<img src=\"cid:logo\">",
            Attachments = [new ReceivedAttachment { FileName = "../a.pdf", ContentType = "application/pdf", Content = [1] }],
            InlineParts = [new ReceivedAttachment { ContentId = "logo", ContentType = "image/png", Content = [2], IsInline = true }]
        };

        var forward = new MailBuilder("me@example.com").Forwarding(original, "See below").To("x@example.com").Build();
        using var mime = Sample.Compose(forward);
        var parsed = await Sample.Parse(mime);

        Assert.Equal("Fwd: Printer", parsed.Subject);
        Assert.StartsWith("See below", parsed.TextBody);
        Assert.Contains("line one", parsed.TextBody);
        Assert.Contains("cid:logo", parsed.HtmlBody);
        Assert.Equal("a.pdf", Assert.Single(parsed.Attachments).FileName);
        Assert.Equal("logo", Assert.Single(parsed.InlineParts).ContentId);
    }

    [Fact]
    public void Forwarding_refuses_to_lose_an_attachment()
    {
        var original = Original with { Attachments = [new ReceivedAttachment { FileName = "big.iso", TooLarge = true }] };

        Assert.Throws<InvalidOperationException>(() => new MailBuilder("me@example.com").Forwarding(original));
    }

    private static readonly MailCalendarInvite Invite = new()
    {
        Uid = "event-1@example.com",
        Summary = "Møde; with, commas and a line that is long enough to need folding because it passes seventy-five octets",
        Description = "First line\nSecond \\ line",
        Location = "Room 1",
        Start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.FromHours(2)),
        End = new DateTimeOffset(2026, 6, 1, 13, 0, 0, TimeSpan.FromHours(2)),
        Organizer = new MailContact("boss@example.com", "The Boss"),
        Attendees = [new MailCalendarAttendee("me@example.com", "Me; Myself", "NEEDS-ACTION")],
        Sequence = 2
    };

    [Fact]
    public void A_calendar_event_survives_writing_and_reading()
    {
        var text = Invite.ToICalendar();
        var read = MailCalendarInvite.Parse(text).Value!;

        Assert.All(text.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75));
        Assert.Equal((Invite.Uid, Invite.Summary, Invite.Description, Invite.Location, 2, MailCalendarMethod.Request),
            (read.Uid, read.Summary, read.Description, read.Location, read.Sequence, read.Method));
        Assert.Equal((Invite.Start, Invite.End), (read.Start, read.End));
        Assert.Equal(Invite.Organizer, read.Organizer);
        Assert.Equal(Invite.Attendees, read.Attendees);
    }

    [Fact]
    public void Zones_all_day_events_durations_and_alarms_are_read()
    {
        var zoned = MailCalendarInvite.Parse("BEGIN:VCALENDAR\nMETHOD:CANCEL\nBEGIN:VEVENT\nUID:u\nSUMMARY:s\n"
            + "DTSTART;TZID=Europe/Copenhagen:20260601T120000\nDURATION:PT1H30M\nBEGIN:VALARM\nDESCRIPTION:alarm\nEND:VALARM\n"
            + "END:VEVENT\nEND:VCALENDAR").Value!;
        var allDay = MailCalendarInvite.Parse("BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:u\nDTSTART;VALUE=DATE:20260601\nEND:VEVENT\nEND:VCALENDAR").Value!;

        Assert.Equal(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), zoned.Start);
        Assert.Equal(TimeSpan.FromMinutes(90), zoned.End - zoned.Start);
        Assert.Null(zoned.Description);
        Assert.Equal(MailCalendarMethod.Cancel, zoned.Method);
        Assert.True(allDay.IsAllDay);
        Assert.Equal(TimeSpan.FromDays(1), allDay.End - allDay.Start);
        Assert.Equal(MailErrorCodes.InvalidCalendar, MailCalendarInvite.Parse("nothing").Error!.Code);
        Assert.Equal(MailErrorCodes.InvalidCalendar, MailCalendarInvite.Parse("BEGIN:VEVENT\nUID:u\nDTSTART:soon\nEND:VEVENT").Error!.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_invitation_is_sent_as_an_alternative_body(bool withAttachment)
    {
        var message = Sample.Message() with
        {
            Calendar = Invite,
            DataAttachments = withAttachment ? [new MailAttachment { FileName = "a.txt", Content = [1] }] : []
        };

        using var mime = Sample.Compose(message);
        var body = withAttachment ? ((Multipart)mime.Body!)[0] : mime.Body;

        var alternative = Assert.IsType<MultipartAlternative>(body);
        var calendar = Assert.IsType<TextPart>(alternative[^1]);
        Assert.True(calendar.ContentType.IsMimeType("text", "calendar"));
        Assert.Equal("REQUEST", calendar.ContentType.Parameters["method"]);
        var parsed = await Sample.Parse(mime);
        Assert.Equal("body text", parsed.TextBody);
        Assert.Contains(parsed.InlineParts, p => p.ContentType == "text/calendar");
    }

    [Fact]
    public void An_invitation_that_ends_before_it_starts_is_refused()
    {
        var error = SmtpService.ValidateMessage(Sample.Message() with { Calendar = Invite with { End = Invite.Start } }, null, false);

        Assert.Equal(MailErrorCodes.InvalidCalendar, error!.Code);
    }
}

/// <summary>Raw messages and bounces.</summary>
public sealed class ParsingTests
{
    [Fact]
    public async Task Parse_applies_limits()
    {
        var raw = await Sample.Raw(Sample.Message() with { DataAttachments = [new MailAttachment { FileName = "a", Content = new byte[1000] }] });

        using var whole = new MemoryStream(raw);
        using var zeros = new MemoryStream(new byte[200_000]);
        using var nothing = new MemoryStream();
        var limited = await MailParser.ParseAsync(whole, new MailReadLimits { MaxAttachmentBytes = 10, MaxBodyBytes = 3 });
        var huge = await MailParser.ParseAsync(zeros, new MailReadLimits { MaxMessageBytes = 10 });
        var empty = await MailParser.ParseAsync(nothing);

        Assert.True(limited.Value!.ContentTruncated);
        Assert.Null(limited.Value.TextBody);
        Assert.True(Assert.Single(limited.Value.Attachments).TooLarge);
        Assert.Equal(MailErrorCodes.MessageTooLarge, huge.Error!.Code);
        Assert.Equal(MailErrorCodes.InvalidMessage, empty.Error!.Code);
    }

    private const string Bounce = """
        From: MAILER-DAEMON@mx.example.com
        To: sender@example.com
        Subject: Undelivered Mail Returned to Sender
        MIME-Version: 1.0
        Content-Type: multipart/report; report-type=delivery-status; boundary=b

        --b
        Content-Type: text/plain

        Your message could not be delivered.
        --b
        Content-Type: message/delivery-status

        Reporting-MTA: dns; mx.example.com

        Final-Recipient: rfc822; nobody@example.org
        Action: failed
        Status: 5.1.1
        Diagnostic-Code: smtp; 550 5.1.1 no such user

        Final-Recipient: rfc822; slow@example.org
        Action: delayed
        Status: 4.4.1

        --b
        Content-Type: message/rfc822

        Message-ID: <original-7@example.com>
        Subject: hello

        hi
        --b--
        """;

    [Fact]
    public async Task A_delivery_status_notification_is_read()
    {
        using var report = Sample.Eml(Bounce);
        var bounce = (await MailBounceParser.ParseAsync(report)).Value!;

        Assert.Equal("original-7@example.com", bounce.OriginalMessageId);
        Assert.Equal("mx.example.com", bounce.ReportingServer);
        Assert.Equal(new MailBounceRecipient("nobody@example.org", "failed", "5.1.1", "550 5.1.1 no such user"), bounce.Recipients[0]);
        Assert.True(bounce.Recipients[0].IsPermanent);
        Assert.False(bounce.Recipients[1].IsPermanent);
    }

    [Fact]
    public async Task Only_headers_of_the_original_are_enough_and_ordinary_mail_is_not_a_bounce()
    {
        var headersOnly = Bounce.Replace("Content-Type: message/rfc822", "Content-Type: text/rfc822-headers");

        using var report = Sample.Eml(headersOnly);
        using var plain = new MemoryStream(await Sample.Raw(Sample.Message()));
        var bounce = (await MailBounceParser.ParseAsync(report)).Value!;
        var ordinary = await MailBounceParser.ParseAsync(plain);

        Assert.Equal("original-7@example.com", bounce.OriginalMessageId);
        Assert.Equal(MailErrorCodes.NotABounce, ordinary.Error!.Code);
    }
}

/// <summary>DKIM, S/MIME and PGP with keys generated for the test.</summary>
public sealed class CryptographyTests
{
    private sealed class OneKey(string record) : IDnsResolver
    {
        public DnsTxtResponse QueryTxt(string domain, CancellationToken cancellationToken) =>
            domain == "mail._domainkey.example.com" ? new DnsTxtResponse([record]) : new DnsTxtResponse(DnsQueryStatus.NonExistentDomain);

        public Task<DnsTxtResponse> QueryTxtAsync(string domain, CancellationToken cancellationToken) =>
            Task.FromResult(QueryTxt(domain, cancellationToken));
    }

    [Fact]
    public async Task A_dkim_signature_verifies_after_the_wire()
    {
        using var rsa = RSA.Create(2048);
        var path = Path.Combine(Path.GetTempPath(), $"cl-dkim-{Guid.NewGuid():N}.pem");
        await File.WriteAllTextAsync(path, rsa.ExportRSAPrivateKeyPem());
        try
        {
            var dkim = new MailDkimConfig { Domain = "example.com", Selector = "mail", PrivateKeyPath = path };
            using var mime = Sample.Compose(Sample.Message("Æ signed") with { HtmlBody = "<p>blåbær</p>" }, dkim);
            using var wire = new MemoryStream();
            await mime.WriteToAsync(wire);
            wire.Position = 0;
            using var received = await MimeMessage.LoadAsync(wire);

            var header = received.Headers.Single(h => h.Id == HeaderId.DkimSignature);
            var resolver = new OneKey($"v=DKIM1; k=rsa; p={Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo())}");
            var result = new DkimVerifier(resolver).Verify(received, header);

            Assert.Equal(DkimSignatureStatus.Pass, result.Status);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_missing_dkim_key_is_a_configuration_error()
    {
        var dkim = new MailDkimConfig { Domain = "example.com", Selector = "mail", PrivateKeyPath = Path.Combine(Path.GetTempPath(), "no-such.pem") };

        var composed = SmtpService.CreateMime(Sample.Message(), dkim, null);

        Assert.Equal(MailErrorCodes.SmtpConfigInvalid, composed.Error!.Code);
    }

    private static X509Certificate2 Certificate(string email)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"E={email}, CN={email}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddEmailAddress(email);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.DigitalSignature | System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.KeyEncipherment | System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.NonRepudiation, true));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12, "x"), "x", X509KeyStorageFlags.Exportable);
    }

    private static MailMessage Secret(MailProtection protection) => Sample.Message() with
    {
        TextBody = "the secret text",
        DataAttachments = [new MailAttachment { FileName = "s.txt", Content = "attached"u8.ToArray() }],
        Protection = protection
    };

    private static async Task<OpenedMail> Open(byte[] raw, MailOpenOptions options)
    {
        using var input = new MemoryStream(raw);
        var opened = await SecureMailReader.OpenAsync(input, options);
        Assert.True(opened.IsSuccess, opened.Error?.ToString());
        return opened.Value!;
    }

    private static void AssertContent(OpenedMail opened)
    {
        Assert.Equal("the secret text", opened.Message.TextBody!.TrimEnd());
        Assert.Equal("s.txt", Assert.Single(opened.Message.Attachments).FileName);
    }

    [Fact]
    public async Task Smime_signed_and_encrypted_round_trip()
    {
        using var sender = Certificate("sender@example.com");
        using var recipient = Certificate("to@example.com");

        var raw = await Sample.Raw(Secret(new SmimeProtection { SigningCertificate = sender, RecipientCertificates = [recipient] }));
        var opened = await Open(raw, new MailOpenOptions { DecryptionCertificates = [recipient], TrustedCertificates = [sender] });
        var untrusted = await Open(raw, new MailOpenOptions { DecryptionCertificates = [recipient] });
        using var sealedMail = new MemoryStream(raw);
        var locked = await SecureMailReader.OpenAsync(sealedMail, new MailOpenOptions());

        Assert.DoesNotContain("the secret text", Encoding.UTF8.GetString(raw));
        Assert.True(opened.WasEncrypted && opened.WasSigned && opened.SignatureValid && opened.SignerTrusted);
        Assert.Contains("sender@example.com", opened.SignerAddresses);
        AssertContent(opened);
        Assert.True(untrusted.SignatureValid);
        Assert.False(untrusted.SignerTrusted);
        Assert.Equal(MailErrorCodes.ProtectionFailed, locked.Error!.Code);
    }

    [Fact]
    public async Task A_changed_smime_signed_message_does_not_verify()
    {
        using var sender = Certificate("sender@example.com");
        var raw = await Sample.Raw(Secret(new SmimeProtection { SigningCertificate = sender }));
        var changed = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(raw).Replace("the secret text", "the forged text"));

        var opened = await Open(changed, new MailOpenOptions { TrustedCertificates = [sender] });

        Assert.True(opened.WasSigned);
        Assert.False(opened.SignatureValid);
        Assert.False(opened.SignerTrusted);
    }

    private static (string Public, string Secret) PgpKeys(string user, string password)
    {
        var generator = GeneratorUtilities.GetKeyPairGenerator("RSA");
        generator.Init(new Org.BouncyCastle.Crypto.KeyGenerationParameters(new SecureRandom(), 2048));
        var master = new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), DateTime.UtcNow);
        var sub = new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), DateTime.UtcNow);
        var rings = new PgpKeyRingGenerator(PgpSignature.PositiveCertification, master, user, SymmetricKeyAlgorithmTag.Aes256,
            password.ToCharArray(), true, null, null, new SecureRandom());
        rings.AddSubKey(sub);

        static string Armor(Action<Stream> write)
        {
            using var bytes = new MemoryStream();
            using (var armored = new ArmoredOutputStream(bytes)) write(armored);
            return Encoding.ASCII.GetString(bytes.ToArray());
        }

        return (Armor(s => rings.GeneratePublicKeyRing().Encode(s)), Armor(s => rings.GenerateSecretKeyRing().Encode(s)));
    }

    [Fact]
    public async Task Pgp_signed_and_encrypted_round_trip()
    {
        var sender = PgpKeys("Sender <sender@example.com>", "s-pass");
        var recipient = PgpKeys("To <to@example.com>", "r-pass");

        var raw = await Sample.Raw(Secret(new PgpProtection
        {
            SigningKey = sender.Secret, SigningKeyPassword = "s-pass", RecipientKeys = [recipient.Public]
        }));
        var opened = await Open(raw, new MailOpenOptions { PgpSecretKeys = [(recipient.Secret, "r-pass")], PgpPublicKeys = [sender.Public] });
        var signedOnly = await Sample.Raw(Secret(new PgpProtection { SigningKey = sender.Secret, SigningKeyPassword = "s-pass" }));
        var verified = await Open(signedOnly, new MailOpenOptions { PgpPublicKeys = [sender.Public] });
        var stranger = await Open(signedOnly, new MailOpenOptions { PgpPublicKeys = [recipient.Public] });
        using var sealedMail = new MemoryStream(raw);
        var locked = await SecureMailReader.OpenAsync(sealedMail, new MailOpenOptions());

        Assert.DoesNotContain("the secret text", Encoding.UTF8.GetString(raw));
        Assert.True(opened.WasEncrypted && opened.WasSigned && opened.SignatureValid && opened.SignerTrusted);
        AssertContent(opened);
        Assert.True(!verified.WasEncrypted && verified.SignatureValid && verified.SignerTrusted);
        AssertContent(verified);
        Assert.True(stranger.WasSigned);
        Assert.False(stranger.SignatureValid);
        Assert.Equal(MailErrorCodes.ProtectionFailed, locked.Error!.Code);
    }

    [Fact]
    public async Task Ordinary_mail_opens_unsigned()
    {
        var opened = await Open(await Sample.Raw(Sample.Message()), new MailOpenOptions());

        Assert.False(opened.WasEncrypted || opened.WasSigned || opened.SignatureValid || opened.SignerTrusted);
    }

    [Fact]
    public void Protection_without_keys_is_refused()
    {
        var composed = SmtpService.CreateMime(Sample.Message() with { Protection = new SmimeProtection() }, null, null);

        Assert.Equal(MailErrorCodes.ProtectionFailed, composed.Error!.Code);
    }
}

/// <summary>SMTP behaviour against a scripted server.</summary>
public sealed class SmtpConversationTests
{
    /// <summary>A minimal SMTP server: the handler answers a command line, or returns null to drop the connection.</summary>
    private sealed class FakeSmtp : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Func<string, int, string?> _answer;
        private readonly List<string> _commands = [];
        public int Connections;

        public FakeSmtp(Func<string, int, string?>? answer = null)
        {
            _answer = answer ?? ((_, _) => "250 ok");
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public IReadOnlyList<string> Commands { get { lock (_commands) return [.. _commands]; } }

        public SmtpService Service(SmtpConfig? config = null)
        {
            config ??= new SmtpConfig();
            config.Host = "127.0.0.1";
            config.Port = Port;
            config.SecurityMode = MailSecurityMode.None;
            config.TimeoutSeconds = 5;
            return new SmtpService(config);
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var tcp = await _listener.AcceptTcpClientAsync();
                    _ = ServeAsync(tcp, Interlocked.Increment(ref Connections));
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        }

        private async Task ServeAsync(TcpClient tcp, int connection)
        {
            using var owned = tcp;
            try
            {
                var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                Task Write(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n")).AsTask();
                await Write("220 fake");
                while (await reader.ReadLineAsync() is { } line)
                {
                    lock (_commands) _commands.Add(line);
                    if (line.StartsWith("EHLO", StringComparison.Ordinal))
                    {
                        await Write("250-fake\r\n250 AUTH XOAUTH2");
                        continue;
                    }
                    if (line.StartsWith("AUTH", StringComparison.Ordinal)) { await Write("235 ok"); continue; }
                    if (line == "QUIT") { await Write("221 bye"); return; }

                    var answer = _answer(line, connection);
                    if (answer is null) return;
                    if (line == "DATA")
                    {
                        await Write("354 go");
                        while (await reader.ReadLineAsync() is { } data && data != ".") { }
                        answer = "250 accepted";
                    }
                    await Write(answer);
                }
            }
            catch (IOException) { }
        }

        public void Dispose() => _listener.Stop();
    }

    [Theory]
    [InlineData("450 4.2.0 greylisted", MailErrorCodes.SmtpTemporaryFailure, typeof(UnavailableError))]
    [InlineData("421 4.3.0 try later", MailErrorCodes.SmtpTemporaryFailure, typeof(UnavailableError))]
    [InlineData("550 5.1.1 no such user", MailErrorCodes.SmtpRejected, typeof(ValidationError))]
    public async Task A_refused_recipient_is_temporary_or_permanent_by_its_status(string reply, string code, Type kind)
    {
        using var server = new FakeSmtp((line, _) => line.StartsWith("RCPT", StringComparison.Ordinal) ? reply : "250 ok");

        var result = await server.Service().SendAsync(Sample.Message());

        Assert.Equal(code, result.Error!.Code);
        Assert.IsType(kind, result.Error);
    }

    [Fact]
    public async Task A_dropped_connection_is_unavailable()
    {
        using var server = new FakeSmtp((line, _) => line.StartsWith("MAIL", StringComparison.Ordinal) ? null : "250 ok");

        var result = await server.Service().SendAsync(Sample.Message());

        Assert.Equal(MailErrorCodes.SmtpConnectionFailed, result.Error!.Code);
        Assert.IsType<UnavailableError>(result.Error);
    }

    [Fact]
    public async Task A_failed_tls_handshake_is_unavailable()
    {
        using var server = new FakeSmtp();
        var smtp = new SmtpService(new SmtpConfig { Host = "127.0.0.1", Port = server.Port, SecurityMode = MailSecurityMode.SslTls, TimeoutSeconds = 5 });

        var result = await smtp.SendAsync(Sample.Message());

        Assert.Equal(MailErrorCodes.SmtpConnectionFailed, result.Error!.Code);
    }

    [Fact]
    public async Task A_batch_shares_a_connection_and_reports_each_message()
    {
        using var server = new FakeSmtp((line, _) => line.Contains("bad@", StringComparison.Ordinal) ? "550 no" : "250 ok");

        var results = await server.Service().SendManyAsync(
            [Sample.Message("1"), Sample.Message("2") with { To = ["bad@example.com"] }, Sample.Message("3"), Sample.Message("") ]);

        Assert.Equal([true, false, true, false], results.Select(r => r.IsSuccess));
        Assert.Equal(MailErrorCodes.SmtpRejected, results[1].Error!.Code);
        Assert.Equal(MailErrorCodes.InvalidSubject, results[3].Error!.Code);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task A_batch_reconnects_after_a_drop_and_stops_when_it_cannot_connect()
    {
        using var server = new FakeSmtp((line, connection) =>
            connection == 1 && line.StartsWith("MAIL", StringComparison.Ordinal) ? null : "250 ok");

        var results = await server.Service().SendManyAsync([Sample.Message("1"), Sample.Message("2")]);
        var unreachable = await new SmtpService(new SmtpConfig { Host = "127.0.0.1", Port = 1, SecurityMode = MailSecurityMode.None, TimeoutSeconds = 5 })
            .SendManyAsync([Sample.Message("1"), Sample.Message("2")]);

        Assert.Equal([false, true], results.Select(r => r.IsSuccess));
        Assert.Equal(2, server.Connections);
        Assert.All(unreachable, r => Assert.Equal(MailErrorCodes.SmtpConnectionFailed, r.Error!.Code));
    }

    private sealed class FixedToken(string token) : IMailTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(token);
    }

    [Fact]
    public async Task OAuth2_signs_in_with_the_token_and_a_bcc_only_mail_goes_out()
    {
        using var server = new FakeSmtp();
        var smtp = server.Service(new SmtpConfig { Authentication = MailAuthentication.OAuth2, Username = "box@example.com" });
        smtp.TokenProvider = new FixedToken("tok-123");

        var result = await smtp.SendAsync(Sample.Message() with { To = [], Bcc = ["hidden@example.com"] });

        Assert.True(result.IsSuccess, result.Error?.ToString());
        var auth = server.Commands.Single(c => c.StartsWith("AUTH XOAUTH2 ", StringComparison.Ordinal));
        var decoded = Encoding.ASCII.GetString(Convert.FromBase64String(auth.Split(' ')[2]));
        Assert.Contains("user=box@example.com", decoded);
        Assert.Contains("auth=Bearer tok-123", decoded);
        Assert.Contains(server.Commands, c => c.Contains("hidden@example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OAuth2_without_settings_or_provider_is_unauthorized()
    {
        using var server = new FakeSmtp();
        var smtp = server.Service(new SmtpConfig { Authentication = MailAuthentication.OAuth2, Username = "box@example.com" });

        var result = await smtp.SendAsync(Sample.Message());

        Assert.Equal(MailErrorCodes.OAuth2Failed, result.Error!.Code);
    }
}

/// <summary>The built-in OAuth 2.0 token provider against a local token endpoint.</summary>
public sealed class OAuth2TokenTests
{
    private sealed class Endpoint : IDisposable
    {
        private readonly HttpListener _listener = new();
        public readonly List<string> Forms = [];
        public string Url { get; }

        public Endpoint(params (int Status, string Body)[] answers)
        {
            int port;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            Url = $"http://127.0.0.1:{port}/token/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                foreach (var (status, body) in answers)
                {
                    var context = await _listener.GetContextAsync();
                    using (var reader = new StreamReader(context.Request.InputStream)) Forms.Add(await reader.ReadToEndAsync());
                    context.Response.StatusCode = status;
                    var bytes = Encoding.UTF8.GetBytes(body);
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
            });
        }

        public void Dispose() => _listener.Close();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Tokens_are_cached_until_shortly_before_expiry_and_a_rotated_refresh_token_is_used()
    {
        using var endpoint = new Endpoint(
            (200, """{"access_token":"one","expires_in":3600,"refresh_token":"r2"}"""),
            (200, """{"access_token":"two","expires_in":"3600"}"""));
        var clock = new Clock();
        using var provider = new OAuth2TokenProvider(
            new MailOAuth2Config { TokenEndpoint = endpoint.Url, ClientId = "id", ClientSecret = "s", RefreshToken = "r1", Scope = "mail" },
            timeProvider: clock);
        string? rotated = null;
        provider.RefreshTokenChanged += value => rotated = value;

        var first = await provider.GetAccessTokenAsync();
        clock.Now = clock.Now.AddMinutes(58);
        var cached = await provider.GetAccessTokenAsync();
        clock.Now = clock.Now.AddMinutes(2);
        var renewed = await provider.GetAccessTokenAsync();

        Assert.Equal(("one", "one", "two", "r2"), (first, cached, renewed, rotated));
        Assert.Contains("grant_type=refresh_token", endpoint.Forms[0]);
        Assert.Contains("refresh_token=r1", endpoint.Forms[0]);
        Assert.Contains("refresh_token=r2", endpoint.Forms[1]);
    }

    [Fact]
    public async Task Without_a_refresh_token_the_client_credentials_grant_is_used_and_refusals_throw()
    {
        using var endpoint = new Endpoint((400, """{"error":"invalid_client"}"""), (503, "busy"));
        using var provider = new OAuth2TokenProvider(new MailOAuth2Config { TokenEndpoint = endpoint.Url, ClientId = "id" });

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetAccessTokenAsync());
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetAccessTokenAsync());

        Assert.Contains("invalid_client", refused.Message);
        Assert.Contains("grant_type=client_credentials", endpoint.Forms[0]);
    }

    [Theory]
    [InlineData("http://example.com/token")]
    [InlineData("ftp://example.com/token")]
    [InlineData("")]
    public async Task A_token_endpoint_must_be_https(string url)
    {
        using var provider = new OAuth2TokenProvider(new MailOAuth2Config { TokenEndpoint = url, ClientId = "id" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetAccessTokenAsync());
    }
}

/// <summary>Validation of the new settings.</summary>
public sealed class SettingsTests
{
    private static IReadOnlyList<string> Errors(Action<MailConfig> change)
    {
        var config = new MailConfig();
        change(config);
        return config.Validate().Errors;
    }

    [Fact]
    public void Accounts_and_new_settings_are_validated()
    {
        Assert.Empty(Errors(c => c.Accounts["support"] = new MailAccountConfig { Imap = new ImapConfig() }));
        Assert.Contains(Errors(c => c.Accounts["empty"] = new MailAccountConfig()), e => e.StartsWith("Accounts.empty needs"));
        Assert.Contains(Errors(c => c.Accounts["a"] = new MailAccountConfig { Smtp = new SmtpConfig { Port = 0 } }), e => e.StartsWith("Accounts.a.Smtp.Port"));
        Assert.Contains(Errors(c => c.Pop3 = new Pop3Config { Host = "" }), e => e == "Pop3.Host is required.");
        Assert.Contains(Errors(c => c.Smtp.Authentication = MailAuthentication.OAuth2), e => e == "Smtp.Username is required for OAuth2.");
        Assert.Contains(Errors(c => c.Smtp.Tls.PinnedCertificateSha256 = ["abc"]), e => e.Contains("64 hexadecimal"));
        Assert.Contains(Errors(c => c.Smtp.Dkim = new MailDkimConfig { Domain = "x.com" }), e => e.StartsWith("Smtp.Dkim"));
        Assert.Contains(Errors(c => c.Smtp = new SmtpConfig { Authentication = MailAuthentication.OAuth2, Username = "u", OAuth2 = new MailOAuth2Config { TokenEndpoint = "http://x.com" } }),
            e => e.Contains("HTTPS"));
    }
}
