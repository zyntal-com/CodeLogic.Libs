using System.Globalization;
using CL.DeviceProtocols;

namespace DeviceProtocols.Demo.Rules;

/// <summary>Values as people say them: a door is open, not "yes". The page has the same words in core.js.</summary>
internal static class Words
{
    public static string Of(DeviceState state) => state.Value switch
    {
        bool on when state.Options.GetValueOrDefault(on ? 1 : 0) is { } word => word,
        bool on => Flag(state.Name, on),
        _ when state.Text is { } text => text,
        null => "not known",
        var v => string.Create(CultureInfo.InvariantCulture, $"{v} {state.Unit}").TrimEnd(),
    };

    /// <summary>"Gate is locked", but "Sensor: Temperature is 21 °C".</summary>
    public static string Say(string device, DeviceState state) =>
        state is { Value: bool, Name: "on" or "locked" or "door" or "playing", Endpoint: 0 } ? $"{device} is {Of(state)}" : $"{device}: {state.Label} is {Of(state)}";

    private static string Flag(string name, bool on) => name switch
    {
        "on" => on ? "on" : "off",
        "door" => on ? "open" : "closed",
        "locked" => on ? "locked" : "unlocked",
        "motion" => on ? "seen" : "not seen",
        "water" or "smoke" => on ? "found" : "not found",
        "playing" => on ? "playing" : "quiet",
        _ => on ? "yes" : "no",
    };
}
