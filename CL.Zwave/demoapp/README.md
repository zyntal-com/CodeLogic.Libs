# CL.Zwave demo

Shows every node of a Z-Wave network in a browser, using the device files in `../devices`:
- the views of each node's `.app.json`;
- the generic view for nodes without one.

Values update live through Server-Sent Events.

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
