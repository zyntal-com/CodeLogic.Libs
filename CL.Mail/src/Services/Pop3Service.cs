using System.Net.Sockets;
using CL.Mail.Models;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;
using MailKit;
using MailKit.Net.Pop3;
using MailKit.Security;

namespace CL.Mail.Services;

/// <summary>
/// Reads mail over POP3, for servers without IMAP. Each call is its own session: that is when the server shows new mail
/// and applies deletions. Reading does not delete. Safe to use from several threads, though most servers allow only one
/// session per mailbox at a time.
/// </summary>
public sealed class Pop3Service : IDisposable
{
    private readonly Pop3Config _config;
    private readonly ILogger? _logger;
    private readonly IMailTokenProvider? _ownedTokenProvider;
    private bool _disposed;

    /// <summary>Creates the service.</summary>
    /// <param name="config">POP3 server settings.</param>
    /// <param name="logger">Optional logger.</param>
    public Pop3Service(Pop3Config config, ILogger? logger = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger;
        _ownedTokenProvider = TokenProvider = MailConnection.CreateTokenProvider(config.Authentication, config.OAuth2);
    }

    /// <summary>Supplies access tokens when <see cref="Pop3Config.Authentication"/> is OAuth2.</summary>
    public IMailTokenProvider? TokenProvider { get; set; }

    /// <summary>Lists the messages in the mailbox with their unique IDs and sizes.</summary>
    public Task<Result<IReadOnlyList<Pop3MessageInfo>>> ListMessagesAsync(CancellationToken cancellationToken = default) =>
        SessionAsync<IReadOnlyList<Pop3MessageInfo>>("Error listing POP3 messages", async client =>
        {
            var ids = await client.GetMessageUidsAsync(cancellationToken).ConfigureAwait(false);
            var sizes = await client.GetMessageSizesAsync(cancellationToken).ConfigureAwait(false);
            return ids.Select((id, index) => new Pop3MessageInfo(id, sizes[index])).ToList();
        }, cancellationToken);

    /// <summary>
    /// Reads and parses one message. A message over <see cref="Pop3Config.MaxMessageBytes"/> fails with
    /// <see cref="MailErrorCodes.MessageTooLarge"/>.
    /// </summary>
    public async Task<Result<Pop3Message>> GetMessageAsync(string uniqueId, CancellationToken cancellationToken = default)
    {
        using var raw = new MemoryStream();
        var downloaded = await DownloadMessageAsync(uniqueId, raw, null, cancellationToken).ConfigureAwait(false);
        if (downloaded.IsFailure) return downloaded.Error!;
        raw.Position = 0;
        var limits = new MailReadLimits
        {
            MaxMessageBytes = _config.MaxMessageBytes,
            MaxBodyBytes = Math.Min(_config.MaxMessageBytes, 16_777_216),
            MaxAttachmentBytes = _config.MaxMessageBytes
        };
        var parsed = await MailParser.ParseAsync(raw, limits, cancellationToken).ConfigureAwait(false);
        if (parsed.IsFailure) return parsed.Error!;
        return new Pop3Message(uniqueId, parsed.Value!);
    }

