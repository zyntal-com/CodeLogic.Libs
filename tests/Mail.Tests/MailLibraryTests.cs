using CL.Mail;
using CL.Mail.Models;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Events;
using CodeLogic.Core.Localization;
using CodeLogic.Core.Logging;
using CodeLogic.Framework.Libraries;
using Xunit;

namespace Mail.Tests;

/// <summary>A started <see cref="MailLibrary"/> with a temporary configuration directory.</summary>
internal sealed class LibraryHost : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cl-mail-tests", Guid.NewGuid().ToString("N"));
    public MailLibrary Library { get; } = new();
    public LibraryContext Context { get; }

    private LibraryHost()
    {
        Directory.CreateDirectory(_root);
        Context = new LibraryContext
        {
            LibraryId = "CL.Mail",
            LibraryDirectory = _root,
            ConfigDirectory = Path.Combine(_root, "config"),
            LocalizationDirectory = Path.Combine(_root, "localization"),
            LogsDirectory = Path.Combine(_root, "logs"),
            DataDirectory = Path.Combine(_root, "data"),
            Logger = NullLogger.Instance,
            Configuration = new ConfigurationManager(Path.Combine(_root, "config")),
            Localization = new LocalizationManager(Path.Combine(_root, "localization")),
            Events = new EventBus()
        };
    }

    public static async Task<LibraryHost> StartAsync(Action<MailConfig> configure)
    {
        var host = new LibraryHost();
        await host.Library.OnConfigureAsync(host.Context);
        await host.Context.Configuration.LoadAllAsync();
        configure(host.Context.Configuration.Get<MailConfig>());
        await host.Library.OnInitializeAsync(host.Context);
        return host;
    }

    public Task ChangeAsync(MailConfig config) => Library.OnConfigChangedAsync(Context,
        new ConfigChangedEventArgs { SectionName = "mail", Kind = ConfigChangeKind.Updated, NewValue = config },
        CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await Library.OnStopAsync();
        Library.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}

/// <summary>Named accounts and POP3 through the library's lifecycle and live config changes.</summary>
public sealed class MailLibraryTests
{
    private static MailAccountConfig Support(string host = "smtp.support.test") => new()
    {
        Smtp = new SmtpConfig { Host = host },
        Imap = new ImapConfig { Host = "imap.support.test" },
        DefaultFromEmail = "support@example.com"
    };

    private static MailConfig Config(Action<MailConfig>? change = null)
    {
        var config = new MailConfig { Pop3 = new Pop3Config { Host = "pop.test" } };
        config.Accounts["support"] = Support();
        config.Accounts["billing"] = new MailAccountConfig { Pop3 = new Pop3Config { Host = "pop.billing.test" } };
        change?.Invoke(config);
        return config;
    }

    [Fact]
    public async Task Accounts_are_found_by_name_and_say_what_they_lack()
    {
        await using var host = await LibraryHost.StartAsync(c =>
        {
            var wanted = Config();
            (c.Pop3, c.Accounts) = (wanted.Pop3, wanted.Accounts);
        });
        var mail = host.Library;

        Assert.True(mail.HasPop3);
        Assert.Equal(["billing", "support"], mail.AccountNames.Order());
        Assert.Same(mail.Smtp, mail.GetSmtp(null));
        Assert.NotSame(mail.Smtp, mail.GetSmtp("SUPPORT"));
        Assert.NotNull(mail.GetImap("support"));
        Assert.NotNull(mail.GetPop3("billing"));
        Assert.Equal("support@example.com", mail.CreateMessage("support").To("x@example.com").Subject("s").TextBody("t").Build().From);
        Assert.Throws<InvalidOperationException>(() => mail.GetSmtp("billing"));
        Assert.Throws<InvalidOperationException>(() => mail.GetPop3("support"));
        Assert.Throws<InvalidOperationException>(() => mail.GetImap("nobody"));
    }

    [Fact]
    public async Task A_config_change_rebuilds_only_what_changed()
    {
        await using var host = await LibraryHost.StartAsync(_ => { });
        var mail = host.Library;
        Assert.False(mail.HasPop3);
        Assert.Empty(mail.AccountNames);

        await host.ChangeAsync(Config());
        var (support, billing) = (mail.GetSmtp("support"), mail.GetPop3("billing"));

        await host.ChangeAsync(Config(c => c.Accounts["support"] = Support("smtp2.support.test")));
        Assert.NotSame(support, mail.GetSmtp("support"));
        Assert.Same(billing, mail.GetPop3("billing"));

        await host.ChangeAsync(Config(c => { c.Pop3 = null; c.Accounts.Remove("billing"); }));
        Assert.False(mail.HasPop3);
        Assert.Equal(["support"], mail.AccountNames);

        await host.ChangeAsync(Config(c => c.Accounts["broken"] = new MailAccountConfig()));
        Assert.Equal(["support"], mail.AccountNames);
    }
}
