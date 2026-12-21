using CL.Mail;
using CL.Mail.Models;
using CL.Mail.Services;
using CodeLogic;                     // Libraries, CodeLogicOptions
using CodeLogic.Core.Results;
using Xunit;

namespace Mail.Tests;

// ── CL.Mail tests ───────────────────────────────────────────────────────────────
// HYBRID strategy:
//   • The template engine (SimpleTemplateEngine) and the fluent MailBuilder are pure,
//     offline, in-memory components — they are exercised directly with no runtime boot.
//   • Actually sending mail requires a live SMTP server, so that single test is
//     env-gated and SKIPS unless CL_MAIL_TEST_SMTP_* variables are present.

// ── SimpleTemplateEngine (offline, direct instantiation) ─────────────────────────

public sealed class SimpleTemplateEngineTests
{
    private static readonly SimpleTemplateEngine Engine = new();

    private static async Task<RenderedTemplate> Render(
        MailTemplate template,
        Dictionary<string, object?>? variables = null)
    {
        var result = await Engine.RenderAsync(template, variables ?? [], CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.ToString());
        Assert.Null(result.Error);
        Assert.NotNull(result.Value);
        return result.Value!;
    }

    [Fact]
    public async Task Variable_substitution_replaces_placeholder()
    {
        var template = MailTemplate.Create(
            id: "welcome",
            subject: "Hi {{name}}",
            textBody: "Hello {{name}}, welcome to {{site}}!");

        var rendered = await Render(template, new() { ["name"] = "Alice", ["site"] = "CodeLogic" });

        Assert.Equal("Hi Alice", rendered.Subject);
        Assert.Equal("Hello Alice, welcome to CodeLogic!", rendered.TextBody);
    }

    [Fact]
    public async Task Subject_and_both_bodies_are_rendered()
    {
        var template = MailTemplate.Create(
            id: "all",
            subject: "Order {{id}}",
            textBody: "Text for {{id}}",
            htmlBody: "<p>HTML for {{id}}</p>");

        var rendered = await Render(template, new() { ["id"] = "42" });

        Assert.Equal("Order 42", rendered.Subject);
        Assert.Equal("Text for 42", rendered.TextBody);
        Assert.Equal("<p>HTML for 42</p>", rendered.HtmlBody);
    }

    [Fact]
    public async Task Layout_receives_named_sections_and_the_remaining_body()
    {
        var layout = MailTemplate.Create("layout", "ignored",
            textBody: "<{{header}}>|{{body}}|<{{footer}}>",
            htmlBody: "<h1>{{header}}</h1>{{body}}");
        var child = MailTemplate.Create("child", "Hi {{name}}",
            textBody: "{{#section header}}\nTop {{name}}\n{{/section}}Main {{#if vip}}VIP{{#else}}std{{/if}}{{#each items}}[{{n}}]{{/each}}{{#section footer}}Bye{{/section}}",
            htmlBody: "{{#section header}}<b>{{name}}</b>{{/section}}<p>{{name}}</p>") with { Layout = "layout" };
        var engine = new SimpleTemplateEngine(new SingleLayoutProvider(layout));

        var result = await engine.RenderAsync(child, new()
        {
            ["name"] = "A&B",
            ["vip"] = true,
            ["items"] = new[] { new Dictionary<string, object?> { ["n"] = 1 }, new Dictionary<string, object?> { ["n"] = 2 } }
        });

        Assert.True(result.IsSuccess, result.Error?.ToString());
        Assert.Equal("Hi A&B", result.Value!.Subject);
        Assert.Equal("<Top A&B>|Main VIP[1][2]|<Bye>", result.Value.TextBody);
        Assert.Equal("<h1><b>A&amp;B</b></h1><p>A&amp;B</p>", result.Value.HtmlBody);
    }

    private sealed class SingleLayoutProvider(MailTemplate layout) : IMailTemplateProvider
    {
        public Task<Result<MailTemplate>> LoadTemplateAsync(string templateId, CancellationToken cancellationToken = default) =>
            Task.FromResult(templateId == layout.Id
                ? Result<MailTemplate>.Success(layout)
                : Result<MailTemplate>.Failure(Error.NotFound(MailErrorCodes.TemplateNotFound, templateId)));
        public Task<Result<IReadOnlyList<string>>> ListTemplatesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<IReadOnlyList<string>>.Success([layout.Id]));
        public Task<Result> SaveTemplateAsync(MailTemplate template, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());
    }

    [Fact]
    public async Task If_block_includes_content_when_flag_is_truthy()
    {
        var template = MailTemplate.Create("if-true", "s", textBody: "[{{#if flag}}YES{{/if}}]");

        var rendered = await Render(template, new() { ["flag"] = true });

        Assert.Equal("[YES]", rendered.TextBody);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData("")]
    [InlineData("false")]
    public async Task If_block_excludes_content_when_flag_is_falsy(object? falsy)
    {
        var template = MailTemplate.Create("if-false", "s", textBody: "[{{#if flag}}YES{{/if}}]");

        var rendered = await Render(template, new() { ["flag"] = falsy });

        Assert.Equal("[]", rendered.TextBody);
    }

    [Fact]
    public async Task If_else_picks_the_true_branch()
    {
        var template = MailTemplate.Create("ifelse", "s", textBody: "{{#if flag}}A{{#else}}B{{/if}}");

        var rendered = await Render(template, new() { ["flag"] = true });

        Assert.Equal("A", rendered.TextBody);
    }

    [Fact]
    public async Task If_else_picks_the_false_branch()
    {
        var template = MailTemplate.Create("ifelse", "s", textBody: "{{#if flag}}A{{#else}}B{{/if}}");

        var rendered = await Render(template, new() { ["flag"] = false });

        Assert.Equal("B", rendered.TextBody);
    }

    [Fact]
    public async Task Each_block_repeats_per_item()
    {
        var template = MailTemplate.Create("each", "s", textBody: "{{#each items}}[{{name}}]{{/each}}");

        var items = new List<Dictionary<string, object?>>
        {
            new() { ["name"] = "one" },
            new() { ["name"] = "two" },
            new() { ["name"] = "three" },
        };

        var rendered = await Render(template, new() { ["items"] = items });

        Assert.Equal("[one][two][three]", rendered.TextBody);
    }

    [Fact]
    public async Task Each_block_over_simple_values_renders_nothing_for_empty_list()
    {
        var template = MailTemplate.Create("each-empty", "s", textBody: "start{{#each items}}X{{/each}}end");

        var rendered = await Render(template, new() { ["items"] = new List<string>() });

        Assert.Equal("startend", rendered.TextBody);
    }

    [Fact]
    public void Engine_reports_its_name()
    {
        Assert.Equal("Simple", new SimpleTemplateEngine().Name);
    }
}

