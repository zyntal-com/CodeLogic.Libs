using System.Text.Json;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

// SmartStart: devices that are expected join by themselves when they get power. The list is kept in the data directory,
// as the driver only holds it while it runs.
public sealed partial class ZWaveNetwork
{
    private const string SmartStartFile = "smartstart.json";

    private static readonly JsonSerializerOptions SmartStartJson = new() { WriteIndented = true };

    private readonly Lock _expectedLock = new();
    private List<ProvisioningEntry>? _expected;

    private string SmartStartPath => Path.Combine(DataDirectory, SmartStartFile);

    /// <inheritdoc/>
    public override bool CanExpectDevices => true;

    /// <inheritdoc/>
    public override IReadOnlyList<ExpectedDevice> ExpectedDevices
    {
        get
        {
            lock (_expectedLock) return [.. Expected().Select(Describe)];
        }
    }

    private static ExpectedDevice Describe(ProvisioningEntry e) =>
        new(e.Dsk, e.NodeId is { } id ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);

    // The caller holds the lock.
    private List<ProvisioningEntry> Expected()
    {
        if (_expected is not null) return _expected;
        try
        {
            if (File.Exists(SmartStartPath))
                return _expected = JsonSerializer.Deserialize<List<ProvisioningEntry>>(File.ReadAllText(SmartStartPath), SmartStartJson) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"Z-Wave {Name}: the SmartStart list could not be read: {ex.Message}");
        }
        return _expected = [];
    }

    private Result SaveExpected()
    {
        try
        {
            SecretFile.Write(SmartStartPath, JsonSerializer.Serialize(Expected(), SmartStartJson));
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error.Internal(DeviceProtocolsErrors.DeviceFailed, $"The SmartStart list could not be saved: {ex.Message}");
        }
    }

    /// <summary>
    /// Expects a device by the text of its QR code, or by its DSK (the 40 digits next to it): when it gets power it joins by
    /// itself, secured, without a button.
    /// </summary>
    public override async Task<Result<ExpectedDevice>> ExpectDeviceAsync(string code, CancellationToken cancellationToken = default)
    {
        var entry = EntryOf(code);
        if (entry.IsFailure) return entry.Error!;
        lock (_expectedLock)
        {
            var list = Expected();
            if (list.Find(e => e.Dsk == entry.Value!.Dsk) is { } known) return Describe(known);
            list.Add(entry.Value!);
            var saved = SaveExpected();
            if (saved.IsFailure) return saved.Error!;
        }
        if (_driver is { } driver)
        {
            var listening = await ApplySmartStartAsync(driver, cancellationToken).ConfigureAwait(false);
            if (listening.IsFailure) return listening.Error!;
        }
        return Describe(entry.Value!);
    }

    /// <inheritdoc/>
    public override async Task<Result> ForgetExpectedDeviceAsync(string id, CancellationToken cancellationToken = default)
    {
        lock (_expectedLock)
        {
            if (Expected().RemoveAll(e => e.Dsk == id) == 0) return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "No such device is expected.");
            var saved = SaveExpected();
            if (saved.IsFailure) return saved;
        }
        if (_driver is not { } driver) return Result.Success();
        driver.Unprovision(id);
        return await ApplySmartStartAsync(driver, cancellationToken).ConfigureAwait(false);
    }

    private static Result<ProvisioningEntry> EntryOf(string? code)
    {
        var text = (code ?? "").Trim();
        if (text.StartsWith("90", StringComparison.Ordinal) && text.Length >= QrCode.MinLength)
        {
            var qr = QrCode.Parse(text);
            if (qr.IsFailure) return qr.Error!;
            return new ProvisioningEntry
            {
                Dsk = qr.Value!.Dsk,
                SecurityClasses = qr.Value.RequestedSecurityClasses,
                LongRange = qr.Value.SupportedProtocols is { } p && !p.Contains(ZWaveProtocol.ZWave) && p.Contains(ZWaveProtocol.LongRange),
            };
        }
        var digits = new string([.. text.Where(char.IsAsciiDigit)]);
        var dsk = digits.Length == 40 ? string.Join('-', digits.Chunk(5).Select(c => new string(c))) : text;
        if (!Security.Dsk.IsValid(dsk)) return Error.Validation(ZWaveErrors.DskInvalid, "This is neither the text of a Z-Wave QR code nor a DSK of 40 digits.");
        // Without a QR code it is not known what the device asks for: it gets what it asks for of these.
        return new ProvisioningEntry
        {
            Dsk = dsk,
            SecurityClasses = [SecurityClass.S2AccessControl, SecurityClass.S2Authenticated, SecurityClass.S2Unauthenticated],
        };
    }

    // Hands the list to the driver, and lets it listen while a device is still expected.
    private async Task<Result> ApplySmartStartAsync(ZWaveDriver driver, CancellationToken ct)
    {
        List<ProvisioningEntry> entries;
        lock (_expectedLock) entries = [.. Expected()];
        foreach (var e in entries) driver.Provision(e);
        if (driver.Mode != Serial.Modes.SerialMode.SerialApi) return Result.Success();
        return entries.Any(e => e is { Active: true, NodeId: null })
            ? await driver.EnableSmartStartAsync(ct).ConfigureAwait(false)
            : await driver.DisableSmartStartAsync().ConfigureAwait(false);
    }

    private void WireSmartStart(ZWaveDriver driver)
    {
        // The driver writes the node ID into the entry it was given.
        void Keep()
        {
            lock (_expectedLock)
            {
                if (Expected().Count == 0) return;
                var saved = SaveExpected();
                if (saved.IsFailure) Log.Warning($"Z-Wave {Name}: {saved.Error!.Message}");
            }
        }
        driver.NodeAdded += _ => Keep();
        driver.NodeRemoved += _ => Keep();
    }
}
