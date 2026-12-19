using CL.Mail.Models;
using CL.Mail.Services;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace CL.Mail;

/// <summary>
/// <b>CL.Mail</b> — CodeLogic library providing SMTP/IMAP e-mail functionality
/// with a built-in variable-substitution template engine.
/// <para>
/// Lifecycle:
/// <list type="number">
///   <item><description><b>Configure</b> — registers <see cref="MailConfig"/> (→ config.mail.json).</description></item>
///   <item><description><b>Initialize</b> — loads config, creates <see cref="SmtpService"/>,
///     optional <see cref="ImapService"/>, and the template system (provider + engine).</description></item>
///   <item><description><b>Start</b> — no-op (connections are opened on demand).</description></item>
///   <item><description><b>Stop</b> — disconnects IMAP if connected and disposes services.</description></item>
/// </list>
/// Config changes made while running (admin UI, reload, file watcher) are applied live —
/// see <see cref="OnConfigChangedAsync"/>.
/// </para>
/// </summary>
public sealed partial class MailLibrary : ILibrary, IConfigReloadable
{
    /// <inheritdoc/>
    public LibraryManifest Manifest { get; } = new()
    {
        Id = "CL.Mail",
        Name = "Mail Library",
        Version = CL.Internal.InternalLibraryVersion.Current,
        Description = "SMTP/IMAP e-mail with variable-substitution template engine",
        Author = "Zyntal.com",
        Tags = ["email", "smtp", "imap", "templates"]
    };

    private LibraryContext? _context;
    private SmtpService? _smtp;
    private ImapService? _imap;
    private IMailTemplateProvider? _templateProvider;
    private IMailTemplateEngine? _templateEngine;
    private MailConfig? _config;

    // ── Phase 1: Configure ────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnConfigureAsync(LibraryContext context)
    {
        _context = context;
        context.Logger.Info($"Configuring {Manifest.Name} v{Manifest.Version}");
        context.Configuration.Register<MailConfig>("mail");
        return Task.CompletedTask;
    }

    // ── Phase 2: Initialize ───────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnInitializeAsync(LibraryContext context)
    {
        _context = context;
        context.Logger.Info($"Initializing {Manifest.Name}");

        var config = context.Configuration.Get<MailConfig>();

        if (!config.Enabled)
        {
            context.Logger.Warning($"{Manifest.Name} is disabled in configuration — skipping initialization.");
            return Task.CompletedTask;
        }

        // Validate before building services
        var validation = config.Validate();
        if (!validation.IsValid)
        {
            var errors = string.Join("; ", validation.Errors);
            throw new InvalidOperationException($"{Manifest.Name} configuration is invalid: {errors}");
        }

        BuildServices(context, config);

        context.Logger.Info($"{Manifest.Name} initialized");
        return Task.CompletedTask;
    }

    private void BuildServices(LibraryContext context, MailConfig config)
    {
        _config = config;

        // SMTP (always required when enabled)
        BuildSmtp(context, config);

        // Template system
        BuildTemplates(context, config);

        // IMAP and POP3 (optional)
        _imap = BuildImap(context, config);
        _pop3 = BuildPop3(context, config);

        _accounts = (config.Accounts ?? []).ToDictionary(a => a.Key, a => BuildAccount(context, a.Value), StringComparer.OrdinalIgnoreCase);
    }

    private static Pop3Service? BuildPop3(LibraryContext context, MailConfig config)
    {
        if (config.Pop3 is null) return null;
        context.Logger.Info($"POP3: {config.Pop3.Host}:{config.Pop3.Port} ({config.Pop3.SecurityMode})");
        return new Pop3Service(config.Pop3, context.Logger);
    }

    private void BuildSmtp(LibraryContext context, MailConfig config)
    {
        _smtp = new SmtpService(config.Smtp, context.Logger);
        context.Logger.Info($"SMTP: {config.Smtp.Host}:{config.Smtp.Port} ({config.Smtp.SecurityMode})");
    }

    private void BuildTemplates(LibraryContext context, MailConfig config)
    {
        var templateDir = string.IsNullOrWhiteSpace(config.TemplateDirectory)
            ? Path.Combine(context.DataDirectory, "templates")
            : Path.IsPathRooted(config.TemplateDirectory)
                ? config.TemplateDirectory
                : Path.Combine(context.DataDirectory, config.TemplateDirectory);

        var provider = new FileMailTemplateProvider(templateDir, context.Logger);
        _templateEngine = new SimpleTemplateEngine(provider, context.Logger);
        _templateProvider = provider;
        context.Logger.Info($"Template directory: {templateDir}");
    }

