using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>
/// The functions that follow from what a device can do (<see cref="Device.Capabilities"/>), the same names for every device. A
/// device with several outputs takes the optional argument <c>endpoint</c>.
/// </summary>
internal static class GenericFunctions
{
    public static IEnumerable<DeviceFunction> Of(Device device)
    {
        if (device.All<ISwitch>() is { Count: > 0 } switches)
        {
            yield return Make(device, switches, "turnOn", "Turn on", "It is on.", (s, _, ct) => s.TurnOnAsync(ct));
            yield return Make(device, switches, "turnOff", "Turn off", "It is off.", (s, _, ct) => s.TurnOffAsync(ct));
        }
        if (device.All<IStatus>() is { Count: > 0 } statuses)
        {
            var one = statuses[0];
            yield return Make(device, statuses, "setStatus", $"Set \"{one.Name}\"", "It is set.", (s, a, ct) => s.SetAsync(a.Number("status") == 1, ct),
                new FunctionArgument("status", ArgumentKind.Number, one.Name) { Options = new Dictionary<long, string> { [1] = one.ActiveText, [0] = one.InactiveText } });
        }
        if (device.All<IDimmer>() is { Count: > 0 } dimmers)
        {
            yield return Make(device, dimmers, "setLevel", "Set the brightness", "The brightness is set.", (d, a, ct) => d.SetLevelAsync((int)a.Number("level")!.Value, null, ct),
                new FunctionArgument("level", ArgumentKind.Number, "Brightness") { Min = 0, Max = 100, Unit = "%" });
        }
        if (device.All<IColorLight>() is { Count: > 0 } lights)
        {
            yield return Make(device, lights, "setColor", "Set the colour", "The colour is set.", (l, a, ct) => l.SetColorAsync(a.Text("color")!, ct),
                new FunctionArgument("color", ArgumentKind.Text, "Colour (rrggbb)"));
        }
        if (device.All<IWhiteLight>() is { Count: > 0 } whites)
        {
            yield return Make(device, whites, "setColorTemperature", "Set the colour temperature", "The colour temperature is set.", (l, a, ct) => l.SetColorTemperatureAsync((int)a.Number("kelvin")!.Value, ct),
                new FunctionArgument("kelvin", ArgumentKind.Number, "Colour temperature") { Min = whites[0].Warmest, Max = whites[0].Coldest, Unit = "K", Description = "Lower is warmer." });
        }
        if (device.All<ICover>() is { Count: > 0 } covers)
        {
            yield return Make(device, covers, "open", "Open", "It opens.", (c, _, ct) => c.OpenAsync(ct));
            yield return Make(device, covers, "close", "Close", "It closes.", (c, _, ct) => c.CloseAsync(ct));
            yield return Make(device, covers, "stop", "Stop", "It stopped.", (c, _, ct) => c.StopAsync(ct));
            yield return Make(device, covers, "setPosition", "Set the position", "It moves.", (c, a, ct) => c.SetPositionAsync((int)a.Number("position")!.Value, ct),
                new FunctionArgument("position", ArgumentKind.Number, "Position (0 is closed)") { Min = 0, Max = 100, Unit = "%" });
        }
        if (device.All<IThermostat>() is { Count: > 0 } thermostats)
        {
            var first = thermostats[0];
            yield return Make(device, thermostats, "setTemperature", "Set the temperature", "The temperature is set.",
                (t, a, ct) => t.SetTemperatureAsync(a.Number("temperature")!.Value, ct),
                new FunctionArgument("temperature", ArgumentKind.Number, "Temperature") { Min = first.Min, Max = first.Max, Unit = first.Unit });
            if (first.Modes.Count > 0)
            {
                yield return Make(device, thermostats, "setMode", "Set the mode", "The mode is set.", (t, a, ct) => t.SetModeAsync((long)a.Number("mode")!.Value, ct),
                    new FunctionArgument("mode", ArgumentKind.Number, "Mode") { Options = first.Modes });
            }
        }
        if (device.All<ILock>() is { Count: > 0 } locks)
        {
            yield return Make(device, locks, "lock", "Lock", "It is locked.", (l, _, ct) => l.LockAsync(ct));
            yield return Make(device, locks, "unlock", "Unlock", "It is unlocked.", (l, _, ct) => l.UnlockAsync(ct));
        }
        if (device.All<ISiren>() is { Count: > 0 } sirens)
        {
            yield return Make(device, sirens, "play", "Play a tone", "It plays.", (s, a, ct) => s.PlayAsync(a.Whole("tone"), ct),
                new FunctionArgument("tone", ArgumentKind.Number, "Tone") { IsOptional = true, Options = sirens[0].Tones });
            yield return Make(device, sirens, "stopTone", "Stop the tone", "It is quiet.", (s, _, ct) => s.StopAsync(ct));
        }
        if (device.All<ICodeSlots>() is { Count: > 0 } codes && codes[0].Slots is { Count: > 0 } slots)
        {
            var slot = new FunctionArgument("slot", ArgumentKind.Number, "Slot") { Min = slots.Min(s => s.Number), Max = slots.Max(s => s.Number) };
            yield return Make(device, codes, "store", "Store a tag or code", "It is stored.", (c, a, ct) => c.StoreAsync(a.Whole("slot")!.Value, a.Text("code")!, ct),
                slot, new FunctionArgument("code", ArgumentKind.Text, "Code") { IsSecret = true });
            yield return Make(device, codes, "clear", "Clear a slot", "The slot is empty.", (c, a, ct) => c.ClearAsync(a.Whole("slot")!.Value, ct), slot);
        }
        if (device.All<IIdentify>() is { Count: > 0 } identify)
            yield return Make(device, identify, "identify", "Show which one it is", "It blinks or beeps.", (i, _, ct) => i.IdentifyAsync(ct));
        if (device.All<IMeter>() is { Count: > 0 } meters)
            yield return Make(device, meters, "resetMeter", "Set the meter to zero", "The meter counts from zero.", (m, _, ct) => m.ResetAsync(ct));
    }

    private static DeviceFunction Make<T>(Device device, IReadOnlyList<T> parts, string name, string label, string done,
        Func<T, DeviceArguments, CancellationToken, Task<Result>> run, params IReadOnlyList<FunctionArgument> arguments) where T : class, IDeviceCapability
    {
        if (parts.Count > 1)
        {
            arguments = [.. arguments, new FunctionArgument("endpoint", ArgumentKind.Number, "Output")
            {
                IsOptional = true,
                Options = parts.ToDictionary(p => (long)p.Endpoint, p => device.NameOfEndpoint(p.Endpoint)),
            }];
        }
        return new DeviceFunction(name, label, async (a, ct) =>
        {
            var part = parts[0];
            if (a.Whole("endpoint") is { } endpoint)
            {
                if (parts.FirstOrDefault(p => p.Endpoint == endpoint) is not { } other)
                    return Error.Validation(DeviceProtocolsErrors.Invalid, $"There is no output {endpoint}.");
                part = other;
            }
            var r = await run(part, a, ct).ConfigureAwait(false);
            return r.IsFailure ? r.Error! : new DeviceFunctionResult(done);
        }, arguments);
    }
}