    /// <summary>Writes the raw message (<c>.eml</c>) to <paramref name="destination"/> and returns the bytes written.</summary>
    /// <param name="uniqueId">The UIDL identifier.</param>
    /// <param name="destination">Stream the bytes are written to.</param>
    /// <param name="maxBytes">Largest message to download; <c>null</c> uses <see cref="Pop3Config.MaxMessageBytes"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<Result<long>> DownloadMessageAsync(string uniqueId, Stream destination, long? maxBytes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uniqueId);
        ArgumentNullException.ThrowIfNull(destination);
        var limit = Math.Clamp(maxBytes ?? _config.MaxMessageBytes, 1, 134_217_728);
        return SessionAsync<long>("Error downloading a POP3 message", async client =>
        {
            var index = await IndexOfAsync(client, uniqueId, cancellationToken).ConfigureAwait(false);
            if (index < 0) return MailErrors.NotFound(MailErrorCodes.MessageNotFound, $"Message '{uniqueId}' not found");

            var tooLarge = MailErrors.Validation(MailErrorCodes.MessageTooLarge, $"Message '{uniqueId}' is larger than {limit} bytes");
            if (await client.GetMessageSizeAsync(index, cancellationToken).ConfigureAwait(false) > limit) return tooLarge;
            try
            {
                var content = await client.GetStreamAsync(index, false, cancellationToken, new ImapTransferLimit(limit)).ConfigureAwait(false);
                await using var lifetime = content.ConfigureAwait(false);
                using var bounded = new ImapBoundedReadStream(content, (int)limit);
                using var copy = new MemoryStream();
                await bounded.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                await destination.WriteAsync(copy.GetBuffer().AsMemory(0, (int)copy.Length), cancellationToken).ConfigureAwait(false);
                return copy.Length;
            }
            catch (ImapBudgetException) { return tooLarge; }
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes messages. The server applies the deletions when the session ends; if the call fails, assume nothing was
    /// deleted. Unknown IDs are ignored.
    /// </summary>
    /// <returns>The number of messages deleted.</returns>
    public Task<Result<int>> DeleteMessagesAsync(IEnumerable<string> uniqueIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uniqueIds);
        var wanted = uniqueIds.ToHashSet(StringComparer.Ordinal);
        return SessionAsync<int>("Error deleting POP3 messages", commits: true, work: async client =>
        {
            var ids = await client.GetMessageUidsAsync(cancellationToken).ConfigureAwait(false);
            var indexes = Enumerable.Range(0, ids.Count).Where(i => wanted.Contains(ids[i])).ToList();
            if (indexes.Count > 0) await client.DeleteMessagesAsync(indexes, cancellationToken).ConfigureAwait(false);
            return indexes.Count;
        }, cancellationToken: cancellationToken);
    }

    private static async Task<int> IndexOfAsync(Pop3Client client, string uniqueId, CancellationToken cancellationToken)
    {
        var ids = await client.GetMessageUidsAsync(cancellationToken).ConfigureAwait(false);
        return ids.IndexOf(uniqueId);
    }

    private async Task<Result<T>> SessionAsync<T>(string what, Func<Pop3Client, Task<Result<T>>> work,
        CancellationToken cancellationToken, bool commits = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            var quit = new QuitReply();
            using var client = new Pop3Client(quit) { Timeout = _config.TimeoutSeconds * 1000 };
            MailConnection.ApplyTls(client, _config.Tls);
            var security = _config.SecurityMode switch
            {
                MailSecurityMode.None => SecureSocketOptions.None,
                MailSecurityMode.StartTls => SecureSocketOptions.StartTls,
                MailSecurityMode.SslTls => SecureSocketOptions.SslOnConnect,
                _ => throw new Pop3ConfigException($"Pop3.SecurityMode '{_config.SecurityMode}' is not a known security mode")
            };
            await client.ConnectAsync(_config.Host, _config.Port, security, cancellationToken).ConfigureAwait(false);
            await MailConnection.AuthenticateAsync(client, _config.Authentication, _config.Username, _config.Password,
                TokenProvider, cancellationToken).ConfigureAwait(false);

            var result = await work(client).ConfigureAwait(false);
            // QUIT commits deletions. A failed operation leaves without it, so the server discards them.
            await client.DisconnectAsync(result.IsSuccess, cancellationToken).ConfigureAwait(false);
            if (commits && result.IsSuccess && !quit.Accepted)
            {
                _logger?.Warning($"{what}: the server did not confirm the deletions");
                return quit.Text.Length > 0
                    ? MailErrors.Validation(MailErrorCodes.Pop3Rejected, $"The server did not delete the messages: {quit.Text}")
                    : MailErrors.Unavailable(MailErrorCodes.Pop3ConnectionFailed, "The connection was lost before the server confirmed the deletions");
            }
            return result;
        }
        catch (Exception ex)
        {
            return Fail(ex, what);
        }
    }

    /// <summary>Keeps what the server answered to QUIT. Nothing sent earlier, credentials included, is recorded.</summary>
    private sealed class QuitReply : IProtocolLogger
    {
        private readonly System.Text.StringBuilder _reply = new();
        private bool _quitting;

        public IAuthenticationSecretDetector? AuthenticationSecretDetector { get; set; }
        public bool Accepted => Text.StartsWith("+OK", StringComparison.Ordinal);
        public string Text => _reply.ToString().Trim();

        public void LogConnect(Uri uri) { }

        public void LogClient(byte[] buffer, int offset, int count)
        {
            if (buffer.AsSpan(offset, count).StartsWith("QUIT"u8)) _quitting = true;
        }

        public void LogServer(byte[] buffer, int offset, int count)
        {
            if (_quitting && _reply.Length < 500)
                _reply.Append(System.Text.Encoding.ASCII.GetString(buffer, offset, Math.Min(count, 500)));
        }

        public void Dispose() { }
    }

    private Error Fail(Exception exception, string what)
    {
        switch (exception)
        {
            case OperationCanceledException:
                _logger?.Warning($"{what}: cancelled");
                return MailErrors.Cancelled();
            case Pop3ConfigException:
                _logger?.Error($"{what}: {exception.Message}");
                return MailErrors.Validation(MailErrorCodes.Pop3ConfigInvalid, exception.Message);
            case MailTokenException token:
                _logger?.Error($"{what}: {token.Message}", token.InnerException ?? token);
                return MailConnection.TokenError(token);
            case AuthenticationException:
                _logger?.Error($"{what}: authentication failed", exception);
                return MailErrors.Unauthorized(MailErrorCodes.Pop3AuthenticationFailed, "Authentication failed");
            case TimeoutException:
                _logger?.Error($"{what}: timed out", exception);
                return MailErrors.Timeout(MailErrorCodes.Pop3Timeout, "POP3 operation timed out");
            case Pop3CommandException command:
                _logger?.Warning($"{what}: server answered {command.StatusText}");
                return MailErrors.Validation(MailErrorCodes.Pop3Rejected, command.Message);
            case SocketException or IOException or Pop3ProtocolException or ServiceNotConnectedException or SslHandshakeException:
                _logger?.Error($"{what}: POP3 server {_config.Host}:{_config.Port} unreachable or connection lost", exception);
                return MailErrors.Unavailable(MailErrorCodes.Pop3ConnectionFailed,
                    $"Could not connect to POP3 server {_config.Host}:{_config.Port}, or the connection was lost", exception);
            default:
                _logger?.Error(what, exception);
                return MailErrors.Internal(MailErrorCodes.Pop3Error, $"{what}: an unexpected error occurred", exception);
        }
    }

    private sealed class Pop3ConfigException(string message) : Exception(message);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        (_ownedTokenProvider as IDisposable)?.Dispose();
    }
}
