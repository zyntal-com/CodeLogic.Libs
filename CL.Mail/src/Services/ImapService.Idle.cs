using CL.Mail.Models;
using CodeLogic.Core.Results;
using MailKit;
using MailKit.Net.Imap;

namespace CL.Mail.Services;

/// <summary>
/// Event arguments raised when new mail arrives during IMAP IDLE monitoring.
/// </summary>
public sealed class NewMailEventArgs : EventArgs
{
    /// <summary>Full IMAP path of the folder where new mail arrived.</summary>
    public required string FolderName { get; init; }

    /// <summary>Total message count in the folder after the new messages.</summary>
    public int MessageCount { get; init; }

    /// <summary>The folder's UIDVALIDITY, which the <see cref="NewUids"/> belong to.</summary>
    public uint UidValidity { get; init; }

    /// <summary>UIDs of the messages that arrived since the last event, ascending.</summary>
    public IReadOnlyList<uint> NewUids { get; init; } = [];
}

// RFC 2177 IDLE: the background loop, its start/stop and the NewMailReceived event.
public sealed partial class ImapService
{
    private readonly Lock _idleLock = new();
    private CancellationTokenSource? _idleCts;    // stop requested
    private CancellationTokenSource? _idleAbort;  // hard abort when a graceful stop does not finish in time
    private Task? _idleTask;

    /// <summary>Fired when new mail is detected during IDLE monitoring.</summary>
    public event EventHandler<NewMailEventArgs>? NewMailReceived;

    // What the loop knows about the watched folder. Only touched while the gate is held.
    private sealed class IdleWatch
    {
        public uint UidValidity;
        public uint HighestUid;
        public int Count;
        public bool Dirty;   // the folder may hold mail that has not been looked at
    }

    /// <summary>
    /// Starts RFC 2177 IDLE monitoring on the given folder.
    /// Fires <see cref="NewMailReceived"/> as soon as new messages arrive, with their UIDs, including those that
    /// arrived while the connection was down or busy with other calls.
    /// <para>
    /// Requires <see cref="ImapConfig.EnableIdle"/>; when it is <c>false</c> the call fails with
    /// <see cref="MailErrorCodes.ImapConfigInvalid"/>. The loop reconnects after a dropped connection and
    /// re-opens the folder on the new connection. Other calls on this service interrupt IDLE while they run.
    /// </para>
    /// </summary>
    /// <param name="folder">IMAP folder to monitor (typically "INBOX").</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<Result> StartIdleAsync(string folder, CancellationToken cancellationToken = default)
    {
        if (!_config.EnableIdle)
            return MailErrors.Validation(MailErrorCodes.ImapConfigInvalid, "IDLE is disabled: set Imap.EnableIdle to true");

        lock (_idleLock)
        {
            if (_idleTask is not null)
                return MailErrors.Internal(MailErrorCodes.ImapError, "IDLE already running — call StopIdle() first");
            _idleTask = Task.CompletedTask; // reserve; replaced below or cleared on failure
        }

        var started = false;
        try
        {
            var watch = new IdleWatch();
            using (await LockAsync(cancellationToken).ConfigureAwait(false))
            {
                var client = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

                if (!client.Capabilities.Contains(ImapCapability.Idle))
                {
                    _logger?.Warning("IMAP server does not support IDLE");
                    return MailErrors.Internal(MailErrorCodes.ImapError, "Server does not support IDLE");
                }

                var imapFolder = await GetImapFolderAsync(client, folder, FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);
                if (imapFolder is null)
                    return MailErrors.NotFound(MailErrorCodes.FolderNotFound, $"Folder '{folder}' not found");
                watch.Count = imapFolder.Count;
                watch.UidValidity = imapFolder.UidValidity;
                watch.HighestUid = await HighestUidAsync(imapFolder, cancellationToken).ConfigureAwait(false);
            }

            var stop = new CancellationTokenSource();
            var abort = new CancellationTokenSource();
            lock (_idleLock)
            {
                _idleCts = stop;
                _idleAbort = abort;
                _idleTask = Task.Run(() => IdleLoopAsync(folder, watch, stop.Token, abort.Token), CancellationToken.None);
            }
            started = true;

            _logger?.Info($"Started IDLE on '{folder}'");
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Fail(ex, "Error starting IDLE");
        }
        finally
        {
            if (!started)
                lock (_idleLock) { _idleTask = null; }
        }
    }

