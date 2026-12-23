# Changelog

## 5.0 (unreleased)

- First version: `UseDevices()` and a class for each of 2,375 products of 402 brands.
- **2,369 classes made from the zwave-js device database** (15.34.1): 18,209 settings with the firmware they are for, manuals,
  instructions for including, excluding and resetting, names of buttons and endpoints, association groups, and the fixes of 315 devices.
  `tools/Generate.cs` makes them again from a newer version.
- **Six written by hand:** Aeotec MultiSensor 6, Danfoss LC-13, Everspring AC301 and AN179, Telldus TZWP-102 and Wintop Mini Keypad
  RFID. They were JSON device files next to CL.ZWave before; the settings are the same.
- Venetian blinds with Fibaro's Roller Shutter 2 and 3: the function `setTilt`.
- Reads the firmware from Aeotec's Windows updaters. This was in CL.ZWave.
- Sigma PS9EP, Fibaro FGS-223 and MTLC ZWN-RSM2 get their lifeline with endpoint 0, as their zwave-js files ask for.
- The MultiSensor 6 waits 2 s for a report, as its zwave-js file says.
