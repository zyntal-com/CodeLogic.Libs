using System.Net;
using System.Net.Sockets;
using System.Text;
using CL.Mail.Models;
using CL.Mail.Services;
using CodeLogic.Core.Results;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Security;
using Xunit;

namespace Mail.Tests;

/// <summary>Hostile or awkward input, and failures that must be reported as failures.</summary>
public sealed class MailHardeningTests
{
    private const int Sign = 0x02, Encrypt = 0x04 | 0x08, Certify = 0x01;

    private static string Armor(Action<Stream> write)
    {
        using var bytes = new MemoryStream();
        using (var armored = new ArmoredOutputStream(bytes)) write(armored);
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    /// <summary>A certifying primary key with the given subkeys, each with its declared usage.</summary>
    private static (string Public, string Secret, long[] SubKeys) PgpKeys(string user, params int[] subKeyUsage)
    {
        var generator = GeneratorUtilities.GetKeyPairGenerator("RSA");
        generator.Init(new Org.BouncyCastle.Crypto.KeyGenerationParameters(new SecureRandom(), 2048));
        PgpKeyPair Pair() => new(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), DateTime.UtcNow);
        static PgpSignatureSubpacketVector Usage(int flags)
        {
            var packets = new PgpSignatureSubpacketGenerator();
            packets.SetKeyFlags(false, flags);
            return packets.Generate();
        }

        var rings = new PgpKeyRingGenerator(PgpSignature.PositiveCertification, Pair(), user, SymmetricKeyAlgorithmTag.Aes256,
            "pass".ToCharArray(), true, Usage(Certify), null, new SecureRandom());
        var ids = new List<long>();
        foreach (var usage in subKeyUsage)
        {
            var sub = Pair();
            ids.Add(sub.KeyId);
            rings.AddSubKey(sub, Usage(usage), null);
        }
        return (Armor(s => rings.GeneratePublicKeyRing().Encode(s)), Armor(s => rings.GenerateSecretKeyRing().Encode(s)), [.. ids]);
    }

    [Fact]
    public void Pgp_uses_each_key_for_what_it_declares()
    {
        var keys = PgpKeys("A <a@example.com>", Sign, Encrypt);
        using var context = new MemoryPgpContext();
        context.AddSecretKey(keys.Secret, "pass");

        Assert.Equal(keys.SubKeys[1], MemoryPgpContext.EncryptionKey(keys.Public).KeyId);
        Assert.Equal(keys.SubKeys[0], context.SigningKey().KeyId);
    }

    [Fact]
    public async Task Every_pgp_recipient_can_decrypt_whatever_the_order()
    {
        var first = PgpKeys("First <first@example.com>", Encrypt);
        var second = PgpKeys("Second <second@example.com>", Encrypt);
        var raw = await Sample.Raw(Sample.Message() with { Protection = new PgpProtection { RecipientKeys = [first.Public, second.Public] } });

        foreach (var recipient in new[] { first, second })
        {
            using var input = new MemoryStream(raw);
            var opened = await SecureMailReader.OpenAsync(input,
                new MailOpenOptions { PgpSecretKeys = [(recipient.Secret, "pass")] });

            Assert.True(opened.IsSuccess, opened.Error?.ToString());
            Assert.Equal("body text", opened.Value!.Message.TextBody!.TrimEnd());
        }
    }

    [Fact]
    public async Task A_pgp_message_that_expands_beyond_the_limit_is_refused()
    {
        var keys = PgpKeys("To <to@example.com>", Encrypt);
        var raw = await Sample.Raw(Sample.Message() with
        {
            TextBody = new string('a', 4_000_000), Protection = new PgpProtection { RecipientKeys = [keys.Public] }
        });

        using var input = new MemoryStream(raw);
        var opened = await SecureMailReader.OpenAsync(input, new MailOpenOptions
        {
            PgpSecretKeys = [(keys.Secret, "pass")], Limits = new MailReadLimits { MaxMessageBytes = 100_000 }
        });

        Assert.True(raw.Length < 200_000, "the test needs a compressed message");
        Assert.Equal(MailErrorCodes.MessageTooLarge, opened.Error!.Code);
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("broken");
    }

    [Fact]
    public async Task Appending_a_raw_message_returns_failures_instead_of_throwing()
    {
        using var imap = new ImapService(new ImapConfig { Host = "127.0.0.1", Port = 1 });

        using var message = Sample.Eml("Subject: s\n\nx");
        using var failing = new BrokenStream();
        var cancelled = await imap.AppendRawAsync("INBOX", message, cancellationToken: new CancellationToken(true));
        var broken = await imap.AppendRawAsync("INBOX", failing);

        Assert.Equal(MailErrorCodes.Cancelled, cancelled.Error!.Code);
        Assert.Equal(MailErrorCodes.InvalidMessage, broken.Error!.Code);
    }

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:99991231")]
    [InlineData("DTSTART:99991231T230000Z\nDURATION:P2D")]
    [InlineData("DTSTART:20260101T000000Z\nDURATION:P99999999999D")]
    public void A_calendar_date_out_of_range_is_a_failure(string times)
    {
        var parsed = MailCalendarInvite.Parse($"BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:u\n{times}\nEND:VEVENT\nEND:VCALENDAR");

        Assert.Equal(MailErrorCodes.InvalidCalendar, parsed.Error!.Code);
    }

