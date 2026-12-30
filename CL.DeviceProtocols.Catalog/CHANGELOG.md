# Changelog

## 5.0

- Replaces `CodeLogic.ZWave.Devices`.

- CodeLogic.DeviceProtocols.Catalog provides product definitions, settings and manufacturer fixes. Call UseCatalog() before startup.

- Group settings for each Zigbee and Z-Wave product by its sensors and controls.

- First version: `UseCatalog()` and a class for each of 8,316 products of 963 brands, for Z-Wave (2,375) and Zigbee (5,941).
- **5,659 Zigbee classes from zigbee-herdsman-converters** 26.146.0, and 282 more from SmartThings, ZHA and deCONZ. `Info.Source` says which,
  and `Info.Notes` what is missing.
- What Tuya, Xiaomi and Aqara, IKEA, Philips Hue and Legrand do in their own way with Zigbee.
- ConBee and ZiGate are no longer in the list of sticks: CL.DeviceProtocols cannot talk to them.
- **2,369 classes made from the zwave-js device database** (15.34.1): 18,209 settings with the firmware they are for, manuals,
  instructions for including, excluding and resetting, names of buttons and endpoints, association groups, and the fixes of 315 devices.
  `tools/Generate.cs` makes them again from a newer version.
- **Six written by hand:** Aeotec MultiSensor 6, Danfoss LC-13, Everspring AC301 and AN179, Telldus TZWP-102 and Wintop Mini Keypad
  RFID.
- Venetian blinds with Fibaro's Roller Shutter 2 and 3: the function `setTilt`.
- Reads the firmware from Aeotec's Windows updaters.
- Sigma PS9EP, Fibaro FGS-223 and MTLC ZWN-RSM2 get their lifeline with endpoint 0, as their zwave-js files ask for.
- The MultiSensor 6 waits 2 s for a report, as its zwave-js file says.
