using System.Net;
using System.Net.Sockets;
using System.Text;
using CL.Mail.Models;
using CL.Mail.Services;
using MailKit;
using MimeKit;
using Xunit;

namespace Mail.Tests;

/// <summary>Threading and filtering headers on <see cref="ReceivedMessage"/>.</summary>
public sealed class ImapHeaderTests
{
    private static HeaderList Load(string headers)
    {
        using var raw = new MemoryStream(Encoding.UTF8.GetBytes(headers + "\r\n"));
        return HeaderList.Load(raw);
    }

    private static Task<ReceivedMessage> Read(string? headers, string? inReplyTo = null)
    {
        var summary = new MessageSummary(0)
        {
            UniqueId = new UniqueId(1),
            Envelope = new Envelope { InReplyTo = inReplyTo },
            Headers = headers is null ? null : Load(headers)
        };
        return ImapMessageReader.ReadAsync(summary, "INBOX", new ImapConfig(), false, false,
            (_, _, _) => throw new InvalidOperationException("No part may be opened"), default);
    }

    [Fact]
    public async Task Only_the_allow_list_is_exposed()
    {
        var message = await Read("Subject: s\r\nX-Spam-Flag: YES\r\nReceived: from a\r\nReferences: <a@x>\r\n"
            + "Auto-Submitted: auto-replied\r\nPrecedence: bulk\r\nX-Auto-Response-Suppress: All\r\n"
            + "Authentication-Results: mx.example.com; spf=fail\r\nList-Id: <list.example.com>\r\nReturn-Path: <>\r\n");

        Assert.Equal(
            ["Authentication-Results", "Auto-Submitted", "List-Id", "Precedence", "Return-Path", "X-Auto-Response-Suppress"],
            message.Headers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("auto-replied", message.Headers["Auto-Submitted"]);
        Assert.Equal("<>", message.Headers["Return-Path"]);
    }

    [Fact]
    public async Task Names_match_in_any_case_and_are_keyed_canonically()
    {
        var message = await Read("AUTO-SUBMITTED: auto-generated\r\nlist-id: <l.x>\r\n");

        Assert.Equal(["Auto-Submitted", "List-Id"], message.Headers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("auto-generated", message.Headers["auto-submitted"]);
    }

    [Fact]
    public async Task Folded_values_are_unfolded_and_trimmed()
    {
        var message = await Read("Authentication-Results:   mx.example.com;\r\n spf=pass;\r\n dkim=fail   \r\n");

        Assert.Equal("mx.example.com; spf=pass; dkim=fail", message.Headers["Authentication-Results"]);
    }

    [Fact]
    public async Task An_encoded_line_break_does_not_reach_the_value()
    {
        var message = await Read("List-Id: =?utf-8?q?a=0D=0Ab?=\r\n");

        Assert.Equal("ab", message.Headers["List-Id"]);
    }

    [Fact]
    public async Task Long_values_are_clipped()
    {
        var message = await Read($"List-Id: {new string('a', 5000)}\r\n");

        Assert.Equal(new string('a', 2000), message.Headers["List-Id"]);
    }

    [Fact]
    public async Task Clipping_does_not_split_a_surrogate_pair()
    {
        var message = await Read($"List-Id: {new string('a', 1999)}\U0001F4E7tail\r\n");

        Assert.Equal(new string('a', 1999), message.Headers["List-Id"]);
    }

    [Fact]
    public async Task A_repeated_header_gives_its_first_value()
    {
        var message = await Read("Authentication-Results: mx; spf=fail\r\nAuthentication-Results: forged; spf=pass\r\n");

        Assert.Equal("mx; spf=fail", message.Headers["Authentication-Results"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Subject: s\r\n")]
    public async Task Missing_headers_give_an_empty_dictionary(string? headers)
    {
        var message = await Read(headers);

        Assert.Empty(message.Headers);
        Assert.Null(message.References);
        Assert.Null(message.InReplyTo);
    }

    [Fact]
    public void Headers_is_never_null()
    {
        Assert.Empty(new ReceivedMessage().Headers);
        Assert.Empty(new ReceivedMessage { Headers = null! }.Headers);
    }

    [Fact]
    public async Task InReplyTo_and_References_are_set()
    {
        var message = await Read("References: <a@x>\r\n\t<b@x>  <c@x>\r\n", inReplyTo: "c@x");

        Assert.Equal("c@x", message.InReplyTo);
        Assert.Equal("<a@x> <b@x> <c@x>", message.References);
    }

    [Theory]
    [InlineData(null, "In-Reply-To: <b@x>\r\n", "b@x")]
    [InlineData("", "In-Reply-To: <b@x>\r\n", "b@x")]
    [InlineData(null, "In-Reply-To: Your message of Monday\r\n\t<b@x> <a@x>\r\n", "b@x")]
    [InlineData("env@x", "In-Reply-To: <b@x>\r\n", "env@x")]
    [InlineData(null, "In-Reply-To: \r\n", null)]
    public async Task InReplyTo_comes_from_the_header_when_the_envelope_has_none(string? envelope, string header, string? expected)
    {
        var message = await Read(header, envelope);

        Assert.Equal(expected, message.InReplyTo);
        Assert.Empty(message.Headers);
    }

    [Fact]
    public async Task A_very_long_References_keeps_the_root_and_the_latest_whole_ids()
    {
        var ids = Enumerable.Range(0, 1000).Select(i => $"<message-{i:D4}@example.com>").ToList();
        var message = await Read($"References: {string.Join("\r\n ", ids)}\r\n");

        var kept = message.References!.Split(' ');
        Assert.InRange(message.References.Length, 7900, 8000);
        Assert.Equal(ids[0], kept[0]);
        Assert.Equal(ids.TakeLast(kept.Length - 1), kept.Skip(1));
    }

    [Theory]
    [InlineData("fetch")]
    [InlineData("get")]
    [InlineData("search")]
    public async Task Each_read_asks_for_the_named_header_fields_and_fills_the_properties(string operation)
    {
        using var server = new ScriptedImapServer(
            "In-Reply-To: <b@x>\r\nReferences: <a@x>\r\n\t<b@x>\r\nPrecedence: bulk\r\n\r\n");
        using var imap = new ImapService(new ImapConfig
        {
            Host = "127.0.0.1", Port = server.Port, Username = "u", Password = "p",
            SecurityMode = MailSecurityMode.None, TimeoutSeconds = 5
        });

        ReceivedMessage message;
        if (operation == "get")
        {
            var result = await imap.GetMessageAsync("INBOX", 7);
            Assert.True(result.IsSuccess, result.Error?.ToString());
            message = result.Value!;
        }
        else
        {
            var result = operation == "fetch"
                ? await imap.FetchMessagesAsync("INBOX", 0, 10)
                : await imap.SearchAsync("INBOX", ImapSearchCriteria.All());
            Assert.True(result.IsSuccess, result.Error?.ToString());
            message = Assert.Single(result.Value!);
        }

        Assert.Equal("b@x", message.InReplyTo);
        Assert.Equal("<a@x> <b@x>", message.References);
        Assert.Equal("bulk", Assert.Single(message.Headers).Value);

        // A get also fetches the content of the single part (BODY[TEXT], never the whole message).
        var fetch = Assert.Single(server.Commands, c => c.Contains("HEADER", StringComparison.Ordinal));
        Assert.Contains("BODY.PEEK[HEADER.FIELDS (REFERENCES IN-REPLY-TO AUTO-SUBMITTED PRECEDENCE X-AUTO-RESPONSE-SUPPRESS "
            + "AUTHENTICATION-RESULTS LIST-ID RETURN-PATH)]", fetch, StringComparison.Ordinal);
        Assert.DoesNotContain("[HEADER]", fetch, StringComparison.Ordinal);
    }

    /// <summary>Just enough IMAP4rev1 for one connection reading one message with UID 7.</summary>
    private sealed class ScriptedImapServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _commands = [];
        private readonly string _headers;

        public ScriptedImapServer(string headers)
        {
            _headers = headers;
            _listener.Start();
            _ = RunAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public IReadOnlyList<string> Commands
        {
            get { lock (_commands) return [.. _commands]; }
        }

        private async Task RunAsync()
        {
            try
            {
                using var tcp = await _listener.AcceptTcpClientAsync();
                var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                Task Write(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

                await Write("* OK [CAPABILITY IMAP4rev1] ready\r\n");
                while (await reader.ReadLineAsync() is { } line)
                {
                    lock (_commands) _commands.Add(line);
                    var parts = line.Split(' ');
                    var tag = parts[0];
                    var command = parts[1] == "UID" ? parts[2] : parts[1];
                    var done = "done";

                    if (command == "CAPABILITY") await Write("* CAPABILITY IMAP4rev1\r\n");
                    if (command == "LIST")
                        await Write(line.EndsWith("\"\"", StringComparison.Ordinal)
                            ? "* LIST (\\Noselect) \"/\" \"\"\r\n"
                            : "* LIST () \"/\" INBOX\r\n");
                    if (command == "EXAMINE")
                    {
                        await Write("* 1 EXISTS\r\n* 0 RECENT\r\n* OK [UIDVALIDITY 1] ok\r\n");
                        done = "[READ-ONLY] done";
                    }
                    if (command == "SEARCH") await Write("* SEARCH 7\r\n");
                    if (command == "FETCH" && !line.Contains("HEADER.FIELDS", StringComparison.Ordinal))
                        await Write("* 1 FETCH (UID 7 BODY[TEXT]<0> {0}\r\n)\r\n");
                    else if (command == "FETCH")
                    {
                        var start = line.IndexOf("HEADER.FIELDS", StringComparison.Ordinal);
                        var section = start < 0 ? "" : $" BODY[{line[start..line.IndexOf(']', start)]}] {{{_headers.Length}}}\r\n{_headers}";
                        var structure = line.Contains("BODYSTRUCTURE", StringComparison.Ordinal)
                            ? " BODYSTRUCTURE (\"APPLICATION\" \"OCTET-STREAM\" NIL NIL NIL \"BINARY\" 0)"
                            : "";
                        await Write("* 1 FETCH (UID 7 FLAGS () ENVELOPE (NIL \"s\" NIL NIL NIL NIL NIL NIL \"<b@x>\" \"<m@x>\")"
                            + $"{structure}{section})\r\n");
                    }

                    await Write($"{tag} OK {done}\r\n");
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // The client or the test closed the connection.
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