    [Theory]
    [InlineData("a@x.test (\r\nATTENDEE;PARTSTAT=ACCEPTED:mailto:evil@x.test\r\n)")]
    [InlineData("Name <a@x.test>")]
    public void A_participant_address_cannot_add_calendar_lines(string address)
    {
        var invite = new MailCalendarInvite
        {
            Uid = "u", Summary = "s", Start = DateTimeOffset.UnixEpoch, End = DateTimeOffset.UnixEpoch.AddHours(1),
            Attendees = [new MailCalendarAttendee(address, "N\r\nX:1")]
        };

        Assert.NotNull(invite.Problem());
        var lines = invite.ToICalendar().Replace("\r\n ", "").Split("\r\n");
        Assert.DoesNotContain(lines, line => line.StartsWith("X:", StringComparison.Ordinal));
        Assert.Single(lines, line => line.StartsWith("ATTENDEE", StringComparison.Ordinal));
    }

    [Fact]
    public void A_received_name_cannot_add_lines_to_a_quote_or_a_forward()
    {
        var original = new ReceivedMessage
        {
            From = "bob@example.com", FromName = "Bob\r\n\r\nPay to account 123", Subject = "s\r\nPay now", TextBody = "hi"
        };

        var quote = MailBuilder.Quote(original).Split('\n');
        var forward = new MailBuilder("me@example.com").Forwarding(original).To("x@example.com").Build();

        Assert.Equal(2, quote.Length);
        Assert.DoesNotContain(forward.TextBody!.Split('\n'), line => line.StartsWith("Pay", StringComparison.Ordinal));
    }

    [Fact]
    public void A_truncated_message_cannot_be_forwarded()
    {
        var original = new ReceivedMessage { Subject = "s", ContentTruncated = true };

        Assert.Throws<InvalidOperationException>(() => new MailBuilder("me@example.com").Forwarding(original));
    }

    /// <summary>A scripted POP3 server with one message; the answer to QUIT is the test's.</summary>
    private static async Task<Result<int>> DeleteAgainst(string? quitAnswer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var served = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            Task Write(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n")).AsTask();
            await Write("+OK ready");
            while (await reader.ReadLineAsync() is { } line)
            {
                var command = line.Split(' ')[0];
                if (command == "QUIT")
                {
                    if (quitAnswer is not null) await Write(quitAnswer);
                    return;
                }
                await Write(command switch
                {
                    "CAPA" => "+OK\r\nUIDL\r\nUSER\r\n.",
                    "STAT" => "+OK 1 100",
                    "UIDL" => "+OK\r\n1 one\r\n.",
                    "AUTH" => "-ERR no",
                    _ => "+OK"
                });
            }
        });
        try
        {
            using var pop3 = new Pop3Service(new Pop3Config
            {
                Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, SecurityMode = MailSecurityMode.None,
                Username = "u", Password = "p", TimeoutSeconds = 5
            });
            var result = await pop3.DeleteMessagesAsync(["one"]);
            await served;
            return result;
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task A_pop3_deletion_counts_only_when_the_server_confirms_it()
    {
        var accepted = await DeleteAgainst("+OK bye");
        var refused = await DeleteAgainst("-ERR some deleted messages not removed");
        var dropped = await DeleteAgainst(null);

        Assert.True(accepted.IsSuccess, accepted.Error?.ToString());
        Assert.Equal(1, accepted.Value);
        Assert.Equal(MailErrorCodes.Pop3Rejected, refused.Error!.Code);
        Assert.Contains("not removed", refused.Error.Message);
        Assert.Equal(MailErrorCodes.Pop3ConnectionFailed, dropped.Error!.Code);
    }

    [Fact]
    public async Task A_call_waiting_for_a_replaced_imap_service_does_not_reconnect_it()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            // Accepts and never greets: the first call holds the connection until it is cancelled.
            var accepted = listener.AcceptTcpClientAsync();
            using var imap = new ImapService(new ImapConfig
            {
                Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, SecurityMode = MailSecurityMode.None,
                TimeoutSeconds = 30
            });
            using var cancel = new CancellationTokenSource();
            var holding = imap.ConnectAsync(cancel.Token);
            using var first = await accepted;
            var waiting = imap.ListFoldersAsync();
            var retiring = imap.RetireAsync(CancellationToken.None);

            await cancel.CancelAsync();
            await holding;
            var result = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
            await retiring.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(MailErrorCodes.ImapConnectionFailed, result.Error!.Code);
            Assert.False(listener.Pending());
        }
        finally { listener.Stop(); }
    }
}
