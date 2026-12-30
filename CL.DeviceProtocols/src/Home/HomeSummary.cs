namespace CL.DeviceProtocols.Home;

/// <summary>
/// One line of a summary: what several devices say together, e.g. "3 of 12 on", "21.5 °C" or "340 W".
/// </summary>
/// <param name="State">The name of the state (<see cref="StateNames"/>).</param>
/// <param name="Label">The name for people.</param>
/// <param name="Count">How many devices and outputs say something about it.</param>
public sealed record SummaryLine(string State, string Label, int Count)
{
    /// <summary>For yes and no, such as on or motion: how many say yes. Null for numbers.</summary>
    public int? Active { get; init; }

    /// <summary>
    /// For numbers: the sum of power, energy and current, the lowest battery, and the average of everything else. Null for yes and no.
    /// </summary>
    public double? Value { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <inheritdoc/>
    public override string ToString() => Active is { } a ? $"{Label}: {a} of {Count}" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Label}: {Value:0.##} {Unit}").TrimEnd();
}

/// <summary>Makes summaries of devices.</summary>
public static class Summaries
{
    /// <summary>What several devices say together. Devices that do not answer are left out.</summary>
    /// <param name="devices">The devices.</param>
    public static IReadOnlyList<SummaryLine> Of(IEnumerable<Device> devices) =>
    [
        .. devices.Where(d => d.IsReady && d.IsOnline).SelectMany(d => d.States).Where(s => s.Flag is not null || s.Number is not null)
            // °C and °F, or Lux and %, cannot be added up.
            .GroupBy(s => (s.Name, s.Unit, IsFlag: s.Flag is not null)).OrderBy(g => g.Key.Name, StringComparer.Ordinal).ThenBy(g => g.Key.Unit, StringComparer.Ordinal)
            .Where(g => g.Key.Name != StateNames.Mode)
            .Select(g => g.Key.IsFlag
                ? new SummaryLine(g.Key.Name, g.First().Label, g.Count()) { Active = g.Count(s => s.Flag == true) }
                : new SummaryLine(g.Key.Name, g.First().Label, g.Count())
                {
                    Unit = g.Key.Unit,
                    Value = Math.Round(g.Key.Name switch
                    {
                        StateNames.Power or StateNames.Energy or StateNames.Current => g.Sum(s => s.Number!.Value),
                        StateNames.Battery => g.Min(s => s.Number!.Value),
                        _ => g.Average(s => s.Number!.Value),
                    }, 3),
                }),
    ];
}
