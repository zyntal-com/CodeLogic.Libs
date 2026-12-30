using System.Collections;
using System.Globalization;
using CL.DeviceProtocols.Guides;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>The guides of the home: "addNetwork" finds a stick, reads it, and makes a network of it. The same for every protocol.</summary>
public sealed class HomeGuides : IReadOnlyCollection<Guide>
{
    /// <summary>What <see cref="GuideRun.Subject"/> is for these guides.</summary>
    public const string Subject = "home";

    private readonly DeviceProtocolsLibrary _library;
    private readonly Guide[] _all;

    internal HomeGuides(DeviceProtocolsLibrary library)
    {
        _library = library;
        _all = [new("addNetwork", ("network", "Add a controller"), AddNetworkAsync) { Description = ("network.description", "Finds your stick and sets up its network.") }];
    }

    /// <inheritdoc/>
    public int Count => _all.Length;

    /// <inheritdoc/>
    public IEnumerator<Guide> GetEnumerator() => ((IEnumerable<Guide>)_all).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Starts a guide by name. When it runs already, that one is returned.</summary>
    /// <param name="name">"addNetwork", in any case.</param>
    /// <param name="given">Values that need not be asked for, or null: <c>name</c> for the name of the network.</param>
    public Result<GuideRun> Start(string name, DeviceArguments? given = null) => _all.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } guide
        ? _library.GuideRuns.Start(guide, Subject, given)
        : Error.NotFound(DeviceProtocolsErrors.GuideNotFound, $"The home has no guide \"{name}\".");

    private async Task AddNetworkAsync(GuideContext g)
    {
        var (config, protocol, found) = await FindAsync(g).ConfigureAwait(false);
        List<GuideText> facts = [.. found.Facts.Select(f => (GuideText)f)];
        if (found.KnownAs is { } known) facts.Add(new("network.known", "I know it: it was the network {name}. Its keys and names are still here.", ("name", known)));
        else if (found.Devices > 0) facts.Add(new("network.has", "Its network has {count} already. They stay as they are.", ("count", Devices(found.Devices))));
        else facts.Add(("network.empty", "Its network is empty: you can add devices when this is done."));
        await g.ShowAsync(new GuideText("network.found", "This is {name}.", ("name", found.Name)), facts).ConfigureAwait(false);

        config.Name = await NameAsync(g, found).ConfigureAwait(false);
        config.Protocol = protocol.Name;
        var made = new NewNetwork(config, found, _library.FolderOf(config.Name));
        await protocol.PrepareAsync(g, made).ConfigureAwait(false);

        var network = await g.WorkAsync(("network.start", "Starting the network…"), ct => _library.AddNetworkAsync(config, ct)).ConfigureAwait(false);
        g.Keep();
        if (made.Started is { } more) await g.TryWorkAsync(("network.finish", "Setting up the stick…"), ct => more(network, ct)).ConfigureAwait(false);
        g.Done(found.Devices > 0
            ? new GuideText("network.done", "{name} is connected. Its {count} are being read now. That takes some minutes; those that sleep follow when they wake up.", ("name", config.Name), ("count", Devices(found.Devices)))
            : new GuideText("network.done.empty", "{name} is connected. Now you can add your first device.", ("name", config.Name)), network);
    }

    private static string Devices(int devices) => devices == 1 ? "1 device" : $"{devices} devices";

    // ── Finding it ──────────────────────────────────────────────────────────

    private async Task<(NetworkConfig Config, IProtocol Protocol, FoundController Found)> FindAsync(GuideContext g)
    {
        var wait = !_library.FindPorts().Any(p => p.Stick is not null);
        while (true)
        {
            if (wait)
            {
                wait = false;
                var before = _library.FindPorts().Select(p => p.Port.Port).ToHashSet(StringComparer.OrdinalIgnoreCase);
                await g.TryWaitForAsync(("network.plug", "Plug in your stick."), ct => PluggedInAsync(before, ct), null,
                    ("network.plug.hint", "It is found by itself. Put it on a short extension cable: next to a computer the radio hears less."),
                    ("network.plug.skip", "Is it in already, or is it a bridge in your network? Then skip this, and choose it yourself.")).ConfigureAwait(false);
            }
            var ports = _library.FindPorts();
            FreePort? chosen = null;
            if (ports.Where(p => p.Stick is not null).ToList() is [var only]
                && await g.ChooseAsync(new GuideText("network.use", "I found this: {stick}. Is that the one?", ("stick", only.ToString())), (true, "Yes"), (false, "No, another one")).ConfigureAwait(false)) chosen = only;

            var config = new NetworkConfig();
            if (chosen is null)
            {
                var (kind, port) = await g.ChooseAsync(("network.which", "Which one is it?"),
                    [.. ports.Select(p => (("port", (FreePort?)p), p.ToString())), (("bridge", null), "A bridge in my network"), (("again", null), "It is not here: look again")]).ConfigureAwait(false);
                if (kind == "again") { wait = true; continue; }
                chosen = port;
            }
            if (chosen is null)
            {
                var address = await g.AskAsync(("network.bridge", "Where is the bridge?"),
                [
                    new FunctionArgument("host", ArgumentKind.Text, "Address") { Description = "Its name or IP address, e.g. 192.168.1.20" },
                    new FunctionArgument("port", ArgumentKind.Number, "Port") { Default = 6638, Min = 1, Max = 65535 },
                ], canSkip: true).ConfigureAwait(false);
                if (address is null) continue;
                (config.TcpHost, config.TcpPort) = (address.Text("host")!.Trim(), address.Whole("port") ?? 6638);
            }
            else config.Port = chosen.Port.Port;

            // Only protocols that the stick speaks; one that is not known is asked in each of them.
            var speaks = _library.Protocols.Where(p => p.CanRead && (chosen?.Stick is not { } s || s.Protocols.Contains(p.Name))).ToList();
            if (speaks.Count == 0)
            {
                await g.ShowAsync(new GuideText("network.unsupported", "{stick} cannot be used yet.", ("stick", chosen!.Stick!.Name)), new GuideText("network.unsupported.why", "It speaks {protocols}. This version speaks {ours}.",
                    ("protocols", string.Join(" and ", chosen.Stick.Protocols.Select(ProtocolNames.Label))), ("ours", string.Join(" and ", _library.Protocols.Where(p => p.CanRead).Select(p => p.Label))))).ConfigureAwait(false);
                wait = true;
                continue;
            }
            (IProtocol Protocol, FoundController Found)? read = null;
            var worked = await g.TryWorkAsync(new GuideText("network.read", "Asking {stick} what it is…", ("stick", chosen?.Port.Device ?? config.Connection)), async ct =>
            {
                Error? first = null;
                foreach (var p in speaks)
                {
                    var r = await _library.ReadControllerAsync(p, config, ct).ConfigureAwait(false);
                    if (r.IsSuccess) { read = (p, r.Value!); return Result.Success(); }
                    first ??= r.Error;
                }
                return first!;
            }).ConfigureAwait(false);
            if (worked) return (config, read!.Value.Protocol, read.Value.Found);
        }
    }

    // A known stick that is there, or any port that was not there before.
    private async Task<Result<bool>> PluggedInAsync(HashSet<string> before, CancellationToken ct)
    {
        while (!_library.FindPorts().Any(p => p.Stick is not null || !before.Contains(p.Port.Port))) await Task.Delay(700, ct).ConfigureAwait(false);
        await Task.Delay(1200, ct).ConfigureAwait(false); // the driver needs a moment
        return true;
    }

    // ── Naming it ───────────────────────────────────────────────────────────

    private async Task<string> NameAsync(GuideContext g, FoundController found)
    {
        if (found.KnownAs is { } known && Problem(known, found) is null) return known;
        GuideText? problem = null;
        string[] ideas = ["House", "Home", "Garage", "Garden"];
        var idea = ideas.FirstOrDefault(n => Problem(n, found) is null) ?? "";
        while (true)
        {
            var name = (await g.AskAsync(("network.name", "What do you want to call this network?"),
                [new FunctionArgument("name", ArgumentKind.Text, "Name") { Default = idea, Description = "Letters, digits, - and _. It cannot be changed later." }], problem: problem).ConfigureAwait(false))!.Text("name")!.Trim();
            if ((problem = Problem(name, found)) is null) return name;
        }
    }

    private GuideText? Problem(string name, FoundController found)
    {
        if (!DeviceProtocolsConfig.IsName(name)) return ("network.name.bad", "Only letters, digits, - and _, and at most 40 of them.");
        if (_library.HasNetwork(name)) return ("network.name.taken", "There is a network with this name.");
        var folder = _library.FolderOf(name);
        return found.KnownAs?.Equals(name, StringComparison.OrdinalIgnoreCase) != true && Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()
            ? new GuideText("network.name.used", "Another network had this name earlier, and its data is still in {folder}. Choose another name.", ("folder", folder)) : null;
    }
}
