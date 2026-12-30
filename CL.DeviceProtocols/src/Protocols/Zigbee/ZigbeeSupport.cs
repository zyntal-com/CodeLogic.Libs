using System.Globalization;
using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Library;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee;

/// <summary>Zigbee: sticks with chips of Silicon Labs (EmberZNet) and Texas Instruments (Z-Stack). A port of zigbee-herdsman.</summary>
public sealed class ZigbeeSupport : IProtocol
{
    /// <summary>What a stick is called that no catalogue knows.</summary>
    public const string GenericName = "Generic Zigbee USB stick";

    /// <summary>What manufacturers do in ways of their own. The package CodeLogic.DeviceProtocols.Catalog adds its own with <c>UseCatalog()</c>. Add others before the start.</summary>
    public List<ZigbeeManufacturer> Manufacturers { get; } = [];

    // Others in tests.
    internal Func<NetworkConfig, IByteTransport>? Transport { get; set; }

    /// <inheritdoc/>
    public string Name => ProtocolNames.Zigbee;

    /// <inheritdoc/>
    public string Label => "Zigbee";

    /// <inheritdoc/>
    public IEnumerable<ConfigFieldError> Check(NetworkConfig config, string path)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Zigbee.Check($"{path}.zigbee");
    }

    /// <inheritdoc/>
    public object? SectionOf(NetworkConfig config) => config?.Zigbee;

    /// <inheritdoc/>
    public Result<Network> Create(NetworkConfig config, NetworkSetup setup, string logsDirectory)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(setup);
        return new ZigbeeNetwork(config, setup) { TransportFactory = Transport, Manufacturers = [.. Manufacturers] };
    }

    /// <inheritdoc/>
    public bool CanRead => true;

    /// <inheritdoc/>
    public async Task<Result<FoundController>> ReadControllerAsync(NetworkConfig config, IReadOnlyList<DeviceEntry> catalog, string dataDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(45)); // several kinds of sticks are tried
        try
        {
            var opened = await ZigbeeSticks.OpenAsync(config, ZigbeeSticks.Ways(config), NullLogger.Instance, Transport, limit.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (opened.IsFailure) return opened.Error!;
            var (adapter, info, way) = opened.Value;
            await adapter.DisposeAsync().ConfigureAwait(false);
            // The next start need not look for it again.
            (config.Zigbee.Stick, config.Zigbee.BaudRate, config.Zigbee.HardwareFlowControl) = (way.Kind, way.BaudRate, way.FlowControl);
            return Describe(info, adapter.Kind, 0, dataDirectory);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return Error.Timeout(DeviceProtocolsErrors.Timeout, "The stick did not answer in time."); }
    }

    internal static FoundController Describe(AdapterInfo info, string kind, int devices, string? dataDirectory)
    {
        List<string> facts = [$"Firmware: {info.Firmware}", $"Address: {info.Address}"];
        if (info.Board is { Length: > 0 } board) facts.Add($"Board: {board}");
        if (info.Network is { } n) facts.Add(string.Create(CultureInfo.InvariantCulture, $"It has a network on channel {n.Channel}."));
        return new FoundController(ProtocolNames.Zigbee, $"{GenericName} ({(kind == AdapterKinds.Ember ? "Silicon Labs" : "Texas Instruments")})")
        {
            Facts = facts, Devices = devices, KnownAs = info.Network is { } stored && dataDirectory is not null ? FolderOf(stored, dataDirectory) : null, Details = info,
        };
    }

    // A network that was here before left its backup.
    private static string? FolderOf(StoredNetwork network, string dataDirectory)
    {
        if (!Directory.Exists(dataDirectory)) return null;
        foreach (var folder in Directory.GetDirectories(dataDirectory))
        {
            try
            {
                var file = Path.Combine(folder, ZigbeeNetwork.BackupFileName);
                if (File.Exists(file) && CoordinatorBackup.Read(File.ReadAllText(file)) is { IsSuccess: true } b && b.Value!.ExtendedPanId == network.ExtendedPanId) return Path.GetFileName(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private enum Start { Keep, New, Backup }

    /// <inheritdoc/>
    public async Task PrepareAsync(GuideContext guide, NewNetwork network)
    {
        ArgumentNullException.ThrowIfNull(guide);
        ArgumentNullException.ThrowIfNull(network);
        if (network.Found.KnownAs is not null && network.Found.KnownAs.Equals(network.Config.Name, StringComparison.OrdinalIgnoreCase)) return;
        var has = network.Found.Details is AdapterInfo { Network: not null };
        var options = network.Config.Zigbee;
        while (true)
        {
            var start = has
                ? await guide.ChooseAsync(("zigbee.start.has", "The stick has a network already. What do you want to do with it?"),
                    (Start.Keep, "Keep it: its devices appear here when they say something"), (Start.New, "Delete it, and start with an empty one"), (Start.Backup, "Delete it, and go on with a network from a backup")).ConfigureAwait(false)
                : await guide.ChooseAsync(("zigbee.start", "The stick is empty. How do you want to start?"),
                    (Start.New, "With a new network"), (Start.Backup, "With a network from a backup, e.g. from Zigbee2MQTT or Home Assistant")).ConfigureAwait(false);
            if (start == Start.Keep) return;
            if (has && !await guide.ChooseAsync(("zigbee.delete", "All devices of the network in the stick are lost, and must be reset and added again. Is that all right?"), (false, "No, go back"), (true, "Yes, delete it")).ConfigureAwait(false)) continue;
            if (start == Start.Backup && !await BackupAsync(guide, network).ConfigureAwait(false)) continue;
            options.ReplaceNetwork = has;
            return;
        }
    }

    private static async Task<bool> BackupAsync(GuideContext guide, NewNetwork network)
    {
        GuideText? problem = null;
        while (true)
        {
            var text = await guide.AskAsync(("zigbee.backup", "Choose the backup file, or paste what is in it. The old stick must not be used any more: two with the same network disturb each other."),
                [new FunctionArgument("backup", ArgumentKind.Text, "Backup") { IsLong = true, IsSecret = true, Description = "In Zigbee2MQTT it is coordinator_backup.json, in Home Assistant you download it in the settings of Zigbee. It stays on this computer." }], canSkip: true, problem: problem).ConfigureAwait(false);
            if (text is null) return false;
            var read = CoordinatorBackup.Read(text.Text("backup")!);
            if (read.IsFailure) { problem = read.Error!.Message; continue; }
            var path = Path.Combine(network.Folder, ZigbeeNetwork.BackupFileName);
            try
            {
                if (File.Exists(path)) { problem = ("zigbee.backup.there", "There is a backup in this folder already. It is not overwritten."); continue; }
                SecretFile.Write(path, read.Value!.ToJson("CodeLogic.DeviceProtocols", DateTimeOffset.UtcNow).ToJsonString());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = ex.Message; continue; }
            // Stopped before the network is there: the key does not stay behind.
            guide.OnCancel(_ => { SecretFile.Forget(path); return Task.CompletedTask; });
            await guide.ShowAsync(new GuideText("zigbee.backup.ok", "It is a network on channel {channel} with {count} known devices.", ("channel", read.Value.Channel), ("count", read.Value.Devices.Count))).ConfigureAwait(false);
            return true;
        }
    }
}
