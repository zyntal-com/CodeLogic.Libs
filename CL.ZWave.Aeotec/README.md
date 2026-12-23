# CL.ZWave.Aeotec

The Aeotec-specific parts for [CL.ZWave](../CL.ZWave/). CL.ZWave itself has nothing that belongs to one manufacturer.

- **Firmware files:** reads the image from Aeotec's Windows updaters (`.exe`, `.ex_`).

```csharp
AeotecFirmwareFormat.Register(); // once, at start-up
```

Not published as a package yet.