// ── MailBuilder (offline, direct instantiation) ──────────────────────────────────

// ── SimpleTemplateEngine: HTML encoding, raw values, single-pass substitution, layouts ──
public sealed class SimpleTemplateEngineEncodingTests
{
    private static async Task<RenderedTemplate> Render(SimpleTemplateEngine engine, MailTemplate template, Dictionary<string, object?> variables)
    {
        var result = await engine.RenderAsync(template, variables, CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.ToString());
        return result.Value!;
    }

    private static Task<RenderedTemplate> Render(MailTemplate template, Dictionary<string, object?> variables) =>
        Render(new SimpleTemplateEngine(), template, variables);

    [Fact]
    public async Task Html_body_encodes_values_in_every_syntax()
    {
        var template = MailTemplate.Create("enc", "s", htmlBody: "<p>{{a}}|${a}|{a}</p>");
        var rendered = await Render(template, new() { ["a"] = "<script>x</script>&\"" });
        Assert.Equal("<p>&lt;script&gt;x&lt;/script&gt;&amp;&quot;|&lt;script&gt;x&lt;/script&gt;&amp;&quot;|&lt;script&gt;x&lt;/script&gt;&amp;&quot;</p>", rendered.HtmlBody);
    }

    [Fact]
    public async Task Subject_and_text_body_are_not_encoded()
    {
        var template = MailTemplate.Create("plain", "Re: {{a}}", textBody: "Hi {{a}}");
        var rendered = await Render(template, new() { ["a"] = "Tom & <Jerry>" });
        Assert.Equal("Re: Tom & <Jerry>", rendered.Subject);
        Assert.Equal("Hi Tom & <Jerry>", rendered.TextBody);
    }

    [Fact]
    public async Task Triple_braces_insert_trusted_html_raw()
    {
        var template = MailTemplate.Create("raw", "s", htmlBody: "<div>{{{block}}}</div>");
        var rendered = await Render(template, new() { ["block"] = "<b>bold</b>" });
        Assert.Equal("<div><b>bold</b></div>", rendered.HtmlBody);
    }

    [Fact]
    public async Task Placeholders_inside_values_are_not_expanded()
    {
        var template = MailTemplate.Create("once", "{{a}}", textBody: "{{a}} / {{b}}", htmlBody: "{{a}}");
        var rendered = await Render(template, new() { ["a"] = "${b} {b} {{b}} {{{b}}}", ["b"] = "SECRET" });
        Assert.Equal("${b} {b} {{b}} {{{b}}}", rendered.Subject);
        Assert.Equal("${b} {b} {{b}} {{{b}}} / SECRET", rendered.TextBody);
        Assert.DoesNotContain("SECRET", rendered.HtmlBody);
    }

    [Fact]
    public async Task Loop_values_are_encoded_and_not_expanded_again()
    {
        var template = MailTemplate.Create("loop", "s", htmlBody: "{{#each items}}<li>{{name}}</li>{{/each}}");
        var items = new List<Dictionary<string, object?>> { new() { ["name"] = "<i>x</i>" }, new() { ["name"] = "{token}" } };
        var rendered = await Render(template, new() { ["items"] = items, ["token"] = "SECRET" });
        Assert.Equal("<li>&lt;i&gt;x&lt;/i&gt;</li><li>{token}</li>", rendered.HtmlBody);
    }

    [Fact]
    public async Task Unknown_placeholders_are_left_as_they_are()
    {
        var template = MailTemplate.Create("unknown", "s", textBody: "{{missing}} {{{missing}}} {nope}");
        var rendered = await Render(template, new());
        Assert.Equal("{{missing}} {{{missing}}} {nope}", rendered.TextBody);
    }

