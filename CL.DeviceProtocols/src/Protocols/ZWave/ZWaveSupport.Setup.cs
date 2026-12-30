using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Library;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave;

// What Z-Wave adds to the guide that sets up a controller.
public sealed partial class ZWaveSupport
{
    /// <summary>What a stick is called that no catalogue knows.</summary>
    public const string GenericName = "Generic Z-Wave USB stick";

    // Another transport in tests.
    internal Func<NetworkConfig, IByteTransport>? Transport { get; set; }

    /// <inheritdoc/>
    public bool CanRead => true;

    /// <inheritdoc/>
    public async Task<Result<FoundController>> ReadControllerAsync(NetworkConfig config, IReadOnlyList<DeviceEntry> catalog, string dataDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(catalog);
        var transport = Transport is { } make ? make(config) : string.IsNullOrWhiteSpace(config.Port) ? new TcpTransport(config.TcpHost.Trim(), config.TcpPort) : new SerialPortTransport(config.Port.Trim());
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20)); // something that is no Z-Wave stick may never answer
        var host = new SerialApiHost(transport, null, NullLogger.Instance);
        await using var closes = host.ConfigureAwait(false);
        Result<ControllerIdentity> asked;
        try
        {
            var started = await host.StartAsync(limit.Token).ConfigureAwait(false);
            if (started.IsFailure) return started.Error!;
            asked = await ControllerIdentity.QueryAsync(host, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { asked = Error.Timeout(DeviceProtocolsErrors.Timeout, "No answer."); }
        cancellationToken.ThrowIfCancellationRequested();
        if (asked.IsFailure) return Error.Unavailable(DeviceProtocolsErrors.Unreachable, "It is there, but it does not answer like a Z-Wave stick. Unplug it, wait ten seconds, plug it in again, and try once more.", asked.Error!.Message);
        return Describe(asked.Value!, catalog, dataDirectory);
    }

    internal static FoundController Describe(ControllerIdentity c, IReadOnlyList<DeviceEntry> catalog, string dataDirectory)
    {
        var id = new DeviceId(c.ManufacturerId, c.ProductType, c.ProductId);
        var product = catalog.FirstOrDefault(e => e.Connections.OfType<ZWaveConnection>().Any(z => z.Matches(id)));
        var what = product?.Create().Info.Description;
        var series = c.InitData.ChipType switch { 5 => "500 series", 7 => "700 series", 8 => "800 series", _ => null };
        List<string> facts = [$"{(series is null ? "Firmware" : $"{series}, firmware")} {c.FirmwareVersion} (Z-Wave {c.ProtocolVersion})"];
        if (product is null) facts.Add($"Not in the catalogue: product {id}. That does not matter, it works like any other.");
        if (c.RfRegion is { } r) facts.Add($"Region: {RegionName(r)}");
        if (c.InitData.NodeIds.Count > 1 && c.Capabilities.IsSecondary && !c.InitData.IsSis) facts.Add("It is not the main controller of its network. It can control devices, but not add or remove them.");
        return new FoundController(ProtocolNames.ZWave, product is null ? $"{GenericName}{(series is null ? "" : $" ({series})")}" : string.IsNullOrEmpty(what) || product.Name.Contains(what, StringComparison.OrdinalIgnoreCase) ? product.Name : $"{product.Name}, {what}")
        {
            Product = product, Facts = facts, Devices = c.AllNodeIds.Count(n => n != c.OwnNodeId), KnownAs = FolderOf(c.HomeId, dataDirectory), Details = c,
        };
    }

    // A network that was here before left its cache; its keys are next to it.
    private static string? FolderOf(uint homeId, string dataDirectory)
    {
        if (!Directory.Exists(dataDirectory)) return null;
        return Directory.GetDirectories(dataDirectory).FirstOrDefault(d => File.Exists(Path.Combine(d, NetworkCache.FileName(homeId))) && File.Exists(Path.Combine(d, ZWaveKeyStore.FileName))) is { } folder ? Path.GetFileName(folder) : null;
    }

    /// <inheritdoc/>
    public async Task PrepareAsync(GuideContext guide, NewNetwork network)
    {
        ArgumentNullException.ThrowIfNull(guide);
        ArgumentNullException.ThrowIfNull(network);
        if (network.Found.KnownAs is not null && network.Found.KnownAs.Equals(network.Config.Name, StringComparison.OrdinalIgnoreCase)) return;
        if (network.Found.Devices > 0) await KeysAsync(guide, network).ConfigureAwait(false);
        else if (network.Found.Details is ControllerIdentity { RfRegion: { } now } c && c.SupportedSetupCommands.Contains(SerialApiSetupCommand.SetRFRegion)) await RegionAsync(guide, network, now).ConfigureAwait(false);
    }

    private static async Task KeysAsync(GuideContext guide, NewNetwork network)
    {
        if (!await guide.ChooseAsync(("zwave.keys", "Locks and many newer devices talk with security keys. Another program set up this network. Do you have its keys?"),
            (true, "Yes, as a file or a text"), (false, "No, or I do not know")).ConfigureAwait(false))
        {
            if (await guide.ChooseAsync(("zwave.keys.without", "Then devices that use security do not answer until you remove them and add them again. All others work."), (true, "Go on without the keys"), (false, "I have the keys after all")).ConfigureAwait(false)) return;
        }
        GuideText? problem = null;
        while (true)
        {
            var text = await guide.AskAsync(("zwave.keys.paste", "Choose the file with the keys, or paste them."),
                [new FunctionArgument("keys", ArgumentKind.Text, "Keys") { IsLong = true, IsSecret = true, Description = "Any text with the keys and their names works, e.g. from the PC Controller, zwave-js-ui or Home Assistant. They stay on this computer." }],
                canSkip: true, problem: problem).ConfigureAwait(false);
            if (text is null) return;
            var read = ZWaveKeyText.Read(text.Text("keys")!);
            if (read.IsFailure) { problem = read.Error!.Message; continue; }
            var keys = read.Value!;
            var missing = ZWaveKeyText.Names.Where(n => !keys.ContainsKey(n.Key) && !n.Key.StartsWith("LongRange", StringComparison.Ordinal)).Select(n => n.Value).ToList();
            var found = string.Join(", ", ZWaveKeyText.Names.Where(n => keys.ContainsKey(n.Key)).Select(n => n.Value));
            if (missing.Count > 0 && !await guide.ChooseAsync(new GuideText("zwave.keys.some", "I found {found}. Not there: {missing}. Is that all you have?", ("found", found), ("missing", string.Join(", ", missing))),
                (true, "Yes, go on"), (false, "No, let me try again")).ConfigureAwait(false)) { problem = null; continue; }
            var path = Path.Combine(network.Folder, ZWaveKeyStore.FileName);
            var saved = ZWaveKeyStore.Import(path, keys);
            if (saved.IsFailure) { problem = saved.Error!.Message; continue; }
            // Stopped before the network is there: the keys do not stay behind.
            guide.OnCancel(_ => { ZWaveKeyStore.Forget(path); return Task.CompletedTask; });
            if (missing.Count == 0) await guide.ShowAsync(new GuideText("zwave.keys.ok", "I found all keys: {found}.", ("found", found))).ConfigureAwait(false);
            return;
        }
    }

    private static async Task RegionAsync(GuideContext guide, NewNetwork network, RFRegion now)
    {
        RFRegion[] all = [RFRegion.Europe, RFRegion.EuropeLongRange, RFRegion.Usa, RFRegion.UsaLongRange, RFRegion.AustraliaNewZealand, RFRegion.HongKong, RFRegion.India, RFRegion.Israel, RFRegion.Russia, RFRegion.China, RFRegion.Japan, RFRegion.Korea];
        var current = now is RFRegion.DefaultEu ? RFRegion.Europe : now;
        var answer = await guide.AskAsync(("zwave.region", "In which region do you live? The radio must fit it, and so must your devices."),
            [new FunctionArgument("region", ArgumentKind.Number, "Region") { Options = all.ToDictionary(r => (long)r, RegionName), Default = all.Contains(current) ? (long)current : null }]).ConfigureAwait(false);
        var wanted = (RFRegion)answer!.Whole("region")!.Value;
        if (wanted == current) return;
        network.Started = async (started, ct) =>
        {
            if (started is not ZWaveNetwork { Driver: { } driver }) return Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The stick is not connected.");
            var set = await driver.SetRFRegionAsync(wanted, ct).ConfigureAwait(false);
            return set.IsFailure ? set : await driver.SoftResetControllerAsync(ct).ConfigureAwait(false);
        };
    }

    /// <summary>The name of a region for people.</summary>
    public static string RegionName(RFRegion region) => region switch
    {
        RFRegion.Europe or RFRegion.DefaultEu => "Europe",
        RFRegion.EuropeLongRange => "Europe with Long Range",
        RFRegion.Usa => "USA",
        RFRegion.UsaLongRange => "USA with Long Range",
        RFRegion.AustraliaNewZealand => "Australia and New Zealand",
        RFRegion.HongKong => "Hong Kong",
        RFRegion.Unknown => "not known",
        _ => region.ToString(),
    };
}
