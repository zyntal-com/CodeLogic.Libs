using System.Collections.Concurrent;
using CL.Storage.Abstractions;
using CL.Storage.Configuration;
using CL.Storage.Models;
using CL.Storage.PublicUrls;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Logging;

namespace CL.Storage;

public sealed partial class StorageLibrary
{
    // The compiled PublicUrl settings of each registered connection. They live apart from the backends: a change
    // to them applies at once and never reconnects, even while the server is unreachable.
    private readonly ConcurrentDictionary<string, StoragePublicUrlPolicy> _publicUrls = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the clock used for public URL windows and token checks.</summary>
    internal TimeProvider TimeProvider => _timeProvider;

    /// <summary>
    /// Returns the public URLs of a connection: the same object as <see cref="GetStorage"/>, typed for the capability.
    /// It always reflects the connection's current <c>PublicUrl</c> settings.
    /// </summary>
    /// <param name="connectionId">The connection.</param>
    /// <returns>The public URL service.</returns>
    /// <exception cref="KeyNotFoundException">The connection is not registered or enabled.</exception>
    public IStoragePublicUrlService GetPublicUrls(string connectionId = "Default") =>
        (IStoragePublicUrlService)GetStorage(connectionId);

    internal StoragePublicUrlPolicy? FindPublicUrlPolicy(string connectionId) =>
        _publicUrls.TryGetValue(connectionId, out var policy) ? policy : null;

    private void SetPublicUrls(string id, LocalConnectionConfig connection, ILogger? logger) =>
        SetPublicUrls(id, connection.Enabled ? connection.PublicUrl : null, mountRoot: string.Empty, appendByDefault: false, logger);

    private void SetPublicUrls(string id, StorageConnectionConfigBase connection, ILogger? logger)
    {
        var (root, appendByDefault) = UrlMount(connection);
        SetPublicUrls(id, connection.Enabled ? connection.PublicUrl : null, root, appendByDefault, logger);
    }

    private void SetPublicUrls(string id, StoragePublicUrlConfig? config, string mountRoot, bool appendByDefault, ILogger? logger)
    {
        if (config is null || !config.IsEnabled)
        {
            _publicUrls.TryRemove(id, out _);
            return;
        }
        var created = StoragePublicUrlPolicy.Create(config, mountRoot, appendByDefault, _timeProvider);
        if (created.IsFailure)
        {
            // Fail closed: no URLs and every request refused, rather than old keys staying in use.
            _publicUrls.TryRemove(id, out _);
            logger?.Error($"Public URLs of storage connection '{id}' are off: {created.Error!.Message}");
            return;
        }
        _publicUrls[id] = created.Value!;
    }

    /// <summary>
    /// The mount prefix a connection's public URLs may add, and whether <see cref="StoragePublicUrlPrefixMode.Auto"/>
    /// adds it: an object store's prefix is part of every key, a path-based root is a server directory.
    /// </summary>
    private static (string Root, bool AppendByDefault) UrlMount(StorageConnectionConfigBase connection) => connection switch
    {
        S3ConnectionConfig s3 => (s3.Prefix, true),
        AzureBlobConnectionConfig azure => (azure.Prefix, true),
        GoogleCloudConnectionConfig gcs => (gcs.Prefix, true),
        SwiftConnectionConfig swift => (swift.Prefix, true),
        FtpConnectionConfig ftp => (ftp.Root, false),
        SftpConnectionConfig sftp => (sftp.Root, false),
        WebDavConnectionConfig webDav => (webDav.Root, false)
    };

    private static StoragePublicUrlInfo? DescribePublicUrls(StoragePublicUrlConfig? config, string mountRoot, bool appendByDefault) =>
        config is { IsEnabled: true } &&
        StoragePublicUrlPolicy.Create(config, mountRoot, appendByDefault, TimeProvider.System) is var created &&
        created.IsSuccess
            ? created.Value!.Info
            : null;

    /// <summary>
    /// Re-reads the public URL settings of every connection a config change added, changed or removed, comparing the
    /// whole connection (so a change to <c>PublicUrl</c> alone is picked up). Runs under the mutation gate.
    /// </summary>
    private void SyncPublicUrls<TConnection>(
        KeyedDiff<TConnection> full,
        Action<string, TConnection> set,
        ILogger logger)
    {
        foreach (var (id, connection) in full.Added)
            set(id, connection);
        foreach (var (id, change) in full.Changed)
            set(id, change.New);
        foreach (var id in full.Removed.Keys)
            _publicUrls.TryRemove(id, out _);
        var changed = full.Added.Count + full.Changed.Count + full.Removed.Count;
        if (changed > 0)
            logger.Debug($"Storage public URL settings re-read for {changed} connection(s)");
    }

    /// <summary>A copy of each connection without its PublicUrl section: what decides whether a backend is rebuilt.</summary>
    private static Dictionary<string, LocalConnectionConfig> WithoutPublicUrls(IReadOnlyDictionary<string, LocalConnectionConfig> connections) =>
        connections.ToDictionary(
            pair => pair.Key,
            pair =>
            {
                var copy = Clone(pair.Value);
                copy.PublicUrl = new StoragePublicUrlConfig();
                return copy;
            },
            StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, StorageConnectionConfigBase> WithoutPublicUrls(IReadOnlyDictionary<string, StorageConnectionConfigBase> connections) =>
        connections.ToDictionary(
            pair => pair.Key,
            pair =>
            {
                var copy = CloneProviderConnection(pair.Value);
                copy.PublicUrl = new StoragePublicUrlConfig();
                return copy;
            },
            StringComparer.OrdinalIgnoreCase);
}