    [Fact]
    public async Task Layout_gets_the_child_sections_raw_and_its_own_values_encoded()
    {
        var layout = new MailTemplate
        {
            Id = "shell",
            Subject = "",
            TextBody = "TEXT[{{body}}] {{site}}",
            HtmlBody = "<html><h1>{{site}}</h1>{{body}}<footer>{{footer}}</footer></html>"
        };
        var engine = new SimpleTemplateEngine(new MemoryTemplates(layout));
        var child = new MailTemplate
        {
            Id = "child",
            Subject = "s",
            Layout = "shell",
            TextBody = "Hello {{name}}",
            HtmlBody = "<p>Hello {{name}}</p>{{#section footer}}<small>bye</small>{{/section}}"
        };

        var rendered = await Render(engine, child, new() { ["name"] = "<Ann>", ["site"] = "A&B" });

        Assert.Equal("<html><h1>A&amp;B</h1><p>Hello &lt;Ann&gt;</p><footer><small>bye</small></footer></html>", rendered.HtmlBody);
        Assert.Equal("TEXT[Hello <Ann>] A&B", rendered.TextBody);
    }

    private sealed class MemoryTemplates(params MailTemplate[] templates) : IMailTemplateProvider
    {
        public Task<Result<MailTemplate>> LoadTemplateAsync(string templateId, CancellationToken cancellationToken = default) =>
            Task.FromResult(templates.FirstOrDefault(t => t.Id == templateId) is { } template
                ? Result<MailTemplate>.Success(template)
                : Result<MailTemplate>.Failure(Error.NotFound(MailErrorCodes.TemplateNotFound, $"Template '{templateId}' not found")));

        public Task<Result<IReadOnlyList<string>>> ListTemplatesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<IReadOnlyList<string>>.Success(templates.Select(t => t.Id).ToList()));

        public Task<Result> SaveTemplateAsync(MailTemplate template, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure(Error.Validation(MailErrorCodes.Unknown, "read-only")));
    }
}

public sealed class MailBuilderTests
{
    [Fact]
    public void Build_sets_all_supplied_fields()
    {
        var message = new MailBuilder()
            .From("sender@example.com")
            .To("recipient@example.com")
            .Subject("Hello")
            .TextBody("Body text")
            .Build();

        Assert.Equal("sender@example.com", message.From);
        Assert.Equal("Hello", message.Subject);
        Assert.Equal("Body text", message.TextBody);
        Assert.Single(message.To);
        Assert.Equal("recipient@example.com", message.To[0]);
    }

    [Fact]
    public void To_accumulates_into_a_list()
    {
        var message = new MailBuilder()
            .From("s@example.com")
            .To("a@example.com")
            .To("b@example.com")
            .Subject("multi")
            .TextBody("x")
            .Build();

        Assert.Equal(2, message.To.Count);
        Assert.Contains("a@example.com", message.To);
        Assert.Contains("b@example.com", message.To);
    }

    [Fact]
    public void Build_throws_when_from_missing()
    {
        var builder = new MailBuilder()
            .To("r@example.com")
            .Subject("s")
            .TextBody("b");

        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    [Fact]
    public void Build_throws_when_no_recipient()
    {
        var builder = new MailBuilder()
            .From("s@example.com")
            .Subject("s")
            .TextBody("b");

        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    [Fact]
    public void Build_throws_when_subject_missing()
    {
        var builder = new MailBuilder()
            .From("s@example.com")
            .To("r@example.com")
            .TextBody("b");

        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    [Fact]
    public void Build_throws_when_no_body()
    {
        var builder = new MailBuilder()
            .From("s@example.com")
            .To("r@example.com")
            .Subject("s");

        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    [Fact]
    public void Default_sender_is_used_when_from_is_not_called()
    {
        var message = new MailBuilder("noreply@example.com", "Example")
            .To("r@example.com").Subject("s").TextBody("b").Build();

        Assert.Equal("noreply@example.com", message.From);
        Assert.Equal("Example", message.FromName);
    }

    [Fact]
    public void Explicit_sender_wins_over_the_default()
    {
        var message = new MailBuilder("noreply@example.com", "Example")
            .From("alice@example.com").To("r@example.com").Subject("s").TextBody("b").Build();

        Assert.Equal("alice@example.com", message.From);
        Assert.Null(message.FromName);
    }

    [Fact]
    public void Reply_to_is_carried_on_the_message()
    {
        var message = new MailBuilder().From("s@example.com").ReplyTo("help@example.com")
            .To("r@example.com").Subject("s").TextBody("b").Build();

        Assert.Equal(["help@example.com"], message.ReplyTo);
    }

    [Fact]
    public void HtmlBody_alone_satisfies_the_body_requirement()
    {
        var message = new MailBuilder()
            .From("s@example.com")
            .To("r@example.com")
            .Subject("s")
            .HtmlBody("<p>hi</p>")
            .Build();

        Assert.Equal("<p>hi</p>", message.HtmlBody);
        Assert.Null(message.TextBody);
    }
}

// ── Error codes and kinds (offline: validation runs before any connection) ───────

public sealed class MailErrorTests
{
    private static SmtpService Smtp(string host = "127.0.0.1", int port = 1) =>
        new(new SmtpConfig { Host = host, Port = port, SecurityMode = MailSecurityMode.None, TimeoutSeconds = 5 });

    [Theory]
    [InlineData("<ticket-1@example.com>")]
    [InlineData("ticket-1@example.com")]
    public void A_caller_chosen_message_id_is_used_with_or_without_angle_brackets(string id)
    {
        var message = Message() with { MessageId = id };
        var mime = (MimeKit.MimeMessage)typeof(SmtpService).GetMethod("BuildMimeMessage", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [message])!;
        Assert.Equal("ticket-1@example.com", mime.MessageId);
    }

    [Theory]
    [InlineData("no-at-sign")]
    [InlineData("a b@example.com")]
    [InlineData("a@b@example.com")]
    [InlineData("<a@example.com>\r\nBcc: x@y.z")]
    public async Task An_invalid_message_id_is_refused(string id)
    {
        var error = await SendFailure(Message() with { MessageId = id });
        Assert.Equal(MailErrorCodes.InvalidHeader, error.Code);
    }

    [Fact]
    public void The_builder_passes_the_message_id_on()
    {
        var message = new MailBuilder("from@example.com").To("to@example.com").Subject("s").TextBody("b").MessageId("<x@example.com>").Build();
        Assert.Equal("<x@example.com>", message.MessageId);
        Assert.Null(new MailBuilder("from@example.com").To("to@example.com").Subject("s").TextBody("b").Build().MessageId);
    }

    private static MailMessage Message(
        string from = "sender@example.com",
        string[]? to = null,
        string subject = "Hi",
        string? text = "Body",
        string[]? attachments = null) => new()
    {
        From = from,
        To = to ?? ["to@example.com"],
        Subject = subject,
        TextBody = text,
        Attachments = attachments ?? []
    };

    private static async Task<Error> SendFailure(MailMessage message, SmtpService? smtp = null)
    {
        var result = await (smtp ?? Smtp()).SendAsync(message, CancellationToken.None);
        Assert.True(result.IsFailure);
        return result.Error!;
    }

    [Fact]
    public async Task Empty_recipient_list_is_a_validation_error()
    {
        var error = await SendFailure(Message(to: []));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidRecipient, error.Code);
    }

    [Fact]
    public async Task Malformed_recipient_is_a_validation_error()
    {
        var error = await SendFailure(Message(to: ["not-an-address"]));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidRecipient, error.Code);
    }

    [Fact]
    public async Task Missing_sender_is_a_validation_error()
    {
        var error = await SendFailure(Message(from: " "));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidSender, error.Code);
    }

    [Fact]
    public async Task Missing_subject_is_a_validation_error()
    {
        var error = await SendFailure(Message(subject: ""));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidSubject, error.Code);
    }

