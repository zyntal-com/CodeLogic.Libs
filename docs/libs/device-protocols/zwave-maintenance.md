# Z-Wave mesh, firmware and maintenance

Devices on the mains pass on messages for others. These are the tools for when that goes wrong, and for looking after the stick.

```csharp
var network = home.Network("House").ValueOrThrow();
var zwave = (ZWaveNetwork)network;
```

## Map, test and repair

These work for both protocols:

```csharp
await network.RefreshMapAsync();
var map = network.GetMap();                              // who reaches whom
var test = await network.TestLinkAsync(device);          // how well messages arrive
var repair = await network.RepairAsync();                // new routes; can take minutes
```

Repairing Z-Wave routes keeps the routes between devices that control each other.

Z-Wave has more:

```csharp
var analysis = zwave.AnalyzeMesh();                      // what is wrong, why, and what would help
var healed = await zwave.HealNetworkAsync(new HealOptions { OnlyFlagged = true });
```

A heal waits for sleeping devices to wake up. `ZWaveHealProgressEvent` follows it, and `ZWaveNodeMovedEvent` tells that a device seems to
have moved.

## Firmware of a device

```csharp
if (device.As<IFirmwareUpdate>() is { } firmware)
{
    var bytes = await File.ReadAllBytesAsync("lamp_2.10.gbl");
    var updated = await firmware.UpdateAsync("lamp_2.10.gbl", bytes, progress: new Progress<double>(p => Console.WriteLine($"{p:P0}")));
    if (updated.IsFailure) Console.WriteLine(updated.Error!.Message);
}
```

> [!CAUTION]
> A file that is not made for exactly this device, hardware version and region can leave it unusable. Get it from the manufacturer. The
> update takes many minutes; keep a battery device awake and close to the stick.

The file name says which format it has. Encrypted formats are not supported.

## Backup and restore of the stick

The stick keeps the network: which nodes there are and their routes. Back it up, and `keys.json` with it.

```csharp
var driver = zwave.Driver!;
var backup = await driver.BackupNvmRawAsync();
if (backup.IsSuccess) await File.WriteAllBytesAsync("stick.nvm", backup.Value!);
```

`RestoreNvmAsync` restores a backup of any 500, 700 or 800-series stick on another one, converting it on the way. `EditNvmAsync` changes
single values.

> [!CAUTION]
> Restoring overwrites the network on the stick. Never run two sticks with the same network at the same time.

## Firmware of the stick

```csharp
var result = await zwave.UpdateControllerFirmwareAsync("controller.gbl", await File.ReadAllBytesAsync("controller.gbl"));
```

700 and 800-series sticks are updated through their bootloader. `zwave.Mode` says what the stick runs, and `EnterBootloaderAsync` and
`LeaveBootloaderAsync` switch. A stick that is found in its bootloader is started again (option `bootloaderMode`).

## Radio region and factory reset

```csharp
await driver.SetRFRegionAsync(RFRegion.Europe);
await driver.HardResetAsync();          // erases the network on the stick: every device must be added again
```

The region must fit your country and your devices. `ShutdownAsync` prepares the stick for unplugging, and `StartWatchdogAsync` restarts a
stick that hangs.

## Joining another network

The stick can become a second controller in the network of another one, with S2 or S0:

```csharp
await zwave.JoinNetworkAsync(new JoinNetworkOptions { ShowDsk = dsk => Console.WriteLine($"Type this in the other controller: {dsk}") });
```

`ZWaveNetworkJoinedEvent` tells how it ended. The keys that are received go to `keys-<homeid>.json`; `keys.json` is not changed.
`LeaveNetworkAsync` lets the other controller exclude this one.