    private static ImapService? BuildImap(LibraryContext context, MailConfig config)
    {
        if (config.Imap is null) return null;
        context.Logger.Info($"IMAP: {config.Imap.Host}:{config.Imap.Port} ({config.Imap.SecurityMode})");
        return new ImapService(config.Imap, context.Logger) { AttachmentBaseDirectory = config.Smtp.AttachmentBaseDirectory };
    }

    // ── Live config changes ──────────────────────────────────────────────────

    /// <summary>
    /// Applies a config change without a restart, rebuilding only what changed: SMTP settings swap
    /// the <see cref="Smtp"/> service (every send opens its own connection, so sends in flight finish
    /// on the old settings); a changed template directory swaps the template provider and engine;
    /// changed IMAP settings replace <see cref="Imap"/> and disconnect the old service — re-read
    /// <see cref="Imap"/> and call <see cref="ImapService.StartIdleAsync"/> again if you were idling.
    /// <see cref="MailConfig.Enabled"/> can be switched either way. A configuration that fails
    /// <see cref="MailConfig.Validate"/> is logged and ignored: the services keep the last valid one.
    /// </summary>
    public async Task OnConfigChangedAsync(LibraryContext context, ConfigChangedEventArgs change, CancellationToken cancellationToken)
    {
        if (change.NewValue is not MailConfig current) return;

        var validation = current.Validate();
        if (!validation.IsValid)
        {
            context.Logger.Error($"{Manifest.Name}: ignored invalid configuration, keeping the current one: {string.Join("; ", validation.Errors)}");
            return;
        }

        // Compare with what is actually running, not with the previous (possibly ignored) value.
        var previous = _config ?? change.GetOld<MailConfig>();

        if (!current.Enabled)
        {
            if (_smtp is null) return;
            await TearDownAsync().ConfigureAwait(false);
            context.Logger.Info($"{Manifest.Name} disabled by a config change");
            return;
        }

        if (_smtp is null)
        {
            BuildServices(context, current);
            context.Logger.Info($"{Manifest.Name} enabled by a config change");
            return;
        }

        _config = current;

        // Old SMTP services are not disposed: a send already running on one finishes normally.
        if (!ConfigDiff.ValueEquals(previous?.Smtp, current.Smtp))
            BuildSmtp(context, current);

        if (!string.Equals(previous?.TemplateDirectory, current.TemplateDirectory, StringComparison.Ordinal))
            BuildTemplates(context, current);

        if (!ConfigDiff.ValueEquals(previous?.Pop3, current.Pop3))
        {
            _pop3?.Dispose();
            _pop3 = BuildPop3(context, current);
        }

        await ApplyAccountsAsync(context, current.Accounts, cancellationToken).ConfigureAwait(false);

        if (_imap is not null) _imap.AttachmentBaseDirectory = current.Smtp.AttachmentBaseDirectory;

        if (!ConfigDiff.ValueEquals(previous?.Imap, current.Imap))
        {
            var old = _imap;
            _imap = BuildImap(context, current);
            if (old is not null)
            {
                await old.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                old.Dispose();
                context.Logger.Warning(
                    "IMAP settings changed: the previous IMAP connection was closed. " +
                    "Re-read MailLibrary.Imap and restart IDLE if it was running.");
            }
        }
    }

    private async Task TearDownAsync()
    {
        if (_imap is not null)
        {
            await _imap.DisconnectAsync().ConfigureAwait(false);
            _imap.Dispose();
            _imap = null;
        }

        _smtp?.Dispose();
        _smtp = null;
        foreach (var account in _accounts.Values)
            if (account.Imap is not null) await account.Imap.DisconnectAsync().ConfigureAwait(false);
        DisposeAccounts();
        _templateProvider = null;
        _templateEngine = null;
        _config = null;
    }

    // ── Phase 3: Start ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task OnStartAsync(LibraryContext context)
    {
        _context = context;
        context.Logger.Info($"{Manifest.Name} started");
        return Task.CompletedTask;
    }

    // ── Phase 4: Stop ─────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task OnStopAsync()
    {
        _context?.Logger.Info($"Stopping {Manifest.Name}");

        await TearDownAsync().ConfigureAwait(false);

        _context?.Logger.Info($"{Manifest.Name} stopped");
    }

