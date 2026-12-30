# DeviceProtocols demo

A small home of its own on top of `CodeLogic.DeviceProtocols` and `CodeLogic.DeviceProtocols.Catalog`: every device of every protocol in one place, guides, rules and the map of the network.

```
dotnet run -c Release                      # your own house: the page helps you to add your stick
dotnet run -c Release -- --simulate        # a simulated house, no stick needed
```

Then open <http://localhost:5080>. `--urls http://localhost:5081` takes another port and `--data <folder>` another place for settings, names and rules.

**There is no login.** It listens on this computer only. With `--urls http://0.0.0.0:5080` everyone in your network can open the doors.

## What is in it

| Page | What it does |
|---|---|
| Home | The house as it is now: rooms with their light on, who is there, what is open. Below it every room with its devices. |
| Devices | All devices of all protocols, with badges for type, status and power. Filter with the chips, sort with the columns. *Read again* asks all of them, those on the mains or those on a battery what they are, with live progress. |
| A device | A guide: what to do next, then "What do you want to do?". Guides run in the page. Settings and details are folded away. |
| Rules | When, if, then, else. Conditions can be grouped, steps can ask again. "Is it so now?" and "Try it" work before saving. |
| Mesh | Who passes on messages for whom, weak spots, tests and repair. |
| Activity | What happens, the log, and what the radio sends and hears. |
| Settings | Protocols: for Z-Wave and Zigbee each a page with its controller, mesh, devices and options. Also rooms and appearance. |

The page of a device that can control others has **Controls**: which ones follow it by radio, without a rule. In the simulated house it is
the Hall light. Identify and firmware update show up for real devices that can do it.

## Adding a controller

Settings, Protocols, *Add a controller*. It finds the stick by its USB IDs, asks it what it is without changing anything, and takes over a network that is on it already. The keys of that network can be a file or a text from the PC Controller, zwave-js-ui or Home Assistant. The guide is part of the library (`library.Guides.Start("addNetwork")`), so every application has it.

## Without a stick

The simulated house has two networks: one plays Z-Wave and one plays Zigbee. Nothing in the app depends on one of them. Where a guide waits for you to press something, a button for it is on the page.

## How it is made

| Folder | |
|---|---|
| `Api/` | The web API and the live feed. Only types of `CL.DeviceProtocols` are used, never of one protocol. |
| `Rules/` | The rules: model, engine, storage. Tested in `tests/DeviceProtocols.Tests/Common/RuleTests.cs`. |
| `Simulation/` | A made-up protocol, also an example of what a new one has to bring along. |
| `wwwroot/` | The page: plain JavaScript modules without a build step, Bootstrap 6.0.0-alpha.2, Bootstrap Icons and the font Barlow, all included. |

The app serves the copy of `wwwroot` next to the program, so build again after a change of the page. Requests that change something need the header `X-DeviceProtocols: 1`; that keeps other web pages from switching your lights.
