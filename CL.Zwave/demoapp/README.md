# CL.Zwave demo

Shows every node of a Z-Wave network in a browser, using the device files in `../devices`:
- the views of each node's `.app.json`;
- the generic view for nodes without one.

Values update live through Server-Sent Events. The page also has:
- **a live log** at the bottom: every controller log line down to the raw serial frames (Trace), with a level filter,
  text filter, "only the open node" and pause;
- **an activity feed** per node: value changes, notifications and feature events since the page opened;
- **a scan panel** on credential slot widgets: shows the tag or code the keypad just read, whether a slot already
  holds it, and a button to store it in the first free slot.
- **guided learning** for credential slots (the Wintop Mini Keypad RFID): pick a slot, scan the tag (Home + swipe),
  store it (sent at the keypad's next wake-up, Home 1 Enter, and read back to check), then test it with a normal
  swipe. The test passes when the keypad's Access Control event names the slot.

- **optimized settings** on every device page that has recommendations in its device file: what each setting is now,
  the optimized value and why. **Load optimized settings** writes the ones that differ, and **Read current values**
  reads them (sleeping devices answer at their next wake-up). Parameter cards show the optimized value with a
  **Use** button.
- **a serial monitor** (top menu): every frame on the wire and every decoded node command, live, with filters per
  kind and node, a text filter and the raw bytes. The demo's config turns on `serialLog`, so the same lines go to
  `CodeLogic/Libraries/CL.Zwave/logs/zwave-serial-default.log`.

The page uses Bootstrap 6 (alpha), served from `wwwroot/lib/bootstrap` (MIT, see its LICENSE): no CDN.

```bash
dotnet run --project CL.Zwave/demoapp -- --port COM3 --urls http://localhost:5080
```

- **First run:** writes `CodeLogic/Libraries/CL.Zwave/config.zwave.json` next to the program, with:
  - `deviceFolders: ["devices"]` (the collection, copied to the output);
  - one controller on `--port`;
  - `interviewOnStart: false`.

  To use an existing network, put its keys in `CodeLogic/Libraries/CL.Zwave/data/Default/keys.json` before the first
  start.
- **Read-only by default:** value writes and feature actions (such as learning a keypad tag) are refused. Start with
  `--allow-writes` to send them.
- **The controller still talks to the network while read-only.** Without an interview it only reads its identity and
  the network cache. Interviews (`interviewOnStart: true`) also write lifeline associations and the wake-up
  destination.
