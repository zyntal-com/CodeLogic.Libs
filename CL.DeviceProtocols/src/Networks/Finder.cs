using System.Globalization;
using CL.DeviceProtocols.Home;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

// Works on any list of devices: those of one network, or of all.
internal static class Finder
{
    public static Result<Device> Find(IReadOnlyList<Device> all, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var found = all.Where(d => HomeObjects.EndsWith(d.Path, name)).ToList();
        if (found.Count > 1 && found.Where(d => Same(d.Path, name)).ToList() is [var exact]) return exact;
        if (found.Count == 0) found = [.. all.Where(d => Same(d.Key, name))];
        if (found.Count == 0) found = [.. all.Where(d => Same(d.Address, name))];
        return found.Count switch
        {
            1 => found[0],
            0 => Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, $"There is no device \"{name}\"."),
            _ => Error.Conflict(DeviceProtocolsErrors.Ambiguous, $"Several devices are called \"{name}\": {string.Join(", ", found.Select(d => $"{d.Path} ({d.Key})"))}."),
        };
    }

    public static IReadOnlyList<Device> In(IReadOnlyList<Device> all, HomeObjects objects, HomeObject? item, bool direct)
    {
        if (item is null) return [.. all.Where(d => d.Object is null)];
        var ids = direct ? [item.Id] : objects.Within(item).Select(o => o.Id).ToHashSet();
        return [.. all.Where(d => d.Object is { } o && ids.Contains(o.Id))];
    }

    // The object itself always counts: it was asked for.
    public static IEnumerable<Device> Counted(IReadOnlyList<Device> all, HomeObjects objects, HomeObject? item) => all.Where(d =>
    {
        for (var o = d.Object; ; o = objects.ParentOf(o))
        {
            if (o?.Id == item?.Id) return true;
            if (o is not { InSummary: true }) return false;
        }
    });

    public static async Task<IReadOnlyList<DeviceRunResult>> RunForAllAsync(IEnumerable<Device> devices, string function, DeviceArguments? arguments, CancellationToken ct) =>
        await Task.WhenAll(devices.Where(d => d.IsOnline).SelectMany(d => CallsOf(d, function, arguments)).Select(async c =>
            new DeviceRunResult(c.Device, await c.Device.RunAsync(function, c.Arguments, cancellationToken: ct).ConfigureAwait(false)))).ConfigureAwait(false);

    // A device with several outputs is called once for each.
    private static IEnumerable<(Device Device, DeviceArguments? Arguments)> CallsOf(Device device, string function, DeviceArguments? arguments)
    {
        if (device.Functions.Find(function) is not { } f) yield break;
        var endpoints = f.Arguments.FirstOrDefault(a => a.Name == "endpoint")?.Options.Keys.ToList();
        if (endpoints is not { Count: > 1 } || arguments?.ContainsKey("endpoint") == true)
        {
            yield return (device, arguments);
            yield break;
        }
        foreach (var endpoint in endpoints)
        {
            var own = new DeviceArguments { ["endpoint"] = endpoint };
            foreach (var (k, v) in arguments ?? []) own[k] = v;
            yield return (device, own);
        }
    }

    private static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);
}