    private async Task IdleLoopAsync(string folder, IdleWatch watch, CancellationToken stopToken, CancellationToken abortToken)
    {
        var refresh = TimeSpan.FromMinutes(_config.IdleRefreshMinutes);
        ImapClient? boundClient = null;
        IMailFolder? imapFolder = null;

        // The server reports new mail through this while IDLE (or any other command) is running; ending the IDLE is what
        // lets the loop act on it.
        void OnCountChanged(object? sender, EventArgs e)
        {
            if (sender is not IMailFolder changed) return;
            var grew = changed.Count > watch.Count;
            watch.Count = changed.Count;
            watch.Dirty = true;
            if (!grew) return;
            try { Volatile.Read(ref _idleDone)?.Cancel(); }
            catch (ObjectDisposedException) { /* the IDLE already ended */ }
        }

        while (!stopToken.IsCancellationRequested)
        {
            NewMailEventArgs? arrived = null;
            try
            {
                await _gate.WaitAsync(stopToken).ConfigureAwait(false);
                try
                {
                    var client = await EnsureConnectedAsync(stopToken).ConfigureAwait(false);

                    // A reconnect replaces the client: the folder object of the old one is dead, so resolve it again.
                    if (imapFolder is null || !ReferenceEquals(boundClient, client))
                    {
                        if (imapFolder is not null) imapFolder.CountChanged -= OnCountChanged;
                        imapFolder = await GetImapFolderAsync(client, folder, FolderAccess.None, stopToken).ConfigureAwait(false)
                            ?? throw new FolderNotFoundException(folder);
                        imapFolder.CountChanged += OnCountChanged;
                        boundClient = client;
                        watch.Dirty = true;
                    }

                    // A call on another folder closes this one (IMAP selects one folder at a time).
                    if (!imapFolder.IsOpen)
                    {
                        await imapFolder.OpenAsync(FolderAccess.ReadOnly, stopToken).ConfigureAwait(false);
                        watch.Dirty = true;
                    }

                    if (watch.Dirty)
                        arrived = await CheckNewMailAsync(imapFolder, watch, stopToken).ConfigureAwait(false);

                    if (arrived is null)
                    {
                        var done = new CancellationTokenSource();
                        Interlocked.Exchange(ref _idleDone, done);
                        try
                        {
                            // Only idle when no call is waiting for the connection (re-checked after publishing
                            // _idleDone, so a call that arrives now either sees it or is seen here).
                            if (Volatile.Read(ref _pendingCalls) == 0)
                            {
                                done.CancelAfter(refresh);
                                using var stopReg = stopToken.Register(static d => ((CancellationTokenSource)d!).Cancel(), done);
                                await client.IdleAsync(done.Token, abortToken).ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            Interlocked.Exchange(ref _idleDone, null);
                            done.Dispose();
                        }

                        if (watch.Dirty && !stopToken.IsCancellationRequested)
                            arrived = await CheckNewMailAsync(imapFolder, watch, stopToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger?.Error($"IDLE error, retrying: {ex.Message}");
                if (imapFolder is not null) imapFolder.CountChanged -= OnCountChanged;
                imapFolder = null;
                try { await Task.Delay(5_000, stopToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                continue;
            }

            // Raised outside the lock, so a handler may call this service.
            if (arrived is not null)
            {
                _logger?.Info($"New mail in '{folder}': {arrived.NewUids.Count} new, {arrived.MessageCount} in total");
                try { NewMailReceived?.Invoke(this, arrived); }
                catch (Exception ex) { _logger?.Error("NewMailReceived handler threw", ex); }
            }
        }

        if (imapFolder is not null) imapFolder.CountChanged -= OnCountChanged;
        _logger?.Info("IDLE monitoring stopped");
    }

    // UIDs above the highest one seen are new, however the message count moved meanwhile.
    private static async Task<NewMailEventArgs?> CheckNewMailAsync(IMailFolder folder, IdleWatch watch, CancellationToken cancellationToken)
    {
        watch.Count = folder.Count;
        if (folder.UidValidity != watch.UidValidity)
        {
            watch.UidValidity = folder.UidValidity;
            watch.HighestUid = await HighestUidAsync(folder, cancellationToken).ConfigureAwait(false);
            watch.Dirty = false;
            return null;
        }

        var found = await UidsAboveAsync(folder, watch.HighestUid, cancellationToken).ConfigureAwait(false);
        watch.Dirty = false;
        if (found.Count == 0) return null;
        watch.HighestUid = found[^1].Id;
        return new NewMailEventArgs
        {
            FolderName = folder.FullName,
            MessageCount = folder.Count,
            UidValidity = folder.UidValidity,
            NewUids = found.Select(uid => uid.Id).ToList()
        };
    }

    private static async Task<uint> HighestUidAsync(IMailFolder folder, CancellationToken cancellationToken)
    {
        if (folder.Count > 0)
        {
            var last = await folder.FetchAsync(folder.Count - 1, folder.Count - 1, MessageSummaryItems.UniqueId, cancellationToken).ConfigureAwait(false);
            if (last.Count > 0) return last[0].UniqueId.Id;
        }
        return folder.UidNext is { } next && next.IsValid ? next.Id - 1 : 0;
    }

    /// <summary>
    /// Stops the IDLE background loop and waits for it to complete (up to 5 s; an IDLE that does not end
    /// gracefully in that time is aborted).
    /// </summary>
    public void StopIdle()
    {
        CancellationTokenSource? stop, abort;
        Task? task;
        lock (_idleLock)
        {
            stop = _idleCts;
            abort = _idleAbort;
            task = _idleTask;
            _idleCts = null;
            _idleAbort = null;
            _idleTask = null;
        }
        if (stop is null) return;

        stop.Cancel();
        try
        {
            if (task is not null && !task.Wait(TimeSpan.FromSeconds(5)))
            {
                abort?.Cancel();
                task.Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch (AggregateException) { }

        stop.Dispose();
        abort?.Dispose();
    }
}