    // ── Health check ──────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task<HealthStatus> HealthCheckAsync()
    {
        var config = _context?.Configuration.Get<MailConfig>();

        if (config is null || !config.Enabled)
            return Task.FromResult(HealthStatus.Healthy("Mail library is disabled"));

        if (_smtp is null || _templateProvider is null)
            return Task.FromResult(HealthStatus.Unhealthy("Mail library not initialized"));

        var imapInfo = config.Imap is not null ? $", IMAP: {config.Imap.Host}:{config.Imap.Port}" : "";
        var pop3Info = config.Pop3 is not null ? $", POP3: {config.Pop3.Host}:{config.Pop3.Port}" : "";
        var accountInfo = _accounts.Count > 0 ? $", {_accounts.Count} further account(s)" : "";
        var msg = $"SMTP: {config.Smtp.Host}:{config.Smtp.Port}{imapInfo}{pop3Info}{accountInfo}";

        return Task.FromResult(
            string.IsNullOrWhiteSpace(config.Smtp.Host)
                ? HealthStatus.Degraded("SMTP host not configured")
                : HealthStatus.Healthy(msg));
    }

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns the <see cref="SmtpService"/> for sending e-mail.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the library is not initialized or disabled.</exception>
    public SmtpService Smtp =>
        _smtp ?? throw new InvalidOperationException($"{Manifest.Name} has not been initialized or is disabled.");

    /// <summary>
    /// Returns the <see cref="ImapService"/> for reading e-mail.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when IMAP is not configured or the library is not initialized.
    /// </exception>
    public ImapService Imap =>
        _imap ?? throw new InvalidOperationException(
            "IMAP is not configured. Set the Imap section in config.mail.json.");

    /// <summary>Returns true when IMAP is configured and available.</summary>
    public bool HasImap => _imap is not null;

    /// <summary>Returns the template provider for loading / saving templates.</summary>
    public IMailTemplateProvider TemplateProvider =>
        _templateProvider ?? throw new InvalidOperationException($"{Manifest.Name} has not been initialized.");

    /// <summary>Returns the template engine for rendering templates.</summary>
    public IMailTemplateEngine TemplateEngine =>
        _templateEngine ?? throw new InvalidOperationException($"{Manifest.Name} has not been initialized.");

    /// <summary>
    /// Creates a new fluent <see cref="MailBuilder"/> for composing messages. Its sender defaults to
    /// <see cref="MailConfig.DefaultFromEmail"/> / <see cref="MailConfig.DefaultFromName"/> when <c>From()</c> is not called.
    /// </summary>
    public MailBuilder CreateMessage() => new(_config?.DefaultFromEmail, _config?.DefaultFromName);

    /// <summary>
    /// Convenience method: renders a template by ID and sends the result via SMTP.
    /// </summary>
    /// <param name="templateId">Template identifier.</param>
    /// <param name="variables">Template variable values.</param>
    /// <param name="configure">Callback to configure the mail (From, To, etc.) on the builder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// A <see cref="MailSendReceipt"/> on success; otherwise the first <see cref="Error"/> met while
    /// loading (<see cref="MailErrorCodes.TemplateNotFound"/>), rendering or sending the message.
    /// </returns>
    public async Task<Result<MailSendReceipt>> SendTemplatedAsync(
        string templateId,
        Dictionary<string, object?> variables,
        Action<MailBuilder> configure,
        CancellationToken cancellationToken = default)
    {
        var loadResult = await TemplateProvider.LoadTemplateAsync(templateId, cancellationToken).ConfigureAwait(false);
        if (loadResult.IsFailure)
            return loadResult.Error!;

        var renderResult = await TemplateEngine.RenderAsync(loadResult.Value!, variables, cancellationToken).ConfigureAwait(false);
        if (renderResult.IsFailure)
            return renderResult.Error!;

        var rendered = renderResult.Value!;
        var builder = CreateMessage().Subject(rendered.Subject);
        if (rendered.TextBody is not null) builder.TextBody(rendered.TextBody);
        if (rendered.HtmlBody is not null) builder.HtmlBody(rendered.HtmlBody);

        configure(builder);

        var message = builder.Build();
        return await Smtp.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    // ── IDisposable ───────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public void Dispose()
    {
        _imap?.Dispose();
        _imap = null;
        _smtp?.Dispose();
        _smtp = null;
        DisposeAccounts();
        _templateProvider = null;
        _templateEngine = null;
    }
}