    [Theory]
    [InlineData("Subject line\r\nBcc: victim@example.com")]
    [InlineData("Subject\nline")]
    [InlineData("Subject\rline")]
    public async Task Subject_with_a_line_break_is_a_validation_error(string subject)
    {
        var error = await SendFailure(Message(subject: subject));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidSubject, error.Code);
    }

    [Theory]
    [InlineData("Alice\r\nBcc: victim@example.com")]
    [InlineData("Alice\nSmith")]
    public async Task FromName_with_a_line_break_is_a_validation_error(string fromName)
    {
        var error = await SendFailure(Message() with { FromName = fromName });
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidSender, error.Code);
    }

    [Theory]
    [InlineData("X-Bad:Name", "v")]
    [InlineData("X Bad", "v")]
    [InlineData("", "v")]
    [InlineData("X-Ünicode", "v")]
    [InlineData("X-Tab\t", "v")]
    [InlineData("X-Fine", "line\r\nBcc: victim@example.com")]
    [InlineData("X-Fine", "line\nbreak")]
    [InlineData("X-Fine", "nul\0")]
    [InlineData("From", "attacker@example.com")]
    [InlineData("bcc", "hidden@example.com")]
    [InlineData("Content-Type", "text/plain")]
    public async Task Invalid_custom_header_is_a_validation_error(string name, string value)
    {
        var error = await SendFailure(Message() with { Headers = new Dictionary<string, string> { [name] = value } });
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidHeader, error.Code);
    }

    [Fact]
    public async Task Valid_custom_headers_pass_validation_and_fail_only_at_the_connection()
    {
        var error = await SendFailure(Message() with
        {
            FromName = "Alice Ünicode",
            Subject = "Grüße",
            Headers = new Dictionary<string, string>
            {
                ["X-Campaign"] = "autumn",
                ["In-Reply-To"] = "<abc@example.com>",
                ["List-Unsubscribe"] = "<mailto:u@example.com>",
                ["X-Note"] = "tabs\tand ünicode are fine"
            },
            ReplyTo = ["reply@example.com"]
        });

        Assert.Equal(MailErrorCodes.SmtpConnectionFailed, error.Code);
    }

    [Theory]
    [InlineData("Sender")]
    [InlineData("Reply-To")]
    [InlineData("reply-to")]
    [InlineData("Message-Id")]
    [InlineData("Message-ID")]
    [InlineData("Date")]
    [InlineData("Return-Path")]
    [InlineData("Received")]
    [InlineData("Resent-From")]
    [InlineData("To")]
    [InlineData("Cc")]
    [InlineData("Subject")]
    [InlineData("MIME-Version")]
    public async Task Sender_and_identity_headers_cannot_be_supplied(string name)
    {
        var error = await SendFailure(Message() with { Headers = new Dictionary<string, string> { [name] = "x@example.com" } });
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidHeader, error.Code);
    }

    [Fact]
    public async Task Malformed_reply_to_is_a_validation_error()
    {
        var error = await SendFailure(Message() with { ReplyTo = ["a@example.com\r\nBcc: victim@example.com"] });
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidRecipient, error.Code);
    }

    [Fact]
    public async Task Unknown_security_mode_fails_closed()
    {
        var smtp = new SmtpService(new SmtpConfig { Host = "127.0.0.1", Port = 1, SecurityMode = (MailSecurityMode)42 });
        var error = await SendFailure(Message(), smtp);
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.SmtpConfigInvalid, error.Code);
    }

    [Fact]
    public void Config_with_unknown_security_modes_is_invalid()
    {
        var config = new MailConfig { Smtp = { SecurityMode = (MailSecurityMode)42 } };
        Assert.False(config.Validate().IsValid);

        config = new MailConfig { Imap = new ImapConfig { SecurityMode = (MailSecurityMode)7 } };
        Assert.False(config.Validate().IsValid);
    }

    [Theory]
    [InlineData("not-an-address", null)]
    [InlineData("ok@example.com", "Name\r\nBcc: x@example.com")]
    public void Config_with_a_bad_default_sender_is_invalid(string email, string? name)
    {
        var config = new MailConfig { DefaultFromEmail = email, DefaultFromName = name };
        Assert.False(config.Validate().IsValid);
    }

    [Theory]
    [InlineData("relative/file.pdf")]
    [InlineData("file.pdf")]
    [InlineData("../etc/passwd")]
    public async Task Relative_attachment_path_is_a_validation_error(string path)
    {
        var error = await SendFailure(Message(attachments: [path]));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidAttachment, error.Code);
    }

    [Fact]
    public async Task Attachment_outside_the_base_directory_is_refused()
    {
        var root = Path.Combine(Path.GetTempPath(), "cl_mail_att_" + Guid.NewGuid().ToString("N"));
        var allowed = Path.Combine(root, "allowed");
        var sibling = Path.Combine(root, "allowed-not");   // shares the prefix, not the directory
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(sibling);
        try
        {
            var inside = Path.Combine(allowed, "in.txt");
            var outside = Path.Combine(sibling, "out.txt");
            var traversal = Path.Combine(allowed, "..", "allowed-not", "out.txt");
            await File.WriteAllTextAsync(inside, "in");
            await File.WriteAllTextAsync(outside, "out");

            var smtp = new SmtpService(new SmtpConfig
            {
                Host = "127.0.0.1", Port = 1, SecurityMode = MailSecurityMode.None, TimeoutSeconds = 5,
                AttachmentBaseDirectory = allowed
            });

            foreach (var path in new[] { outside, traversal })
            {
                var error = await SendFailure(Message(attachments: [path]), smtp);
                Assert.IsType<ValidationError>(error);
                Assert.Equal(MailErrorCodes.InvalidAttachment, error.Code);
            }

            // Inside the directory: validation passes, the send fails only at the connection.
            var ok = await SendFailure(Message(attachments: [inside]), smtp);
            Assert.Equal(MailErrorCodes.SmtpConnectionFailed, ok.Code);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Missing_body_is_a_validation_error()
    {
        var error = await SendFailure(Message(text: null));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.InvalidBody, error.Code);
    }

    [Fact]
    public async Task Missing_attachment_file_is_not_found()
    {
        var path = Path.Combine(Path.GetTempPath(), "cl_mail_missing_" + Guid.NewGuid().ToString("N") + ".pdf");
        var error = await SendFailure(Message(attachments: [path]));
        Assert.IsType<NotFoundError>(error);
        Assert.Equal(MailErrorCodes.AttachmentNotFound, error.Code);
    }

    [Fact]
    public async Task Missing_smtp_host_is_a_config_validation_error()
    {
        var error = await SendFailure(Message(), Smtp(host: ""));
        Assert.IsType<ValidationError>(error);
        Assert.Equal(MailErrorCodes.SmtpConfigInvalid, error.Code);
    }

    [Fact]
    public async Task Unreachable_smtp_server_is_unavailable()
    {
        // Port 1 on loopback: nothing listens there, so the connect is refused.
        var error = await SendFailure(Message(), Smtp("127.0.0.1", 1));
        Assert.IsType<UnavailableError>(error);
        Assert.Equal(MailErrorCodes.SmtpConnectionFailed, error.Code);
    }

    [Fact]
    public async Task Cancelled_send_reports_cancelled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var result = await Smtp().SendAsync(Message(), cts.Token);
        Assert.Equal(MailErrorCodes.Cancelled, result.Error?.Code);
    }

    [Fact]
    public async Task Missing_template_is_not_found()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cl_mail_tpl_" + Guid.NewGuid().ToString("N"));
        try
        {
            var provider = new FileMailTemplateProvider(dir);
            var result = await provider.LoadTemplateAsync("nope");
            Assert.True(result.IsFailure);
            Assert.IsType<NotFoundError>(result.Error);
            Assert.Equal(MailErrorCodes.TemplateNotFound, result.Error!.Code);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Saved_template_round_trips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cl_mail_tpl_" + Guid.NewGuid().ToString("N"));
        try
        {
            var provider = new FileMailTemplateProvider(dir);
            var save = await provider.SaveTemplateAsync(MailTemplate.Create("welcome", "Hi {{name}}", textBody: "Hello"));
            Assert.True(save.IsSuccess, save.Error?.ToString());

            var list = await provider.ListTemplatesAsync();
            Assert.Equal(["welcome"], list.Value!);

            var load = await provider.LoadTemplateAsync("welcome");
            Assert.Equal("Hi {{name}}", load.ValueOrThrow().Subject);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    public static TheoryData<string> UnsafeTemplateIds()
    {
        var rooted = OperatingSystem.IsWindows() ? @"C:\Windows\win" : "/etc/passwd";
        return
        [
            "../outside", @"..\outside", "sub/inner", @"sub\inner", ".hidden", "..", "", " ", "a b",
            "a:b", rooted, new string('a', FileMailTemplateProvider.MaxTemplateIdLength + 1)
        ];
    }

    [Theory]
    [MemberData(nameof(UnsafeTemplateIds))]
    public async Task Unsafe_template_ids_are_rejected_for_load_and_save(string id)
    {
        var root = Path.Combine(Path.GetTempPath(), "cl_mail_tpl_" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "templates");
        try
        {
            var provider = new FileMailTemplateProvider(dir);
            // A JSON file just outside the template directory must stay unreachable.
            await File.WriteAllTextAsync(Path.Combine(root, "outside.json"), """{"Id":"outside","Subject":"secret"}""");

            var load = await provider.LoadTemplateAsync(id);
            Assert.True(load.IsFailure);
            Assert.IsType<ValidationError>(load.Error);
            Assert.Equal(MailErrorCodes.InvalidTemplateId, load.Error!.Code);

            var save = await provider.SaveTemplateAsync(MailTemplate.Create(id, "x", textBody: "y"));
            Assert.True(save.IsFailure);
            Assert.Equal(MailErrorCodes.InvalidTemplateId, save.Error!.Code);

            Assert.Equal("""{"Id":"outside","Subject":"secret"}""", await File.ReadAllTextAsync(Path.Combine(root, "outside.json")));
            Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("welcome")]
    [InlineData("order-confirmation_v2.en")]
    [InlineData("A1")]
    public void Safe_template_ids_are_accepted(string id) =>
        Assert.True(FileMailTemplateProvider.IsValidTemplateId(id));
}

// ── Null-tolerant message model ──────────────────────────────────────────────────

public sealed class MailMessageNullToleranceTests
{
    private static MailMessage Message() => new()
    {
        From = "sender@example.com",
        To = ["to@example.com"],
        Subject = "Hi",
        TextBody = "Body"
    };

    [Fact]
    public void Null_collections_set_through_init_become_empty()
    {
        var message = new MailMessage
        {
            From = "sender@example.com",
            To = ["to@example.com"],
            Subject = "Hi",
            TextBody = "Body",
            Cc = null!,
            Bcc = null!,
            ReplyTo = null!,
            Attachments = null!,
            Headers = null!
        };

        Assert.Empty(message.Cc);
        Assert.Empty(message.Bcc);
        Assert.Empty(message.ReplyTo);
        Assert.Empty(message.Attachments);
        Assert.Empty(message.Headers);
    }

    [Fact]
    public void Null_collections_set_through_with_become_empty()
    {
        var message = Message() with { Cc = null!, Bcc = null!, ReplyTo = null!, Attachments = null!, Headers = null! };

        Assert.Empty(message.Cc);
        Assert.Empty(message.Bcc);
        Assert.Empty(message.ReplyTo);
        Assert.Empty(message.Attachments);
        Assert.Empty(message.Headers);
    }

    [Fact]
    public async Task Send_validates_a_message_with_null_collections_instead_of_throwing()
    {
        var smtp = new SmtpService(new SmtpConfig { Host = "127.0.0.1", Port = 1, SecurityMode = MailSecurityMode.None, TimeoutSeconds = 5 });
        var message = Message() with { Cc = null!, Bcc = null!, ReplyTo = null!, Attachments = null!, Headers = null! };

        var result = await smtp.SendAsync(message, CancellationToken.None);

        // Validation passed; the send fails only at the connection.
        Assert.Equal(MailErrorCodes.SmtpConnectionFailed, result.Error?.Code);
    }

    [Fact]
    public async Task Null_To_is_a_validation_error_not_an_exception()
    {
        var smtp = new SmtpService(new SmtpConfig { Host = "127.0.0.1", Port = 1, SecurityMode = MailSecurityMode.None, TimeoutSeconds = 5 });
        var result = await smtp.SendAsync(Message() with { To = null! }, CancellationToken.None);

        Assert.IsType<ValidationError>(result.Error);
        Assert.Equal(MailErrorCodes.InvalidRecipient, result.Error!.Code);
    }
}

// ── Generic messages for unexpected errors ───────────────────────────────────────

public sealed class UnexpectedErrorMessageTests
{
    [Fact]
    public void Internal_error_from_an_exception_carries_a_fixed_message_and_only_the_type_name()
    {
        var error = MailErrors.Internal(MailErrorCodes.Unknown, "The message could not be sent", new IOException("C:\\secret\\path.txt is locked by PID 1234"));

        Assert.IsType<InternalError>(error);
        Assert.Equal(MailErrorCodes.Unknown, error.Code);
        Assert.Equal("The message could not be sent", error.Message);
        Assert.Equal(nameof(IOException), error.Details);
        Assert.DoesNotContain("secret", error.ToString());
    }

    [Fact]
    public async Task Unexpected_send_failure_does_not_echo_the_exception_text()
    {
        // A locked attachment file makes MimeKit throw while the message is built, after validation passed.
        // Exclusive locks only exist on Windows; elsewhere the file opens fine and the send fails at the connection.
        var path = Path.Combine(Path.GetTempPath(), "cl_mail_locked_" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        try
        {
            using var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var smtp = new SmtpService(new SmtpConfig { Host = "127.0.0.1", Port = 1, SecurityMode = MailSecurityMode.None, TimeoutSeconds = 5 });
            var message = new MailMessage { From = "s@example.com", To = ["t@example.com"], Subject = "s", TextBody = "b", Attachments = [path] };

            var result = await smtp.SendAsync(message, CancellationToken.None);

            Assert.True(result.IsFailure);
            if (!OperatingSystem.IsWindows()) return;
            Assert.Equal(MailErrorCodes.Unknown, result.Error!.Code);
            Assert.DoesNotContain(path, result.Error.Message);
            Assert.DoesNotContain("process", result.Error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(nameof(IOException), result.Error.Details);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

// ── IMAP attachments: bounded decoding ────────────────────────────────────────────

public sealed class ImapAttachmentTests
{
    private static MimeKit.MimePart Attachment(byte[] bytes, string name = "file.bin")
    {
        var builder = new MimeKit.BodyBuilder { TextBody = "see attachment" };
        builder.Attachments.Add(name, bytes, MimeKit.ContentType.Parse("application/octet-stream"));
        var message = new MimeKit.MimeMessage { Body = builder.ToMessageBody() };
        return Assert.IsAssignableFrom<MimeKit.MimePart>(Assert.Single(message.Attachments));
    }

    [Fact]
    public async Task Attachment_within_the_limit_is_decoded_in_full()
    {
        var bytes = Enumerable.Range(0, 10_000).Select(i => (byte)(i * 7)).ToArray();
        var part = Attachment(bytes, "data.bin");

        var received = await ImapService.ReadAttachmentAsync(part, maxBytes: 10_000, CancellationToken.None);

        Assert.False(received.TooLarge);
        Assert.Equal("data.bin", received.FileName);
        Assert.Equal("application/octet-stream", received.ContentType);
        Assert.Equal(10_000, received.Size);
        Assert.Equal(bytes, received.Content);
    }

    [Fact]
    public async Task Oversized_attachment_reports_its_size_and_flag_without_content()
    {
        var bytes = new byte[100_000];
        Random.Shared.NextBytes(bytes);
        var part = Attachment(bytes, "big.bin");

        var received = await ImapService.ReadAttachmentAsync(part, maxBytes: 4096, CancellationToken.None);

        Assert.True(received.TooLarge);
        Assert.Null(received.Content);
        Assert.Equal(100_000, received.Size);
        Assert.Equal("big.bin", received.FileName);
    }

    [Fact]
    public async Task Default_limit_is_25_mebibytes_and_configurable()
    {
        Assert.Equal(25L * 1024 * 1024, ImapConfig.DefaultMaxAttachmentBytes);
        Assert.Equal(ImapConfig.DefaultMaxAttachmentBytes, new ImapConfig().MaxAttachmentBytes);

        var config = new MailConfig { Imap = new ImapConfig { MaxAttachmentBytes = 0 } };
        Assert.False(config.Validate().IsValid);
        config.Imap.MaxAttachmentBytes = 1;
        Assert.True(config.Validate().IsValid);

        var received = await ImapService.ReadAttachmentAsync(Attachment([1, 2]), maxBytes: 2, CancellationToken.None);
        Assert.False(received.TooLarge);
        received = await ImapService.ReadAttachmentAsync(Attachment([1, 2, 3]), maxBytes: 2, CancellationToken.None);
        Assert.True(received.TooLarge);
        Assert.Equal(3, received.Size);
    }
}

// ── IMAP (offline: refused before or at the connection) ──────────────────────────

public sealed class ImapServiceTests
{
    private static ImapConfig Config(MailSecurityMode mode = MailSecurityMode.None, bool idle = false) =>
        new() { Host = "127.0.0.1", Port = 1, SecurityMode = mode, TimeoutSeconds = 5, EnableIdle = idle };

    [Fact]
    public async Task Idle_is_refused_while_EnableIdle_is_off()
    {
        using var imap = new ImapService(Config());
        var result = await imap.StartIdleAsync("INBOX");

        Assert.IsType<ValidationError>(result.Error);
        Assert.Equal(MailErrorCodes.ImapConfigInvalid, result.Error!.Code);
    }

    [Fact]
    public async Task Unknown_security_mode_fails_closed()
    {
        using var imap = new ImapService(Config((MailSecurityMode)42));
        var result = await imap.ConnectAsync();

        Assert.IsType<ValidationError>(result.Error);
        Assert.Equal(MailErrorCodes.ImapConfigInvalid, result.Error!.Code);
    }

    [Fact]
    public async Task Unreachable_server_is_unavailable_for_every_call()
    {
        using var imap = new ImapService(Config(idle: true));

        var connect = await imap.ConnectAsync();
        var fetch = await imap.FetchMessagesAsync("INBOX", 0, 10);
        var idle = await imap.StartIdleAsync("INBOX");

        Assert.Equal(MailErrorCodes.ImapConnectionFailed, connect.Error!.Code);
        Assert.IsType<UnavailableError>(fetch.Error);
        Assert.Equal(MailErrorCodes.ImapConnectionFailed, fetch.Error!.Code);
        Assert.Equal(MailErrorCodes.ImapConnectionFailed, idle.Error!.Code);
    }

    [Fact]
    public async Task Concurrent_calls_are_serialized_and_all_complete()
    {
        using var imap = new ImapService(Config());
        var calls = Enumerable.Range(0, 3).Select(_ => imap.ListFoldersAsync()).ToArray();
        var results = await Task.WhenAll(calls);

        Assert.All(results, r => Assert.Equal(MailErrorCodes.ImapConnectionFailed, r.Error!.Code));
    }

    [Fact]
    public async Task Cancelled_call_reports_cancelled()
    {
        using var imap = new ImapService(Config());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await imap.ListFoldersAsync(cts.Token);
        Assert.Equal(MailErrorCodes.Cancelled, result.Error!.Code);
    }
}

// ── Gated live SMTP test ─────────────────────────────────────────────────────────
// Boots the real CodeLogic runtime (process-wide singleton), so it lives in its own
// class behind the shared "codelogic" collection. It SKIPS unless the full set of
// CL_MAIL_TEST_SMTP_* environment variables is provided.

public sealed class MailRuntimeFixture : IAsyncLifetime
{
    public string TempDir { get; } =
        Path.Combine(Path.GetTempPath(), "cl_mail_test_" + Guid.NewGuid().ToString("N"));

    public MailLibrary? Library { get; private set; }

    public bool Booted { get; private set; }

    public async Task InitializeAsync()
    {
        // Only boot the runtime when the live SMTP test is actually configured to run.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_HOST")))
            return;

        Directory.CreateDirectory(TempDir);

        var init = await CodeLogic.CodeLogic.InitializeAsync(o =>
        {
            o.FrameworkRootPath = TempDir;
            o.AppVersion = "1.0.0";
            o.HandleShutdownSignals = false;
        });
        if (!init.Success)
            throw new InvalidOperationException($"CodeLogic init failed: {init.Message}");

        var host = Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_HOST")!;
        var port = Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_PORT") ?? "587";
        var user = Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_USER") ?? "";
        var pass = Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_PASS") ?? "";
        var security = Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_SECURITY") ?? "StartTls";

        var cfgDir = Path.Combine(TempDir, "Libraries", "CL.Mail");
        Directory.CreateDirectory(cfgDir);
        File.WriteAllText(Path.Combine(cfgDir, "config.mail.json"), $$"""
        {
          "enabled": true,
          "smtp": {
            "host": "{{host}}",
            "port": {{port}},
            "username": "{{user}}",
            "password": "{{pass}}",
            "securityMode": "{{security}}",
            "timeoutSeconds": 30
          }
        }
        """);

        await Libraries.LoadAsync<MailLibrary>();
        await CodeLogic.CodeLogic.ConfigureAsync();
        await CodeLogic.CodeLogic.StartAsync();

        Library = Libraries.Get<MailLibrary>()
            ?? throw new InvalidOperationException("MailLibrary not available after start.");
        Booted = true;
    }

    public async Task DisposeAsync()
    {
        if (Booted)
        {
            try { await CodeLogic.CodeLogic.StopAsync(); } catch { /* best effort */ }
        }
        try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true); }
        catch { /* ignore lingering files on Windows */ }
    }
}

[CollectionDefinition("codelogic")]
public sealed class CodeLogicCollection : ICollectionFixture<MailRuntimeFixture> { }

/// <summary>
/// A <see cref="FactAttribute"/> that statically skips the test unless the named
/// environment variable is set. xUnit 2.9.3 has no runtime <c>Assert.Skip</c>, so the
/// skip decision is made here (at discovery time) and reported as a proper "Skipped".
/// </summary>
internal sealed class FactRequiresEnvAttribute : FactAttribute
{
    public FactRequiresEnvAttribute(string envVar, string reason)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(envVar)))
            Skip = reason;
    }
}

[Collection("codelogic")]
public sealed class LiveSmtpTests
{
    private readonly MailRuntimeFixture _fx;

    public LiveSmtpTests(MailRuntimeFixture fx) => _fx = fx;

    [FactRequiresEnv("CL_MAIL_TEST_SMTP_HOST", "set CL_MAIL_TEST_SMTP_* to run live SMTP test")]
    public async Task Send_real_email_via_smtp()
    {
        var from = Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_FROM")
                   ?? throw new InvalidOperationException("CL_MAIL_TEST_SMTP_FROM is required");
        var to = Environment.GetEnvironmentVariable("CL_MAIL_TEST_SMTP_TO")
                 ?? throw new InvalidOperationException("CL_MAIL_TEST_SMTP_TO is required");

        var lib = _fx.Library ?? throw new InvalidOperationException("Runtime not booted.");

        var message = lib.CreateMessage()
            .From(from)
            .To(to)
            .Subject("CL.Mail integration test")
            .TextBody("Sent by the CL.Mail.Tests live SMTP test.")
            .Build();

        var result = await lib.Smtp.SendAsync(message, CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.ToString());
        Assert.False(string.IsNullOrEmpty(result.Value!.MessageId));
    }
}
