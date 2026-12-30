using System.Text.Json;

namespace DeviceProtocols.Demo.Rules;

/// <summary>Rules for the simulated house, to look at and to change.</summary>
internal static class Examples
{
    private static JsonElement V(object value) => JsonSerializer.SerializeToElement(value);

    public static List<Rule> Rules()
    {
        DeviceRef sensor = new("House/4", "Sensor", "Aeotec MultiSensor 6 (ZW100)"), hall = new("House/8", "Hall light", "Zooz ZEN72"), blind = new("House/7", "Blind", "Fibaro FGR-223"),
            button = new("Outside/3", "Bench button", "Sample Button"), path = new("Outside/2", "Path light", "Sample Colour bulb"), gate = new("Outside/6", "Gate"), radiator = new("House/5", "Radiator", "Danfoss LC-13 Living Connect");
        return
        [
            new()
            {
                Id = "evening-light", Name = "Light when someone walks by",
                When = [new() { Device = sensor, State = "motion", Value = V(true) }],
                If = new() { Kind = "all", Items = [new() { Kind = "time", From = "06:00", To = "23:00" }, new() { Kind = "state", Device = sensor, State = "illuminance", Op = "below", Value = V(400) }] },
                Then = [new() { Device = hall, Function = "setLevel", Arguments = new() { ["level"] = V(60) } }, new() { Kind = "wait", Seconds = 60 }, new() { Device = hall, Function = "turnOff" }],
                Else = [new() { Kind = "notify", Text = "Motion, but it is bright enough ({House/4.illuminance})." }],
            },
            new()
            {
                Id = "bench", Name = "Bench button: gate and light", Restarts = false,
                When = [new() { Kind = "button", Device = button, Presses = 1 }],
                If = new() { Kind = "state", Device = gate, State = "locked", Value = V(true) },
                Then = [new() { Device = gate, Function = "unlock" }, new() { Device = path, Function = "turnOn" }],
                Else = [new() { Device = gate, Function = "lock" }, new() { Device = path, Function = "turnOff" }],
            },
            new()
            {
                Id = "night", Name = "Good night", When = [new() { Kind = "time", At = "23:30" }, new() { Kind = "button", Device = button, Presses = 2 }],
                Then =
                [
                    new() { Everything = true, Function = "turnOff" }, new() { Device = blind, Function = "close" }, new() { Device = gate, Function = "lock" },
                    new()
                    {
                        Kind = "if", If = new() { Kind = "state", Device = radiator, State = "temperature", Op = "above", Value = V(20) },
                        Then = [new() { Device = radiator, Function = "setTemperature", Arguments = new() { ["temperature"] = V(18) } }],
                        Else = [new() { Kind = "notify", Text = "It is cool already ({House/5.temperature})." }],
                    },
                ],
            },
        ];
    }
}
