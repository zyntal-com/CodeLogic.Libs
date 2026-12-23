// Writes a class for every product of zigbee-herdsman-converters:
//
//   npm install --ignore-scripts zigbee-herdsman-converters@<version>       in an empty folder
//   node CL.Domotics.Devices/tools/zigbee/clusters.cjs <that folder>
//   node CL.Domotics.Devices/tools/zigbee/probe.cjs <that folder> <probe.json>
//   node CL.Domotics.Devices/tools/zigbee/devices.cjs <that folder> <probe.json>
//
// Output: src/<Manufacturer>/<Device>/<Device>.zigbee.g.cs, Vendors.zigbee.g.cs, and the lists of all products of every protocol (lists.cjs). Files ending in .zigbee.g.cs
// are replaced every time. Never edit them: add to a product in files of your own next to it, with "partial void Customize()" for the settings and the Zigbee part.
"use strict";
const fs = require("node:fs"), path = require("node:path");
const { describe, isStandard } = require("./describe.cjs");
const { fail, hex, text, types } = require("./csharp.cjs");
const { identifier, brandOf, slug, writeLists, vendorsOf } = require("./lists.cjs");
const [folder, probed] = process.argv.slice(2);
const version = JSON.parse(fs.readFileSync(path.join(folder, "node_modules/zigbee-herdsman-converters/package.json"), "utf8")).version;
const src = path.join(__dirname, "../../src"), end = ".zigbee.g.cs";
const xml = (s) => String(s).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;").replace(/\s+/g, " ").trim();
const type = (t) => (types[t] ? `T.${types[t]}` : fail(`unknown type ${t}`));
const num = (n) => (Number.isInteger(n) ? String(n) : String(Number(n.toPrecision(10))));
const clean = (s) => String(s ?? "").replace(/\s+/g, " ").trim();
const sentence = (s) => { const c = clean(s); return c ? c.charAt(0).toUpperCase() + c.slice(1) : c; };

const zones = { contact: "StateNames.Door", occupancy: "StateNames.Motion", motion: "StateNames.Motion", presence: "StateNames.Motion", water_leak: "StateNames.Water", smoke: "StateNames.Smoke", carbon_monoxide: "StateNames.CarbonMonoxide", sos: '"emergency"' };
const reserved = new Set(["defined", "known", "iscomplete", "device", "isattached", "onattached", "find", "for", "add", "variant", "item", "getenumerator", "equals", "gethashcode", "gettype", "tostring", "memberwiseclone", "finalize", "customize"]);
const purposes = [[/^power_on_behavior|^power_outage_memory|^switch_power_outage/, "StateAfterPowerFailure"], [/^(occupancy_timeout|occupancy_time|keep_time|motion_timeout|fading_time|no_occupancy_since|presence_timeout|presence_keep_time)/, "MotionClearDelay"],
    [/^(motion_sensitivity|occupancy_sensitivity|presence_sensitivity|pir_sensitivity)/, "MotionSensitivity"], [/^(min_brightness|minimum_brightness|minimum_level|ballast_minimum_level)/, "MinimumBrightness"], [/^(max_brightness|maximum_brightness|maximum_level|ballast_maximum_level)/, "MaximumBrightness"],
    [/^(countdown|auto_off)/, "AutoOff"], [/_calibration$/, "Calibration"], [/^overload_protection/, "OverloadProtection"]];
const destructive = /(^|_)(factory|reset|restart|reboot|unbind|clear)/;

function address(p) {
    if (p.dp !== undefined) return `new TuyaDatapoint(${p.dp}, TuyaType.${["Raw", "Bool", "Number", "Text", "Enum", "Bitmap"][p.datatype]})`;
    return `new ZigbeeAttribute(${hex(p.cluster, 4)}, ${hex(p.id, 4)}, ${type(p.type)}${p.endpoint ? `, ${p.endpoint}` : ""})${p.manufacturer ? ` { Manufacturer = ${hex(p.manufacturer, 4)} }` : ""}`;
}
const known = (p) => p.dp !== undefined || (types[p.type] !== undefined && p.type < 1000);
const options = (o) => `new Dictionary<long, string> { ${Object.entries(o).map(([k, v]) => `[${k}] = ${text(sentence(String(v).replaceAll("_", " ")))}`).join(", ")} }`;
const stateName = (s) => (typeof s === "object" ? `StateNames.${s.known}` : text(s));

/** As the driver reads names: without zeros and spaces at the ends. */
const named = (s) => String(s).replace(/\0[^]*$/, "").trim();
/** The numbers that fit in a type, without the one for "no value". */
function limits(a) {
    if (a.dp !== undefined) return [[0, 0], [0, 1], [-2147483648, 2147483647], [0, 0], [0, 255], [0, 4294967295]][a.datatype];
    const t = a.type, size = t === 0x10 ? 0 : t === 0x30 ? 1 : t === 0x31 ? 2 : t >= 0x18 && t <= 0x1b ? t - 0x17 : t >= 0x20 && t <= 0x23 ? t - 0x1f : t >= 0x28 && t <= 0x2b ? t - 0x27 : null;
    return size === null ? null : size === 0 ? [0, 1] : t >= 0x28 && t <= 0x2b ? [-(2 ** (8 * size - 1)) + 1, 2 ** (8 * size - 1) - 1] : [0, 2 ** (8 * size) - 1];
}

/** What a device says about itself, as an expression for the list. */
function matches(fingerprints, models, priority) {
    const out = [], plain = new Map();
    const powers = { "Mains (single phase)": 1, "Mains (3 phase)": 2, Battery: 3, "DC Source": 4 };
    for (const raw of fingerprints ?? []) {
        const f = { ...raw, modelID: raw.modelID && named(raw.modelID), manufacturerName: raw.manufacturerName && named(raw.manufacturerName) };
        // Switches without a battery speak Green Power, which the library does not.
        if (/^GreenPower_/.test(f.modelID ?? "")) continue;
        const more = [];
        const add = (name, v) => { if (v !== undefined && v !== null) more.push(`${name} = ${v}`); };
        add("ManufacturerCode", f.manufacturerID !== undefined ? hex(f.manufacturerID, 4) : undefined);
        if (f.type) add("Kind", `NodeKind.${f.type}`);
        if (f.powerSource) add("PowerSource", powers[f.powerSource] ?? 0);
        add("ApplicationVersion", f.applicationVersion); add("StackVersion", f.stackVersion); add("HardwareVersion", f.hardwareVersion); add("ZclVersion", f.zclVersion);
        if (f.dateCode) add("DateCode", text(f.dateCode));
        if (f.softwareBuildID) add("SoftwareBuild", text(f.softwareBuildID));
        if (f.ieeeAddr) { const start = /^\^?(0x[0-9a-f]+)(\.\*\$?|\$)?$/i.exec(f.ieeeAddr); if (!start) { problems.push(`address ${f.ieeeAddr}`); continue; } add("AddressStart", text(start[1])); }
        if (f.endpoints) add("Endpoints", `[${f.endpoints.map((e) => { const m = []; if (e.profileID !== undefined) m.push(`ProfileId = ${hex(e.profileID, 4)}`); if (e.deviceID !== undefined) m.push(`DeviceId = ${hex(e.deviceID, 4)}`); if (e.inputClusters) m.push(`Inputs = [${e.inputClusters.map((c) => hex(c, 4)).join(", ")}]`); if (e.outputClusters) m.push(`Outputs = [${e.outputClusters.map((c) => hex(c, 4)).join(", ")}]`); return `new(${e.ID ?? 1})${m.length ? ` { ${m.join(", ")} }` : ""}`; }).join(", ")}]`);
        const p = (f.priority ?? 0) + priority;
        if (p !== 0) add("Priority", p);
        if (more.length === 0 && f.modelID && f.manufacturerName) { if (!plain.has(f.modelID)) plain.set(f.modelID, []); plain.get(f.modelID).push(f.manufacturerName); }
        else out.push(`new(${f.modelID ? text(f.modelID) : "null"}${f.manufacturerName ? `, ${text(f.manufacturerName)}` : ""})${more.length ? ` { ${more.join(", ")} }` : ""}`);
    }
    for (const [model, names] of plain) out.unshift(names.length === 1 ? `new(${text(model)}, ${text(names[0])})` : `.. ZigbeeMatch.Of(${text(model)}, ${names.map(text).join(", ")})`);
    const only = [...new Set((models ?? []).map(named))].filter((m) => m !== "" && !/^GreenPower_/.test(m));
    if (only.length > 0) out.push(only.length === 1 ? `ZigbeeMatch.Named(${text(only[0])})` : `.. ZigbeeMatch.AnyOf(${only.map(text).join(", ")})`);
    return out;
}

const problems = [];
function category(p, d) {
    const has = (n) => p.features.some((f) => f.name === n), parent = (n) => p.features.some((f) => f.parent === n);
    if (parent("climate")) return "Climate";
    if (parent("lock") || has("warning") || ["smoke", "gas", "carbon_monoxide", "alarm"].some(has)) return "Security";
    if (parent("cover")) return "Covers";
    if (parent("light")) return "Lighting";
    if (parent("switch")) return has("power") || has("energy") ? "Energy" : "Other";
    if (["temperature", "humidity", "occupancy", "presence", "contact", "water_leak", "illuminance", "soil_moisture", "vibration", "co2", "pm25", "pressure"].some(has)) return "Sensors";
    if (has("action")) return "Remotes";
    return has("energy") ? "Energy" : "Other";
}

function endpointsOf(p, d) {
    const names = Object.entries(p.endpoints).filter(([n]) => !["default", "system"].includes(n));
    const ids = names.map(([, i]) => i), all = {};
    if (names.length < 2) return all;
    const unique = new Set(ids).size === ids.length;
    // Only those that something is shown for: others have an endpoint just to be configured.
    const used = p.features.map((f) => f.endpointName).filter(Boolean);
    const list = unique ? names.filter(([n]) => used.includes(n)) : [...new Set(used)].map((n, i) => [n, i + 1]);
    for (const [n, i] of list) all[i] = /^l\d+$/.test(n) ? `Output ${n.slice(1)}` : /^\d+$/.test(n) ? `Output ${n}` : sentence(n.replaceAll("_", " "));
    return all;
}

function write(p, brand, cls, id) {
    const d = describe(p), name = `${vendorName(p.vendor)} ${clean(p.model)}`, uses = new Set(), part = [], keeps = new Map();
    const full = (a) => { if (a.dp !== undefined) uses.add("tuya"); else uses.add("type"); uses.add("devices"); return address(a); };
    // Numbers that usually mean "no value", and are a real one here.
    const keep = (a, values) => { const bad = { 0x20: 255, 0x21: 65535, 0x23: 4294967295, 0x28: -128, 0x29: -32768, 0x30: 255, 0x31: 65535 }[a.type]; if (a.dp === undefined && bad !== undefined && values.some((v) => Number(v) === bad)) { if (!keeps.has(a.cluster)) keeps.set(a.cluster, new Map()); keeps.get(a.cluster).set(a.id, a); } };

    // ── Settings ────────────────────────────────────────────────────────────
    const settings = [], names = new Set(), fields = [];
    for (const s of d.settings) {
        if (!known(s.place)) { d.missing.push(s.property); d.covered--; continue; }
        let n = identifier(s.property, "Setting");
        if (/^[\d_]/.test(n)) n = `Setting${n.replace(/^_/, "")}`;
        if (reserved.has(n.toLowerCase()) || n === `${cls}Settings`) n += "Setting";
        while (names.has(n.toLowerCase())) n += "B";
        names.add(n.toLowerCase());
        const more = [`Label = ${text(sentence(s.label) + (s.endpointName && !s.label.toLowerCase().includes(s.endpointName.toLowerCase()) ? ` (${s.endpointName})` : ""))}`];
        if (clean(s.description) && clean(s.description).toLowerCase() !== s.label.toLowerCase()) more.push(`Description = ${text(sentence(s.description))}`);
        const purpose = purposes.find(([r]) => r.test(s.name));
        if (purpose) more.push(purpose[1] === "Calibration" ? `Purpose = SettingPurpose.Calibration + ${text("." + s.name.replace(/_calibration$/, "").replace(/^local_/, ""))}` : `Purpose = SettingPurpose.${purpose[1]}`);
        if (s.options) {
            more.push(`Options = ${options(s.options)}`, "OnlyOptions = true");
            keep(s.place, Object.keys(s.options));
        } else if (!s.text) {
            // Some say more than their type can hold.
            const fits = limits(s.place);
            if (fits && s.min !== null) s.min = Math.min(fits[1], Math.max(fits[0], s.min));
            if (fits && s.max !== null) s.max = Math.min(fits[1], Math.max(fits[0], s.max));
            if (s.min !== null) more.push(`Min = ${s.min}`);
            if (s.max !== null) more.push(`Max = ${s.max}`);
            const one = s.factor === 1 ? "" : num(1 / s.factor), unit = [one, clean(s.unit)].filter(Boolean).join(" ");
            if (unit) more.push(`Unit = ${text(unit)}`);
            if (s.presets?.length) more.push(`Options = ${options(Object.fromEntries(s.presets.filter(([v]) => Number.isInteger(v))))}`);
            keep(s.place, [s.max, ...(s.presets ?? []).map(([v]) => v)]);
        }
        if (s.writeOnly) more.push("IsWriteOnly = true");
        if (destructive.test(s.name)) more.push("IsDestructive = true");
        settings.push(`        ${n} = Add(new DeviceSetting(nameof(${n}), ${full(s.place)})\n        {\n${more.map((m) => `            ${m},`).join("\n")}\n        });`);
        fields.push(`    /// <summary>${xml(sentence(s.label))}${s.endpointName ? ` (${xml(s.endpointName)})` : ""}.</summary>\n    public DeviceSetting ${n} { get; }`);
    }

    // ── The Zigbee part ─────────────────────────────────────────────────────
    const quirks = [], q = d.quirks, uses1 = (n) => p.features.some((f) => f.name === n);
    if (q.dimmer !== undefined) quirks.push(`IsDimmer = ${q.dimmer}`);
    if (q.coverInverted) quirks.push("IsCoverInverted = true");
    if (q.wholeBattery) quirks.push("IsBatteryWhole = true");
    const curve = (c) => (c === "3V_2100" ? "BatteryCurve.ButtonCell" : c === "3V_1500_2800" ? "BatteryCurve.LowVoltageCell" : `new BatteryCurve(${c.min - (c.vOffset ?? 0)}, ${c.max - (c.vOffset ?? 0)})`);
    if (q.curve && !d.battery) quirks.push(`Battery = ${curve(q.curve)}`);
    if (q.zone) quirks.push(`Zone = ${zones[q.zone] ?? text(require("./describe.cjs").camel(q.zone))}`);
    if (p.meta.disableDefaultResponse) quirks.push("NoAnswers = true");
    if (quirks.length) { part.push(`Quirks = new() { ${quirks.join(", ")} };`); uses.add("devices"); }
    if (p.timeFrom1970) part.push("TimeFrom1970 = true;");
    if (p.queryWhenAnnounced) part.push("QueryWhenAnnounced = true;");
    const isTuya = p.timeFrom1970 || p.queryWhenAnnounced;

    const at = (n) => (n ? `Endpoint = ${n}` : null), join = (l) => { const m = l.filter(Boolean); return m.length ? ` { ${m.join(", ")} }` : ""; };
    const reading = (state, label, r) => `new ZigbeeReading(${state}, ${text(label)}, ${full(r.place)})${join([r.unit ? `Unit = ${text(clean(r.unit))}` : null, r.divisor && r.divisor !== 1 ? `Divisor = ${num(r.divisor)}` : null, r.offset ? `Offset = ${num(r.offset)}` : null, r.options ? `Options = ${options(r.options)}` : null, at(r.endpoint)])}`;
    const sw = (s) => `new ZigbeeSwitch(${full(s.place)}${s.on !== 1 || s.off !== 0 || s.endpoint ? `, ${s.on}, ${s.off}` : ""}${s.endpoint ? `, ${s.endpoint}` : ""})`;
    for (const s of d.switches) part.push(`Add(${sw(s)});`);
    for (const x of d.dimmers) part.push(`Add(new ZigbeeDimmer(${sw(x.switch)}, ${full(x.place)}, ${x.max}));`);
    for (const c of d.covers) part.push(`Add(new ZigbeeCover(${c.position ? full(c.position) : "null"})${join([c.reported ? `Reported = ${full(c.reported)}` : null, c.command ? `Command = ${full(c.command)}` : null, c.command && c.open !== 0 ? `Open = ${c.open}` : null, c.command && c.close !== 2 ? `Close = ${c.close}` : null, c.command && c.stop !== 1 ? `Stop = ${c.stop ?? "null"}` : null, c.inverted ? "IsInverted = true" : null, at(c.endpoint)])});`);
    if (d.lock) part.push(`Add(new ZigbeeLock(${full(d.lock.place)}, ${d.lock.locked}, ${d.lock.unlocked}));`);
    if (d.thermostat) {
        const t = d.thermostat;
        part.push(`Add(new ZigbeeThermostat(${full(t.target)}, ${num(t.divisor)})${join([t.measured ? `Measured = ${reading("StateNames.Temperature", "Temperature", { ...t.measured, unit: "°C" })}` : null, t.min !== undefined ? `Min = ${num(t.min)}` : null, t.max !== undefined ? `Max = ${num(t.max)}` : null, t.mode ? `Mode = ${full(t.mode)}` : null, t.modes ? `Modes = ${options(t.modes)}` : null])});`);
    }
    if (d.battery && (d.battery.place || d.battery.low)) {
        const b = d.battery, level = b.place ? `new ZigbeeReading(StateNames.Battery, "Battery", ${full(b.place)})${b.divisor && b.divisor !== 1 ? ` { Divisor = ${num(b.divisor)} }` : ""}` : "null";
        const low = b.low ? `, new ZigbeeDetection(StateNames.BatteryLow, "Battery low", ${full(b.low.place)}, ${b.low.value})${b.low.inverted ? " { IsInverted = true }" : ""}` : "";
        const volts = b.curve ? curve(q.curve && typeof q.curve !== "string" ? q.curve : q.curve ?? { min: 2850, max: 3000 }) : null;
        part.push(`Add(new ZigbeeBattery(${level}${low})${volts ? ` { Curve = ${volts} }` : ""});`);
    }
    const shownStates = new Set();
    for (const r of d.readings) {
        if (!known(r.place)) { d.missing.push(r.property); d.covered--; continue; }
        let state = stateName(r.state);
        if (r.name === "voltage" && clean(r.unit) === "mV") state = '"batteryVoltage"';
        const key = `${state}/${r.endpoint}`;
        if (shownStates.has(key)) continue;
        shownStates.add(key);
        keep(r.place, Object.keys(r.options ?? {}));
        part.push(`Add(${reading(state, sentence(r.label), r)});`);
    }
    for (const x of d.detections) {
        if (!known(x.place)) { d.missing.push(x.property); d.covered--; continue; }
        const key = `${stateName(x.state)}/${x.endpoint}`;
        if (shownStates.has(key)) continue;
        shownStates.add(key);
        part.push(`Add(new ZigbeeDetection(${stateName(x.state)}, ${text(x.name === "contact" ? "Door" : sentence(x.label))}, ${full(x.place)}${x.value !== 1 ? `, ${x.value}` : ""})${join([x.inverted ? "IsInverted = true" : null, at(x.endpoint)])});`);
    }

    // Buttons: of one attribute or data point there can be several, by its value.
    const buttons = new Map();
    for (const b of d.buttons) {
        if (!known(b.place)) continue;
        const by = new Map();
        for (const [raw, what] of Object.entries(b.map)) { const n = what.button ?? b.button; if (!by.has(n)) by.set(n, []); by.get(n).push([raw, what]); if (!buttons.has(n)) buttons.set(n, what.button !== null || !what.label || /\d/.test(what.label) || what.label.length > 24 ? null : what.label); }
        const place = b.place.dp !== undefined ? b.place : { ...b.place, endpoint: b.place.endpoint };
        for (const [n, list] of by) part.push(`Add(new ZigbeeButtonSource(${full(place)}, new Dictionary<long, (ButtonAction, int)> { ${list.map(([raw, w]) => `[${raw}] = (ButtonAction.${w.action}, ${w.presses})`).join(", ")} }, ${n}));`);
    }

    const reports = new Map();
    for (const r of p.reports) if (!isStandard(r) && r.type !== undefined && types[r.type] && [...d.readings, ...d.detections, ...d.settings].some((x) => x.place.cluster === r.cluster && x.place.id === r.id)) reports.set(`${r.cluster}/${r.id}/${r.endpoint}`, r);
    const several = new Set(p.reports.map((r) => r.endpoint)).size > 1;
    for (const r of reports.values()) part.push(`Add(new ZigbeeReport(${full({ ...r, endpoint: several ? r.endpoint : 0 })}, ${Math.min(65535, r.min ?? 0)}, ${Math.min(65535, r.max ?? 3600)}${r.change ? `, ${num(r.change)}` : ""}));`);
    // What the driver does itself, what tells the time, and what was only written back is left out.
    const setups = new Map();
    for (const s of p.setup) if (![0x0a, 0x0500, 0x0702, 0x0b04, 0x20].includes(s.cluster) && types[s.type] && ["number", "boolean"].includes(typeof s.value) && !(s.value > 8e8)) setups.set(`${s.cluster}/${s.id}/${s.endpoint}`, s);
    for (const s of setups.values()) part.push(`Add(new ZigbeeSetup(${full({ ...s, endpoint: s.endpoint === 1 ? 0 : s.endpoint })}, ${s.value}));`);
    for (const [cluster, all] of keeps) { part.unshift(`Add(new ZclCluster(${hex(cluster, 4)}, ${text(clusterNames[cluster] ?? hex(cluster, 4))}) { Attributes = [${[...all.values()].map((a) => `new(${hex(a.id, 4)}, ${text(hex(a.id, 4))}, ${type(a.type)}) { HasNoInvalid = true }`).join(", ")}] });`); uses.add("zcl"); }
    if (part.some((l) => l.includes("T.")) || settings.some((l) => l.includes("T."))) uses.add("type");

    // ── The file ────────────────────────────────────────────────────────────
    const info = [`Id = ${text(id)};`, `Vendor = Vendors.${vendors.get(p.vendor)};`, `Name = ${text(clean(p.model))};`, `Description = ${text(clean(p.description))};`, `Category = DeviceCategory.${category(p, d)};`];
    const also = [...new Set((p.whiteLabel ?? []).filter((w) => !w.fingerprint).map((w) => clean(`${w.vendor ?? p.vendor} ${w.model}`)))];
    if (also.length) info.push(`AlsoSoldAs = [${also.map(text).join(", ")}];`);
    const endpoints = endpointsOf(p, d);
    if (Object.keys(endpoints).length > 1) info.push(`Endpoints = new Dictionary<int, string> { ${Object.entries(endpoints).map(([k, v]) => `[${k}] = ${text(v)}`).join(", ")} };`);
    if (buttons.size > 0 && !p.actions.some((c) => [5, 6, 8, 0x0102, 0x0300].includes(c))) info.push(`Buttons = [${[...buttons].sort((a, b) => a[0] - b[0]).map(([n, l]) => `new(${n}, ${text(l ? sentence(l) : buttons.size > 1 ? `Button ${n}` : "Button")})`).join(", ")}];`);
    const missing = [...new Set(d.missing)];
    if (missing.length) info.push(`Notes = [${text(`Zigbee2MQTT can do more with it than this library: ${missing.slice(0, 40).join(", ")}${missing.length > 40 ? " and more" : ""}.`)}];`);
    info.push(`Source = Sources.ZigbeeHerdsman(${text(`${p.file}.ts`)});`, "Status = DeviceClassStatus.Generated;");

    const protocols = part.length > 0 ? `\n    /// <inheritdoc/>\n    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new ${cls}Zigbee()];\n` : "";
    const own = settings.length > 0 ? `\n    /// <inheritdoc/>\n    public override ${cls}Settings Settings { get; } = new();\n` : "";
    const list = matches(p.fingerprint, p.zigbeeModel, 0);
    if (list.length === 0) return null;
    let s = `/// <summary>${xml(name)}: ${xml(clean(p.description))}.</summary>
public partial class ${cls} : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new(${text(id)}, ${text(name)}, () => new ${cls}(),
        new ZigbeeConnection([${list.join(", ")}]));

    /// <inheritdoc/>
    public override ${cls}Info Info { get; } = new();
${own}${protocols}}

/// <summary>What the ${xml(name)} is.</summary>
public partial class ${cls}Info : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public ${cls}Info()
    {
${info.map((i) => `        ${i}`).join("\n")}
    }
}
`;
    if (settings.length) s += `
/// <summary>The settings of the ${xml(name)}.</summary>
public partial class ${cls}Settings : DeviceSettings
{
    /// <summary>Creates the settings.</summary>
    public ${cls}Settings()
    {
${settings.join("\n")}
        Customize();
    }

    /// <summary>Adds settings that the generator does not know.</summary>
    partial void Customize();

${fields.join("\n\n")}
}
`;
    if (part.length) s += `
/// <summary>What only Zigbee needs to know about the ${xml(name)}.</summary>
public partial class ${cls}Zigbee : ${isTuya ? "TuyaPart" : "ZigbeePart"}
{
    /// <summary>Describes it.</summary>
    public ${cls}Zigbee()
    {
${part.map((l) => `        ${l}`).join("\n")}
        Customize();
    }

    /// <summary>Adds what the generator does not know.</summary>
    partial void Customize();
}
`;
    if (isTuya) uses.add("tuya");
    return { code: s, uses, missing, d };
}

function file(brand, source, body, uses) {
    const using = ["using CL.Domotics.Protocols.Zigbee.Devices;"];
    if (uses.has("zcl")) using.push("using CL.Domotics.Protocols.Zigbee.Zcl;");
    if (/NodeKind\./.test(body)) using.push("using CL.Domotics.Protocols.Zigbee.Zdo;");
    if (uses.has("tuya") && brand !== "Tuya") using.unshift("using CL.Domotics.Devices.Tuya;");
    if (/\bT\./.test(body)) using.push("using T = CL.Domotics.Protocols.Zigbee.Zcl.ZclType;");
    return `// <auto-generated>
// From zigbee-herdsman-converters ${version}, src/devices/${source}.ts. Copyright (c) 2018 Koen Kanters, MIT license (see THIRD-PARTY-NOTICES.md).
// Written by tools/zigbee/devices.cjs. Add to it in files of your own next to it.
// </auto-generated>
#nullable enable
${using.join("\n")}

namespace CL.Domotics.Devices.${brand};

${body}`;
}

// ── All of them ─────────────────────────────────────────────────────────────

const all = JSON.parse(fs.readFileSync(probed, "utf8"));
const { Zcl } = require(path.resolve(folder, "node_modules/zigbee-herdsman"));
const clusterNames = Object.fromEntries(Object.values(Zcl.Clusters).map((c) => [c.ID, c.name]));
const { vendors, vendorName, brands } = vendorsOf([...new Set(all.flatMap((p) => [p.vendor, ...(p.whiteLabel ?? []).filter((w) => w.fingerprint).map((w) => w.vendor ?? p.vendor)]))]);
const written = new Map(), usedClasses = new Map(), usedIds = new Set();
// Names and IDs of classes that somebody wrote, or that another generator made.
for (const brand of fs.readdirSync(src, { withFileTypes: true }).filter((x) => x.isDirectory()))
    for (const cls of fs.readdirSync(path.join(src, brand.name), { withFileTypes: true }).filter((x) => x.isDirectory()))
        for (const f of fs.readdirSync(path.join(src, brand.name, cls.name)).filter((f) => f.endsWith(".cs") && !f.endsWith(end))) {
            const code = fs.readFileSync(path.join(src, brand.name, cls.name, f), "utf8");
            if (!code.includes("DeviceEntry Entry")) continue;
            if (!usedClasses.has(brand.name)) usedClasses.set(brand.name, new Set());
            usedClasses.get(brand.name).add(cls.name.toLowerCase());
            const id = /Entry \{ get; \} = new\("([^"]+)"/.exec(code);
            if (id) usedIds.add(id[1]);
        }
function classFor(brand, model) {
    if (!usedClasses.has(brand)) usedClasses.set(brand, new Set());
    const used = usedClasses.get(brand);
    let n = identifier(model, "Device").slice(0, 48).replace(/_+$/, "");
    if (/^[\d_]/.test(n) || n.toLowerCase() === brand.toLowerCase() || ["device", "views", "shared"].includes(n.toLowerCase())) n = `Model${n.replace(/^_/, "")}`;
    let name = n;
    for (let i = 2; used.has(name.toLowerCase()); i++) name = `${n}_${i}`;
    // The other classes of one must not have the name of another one: "XInfo", "XSettings".
    used.add(name.toLowerCase());
    return name;
}
function idFor(brand, model) { const base = `${slug(brand)}/${slug(model) || "device"}`; let id = base; for (let i = 2; usedIds.has(id); i++) id = `${base}-${i}`; usedIds.add(id); return id; }
/** Another name only counts for what is this product anyway: when it does not say the model, it is that of the product. */
function within(p, f) {
    if (f.modelID) return [f];
    const own = (p.fingerprint ?? []).filter((o) => o.modelID && (!f.manufacturerName || !o.manufacturerName || o.manufacturerName === f.manufacturerName)).map((o) => o.modelID);
    return [...new Set([...own, ...(p.zigbeeModel ?? [])])].map((modelID) => ({ ...f, modelID }));
}
const compile = { products: 0, labels: 0, complete: 0, covered: 0, total: 0, none: [] };
for (const p of all) {
    const brand = brands.get(p.vendor), cls = classFor(brand, p.model), id = idFor(brand, p.model);
    const w = write(p, brand, cls, id);
    if (!w) { usedClasses.get(brand).delete(cls.toLowerCase()); usedIds.delete(id); compile.none.push(`${p.file}:${p.model}`); continue; }
    written.set(path.join(src, brand, cls, cls + end), file(brand, p.file, w.code, w.uses));
    compile.products++; compile.covered += w.d.covered; compile.total += w.d.total; if (w.missing.length === 0) compile.complete++;
    for (const l of (p.whiteLabel ?? []).filter((l) => l.fingerprint)) {
        // The same product under another name: only what it is called is different.
        const vendor = l.vendor ?? p.vendor, other = brands.get(vendor), own = classFor(other, l.model), ownId = idFor(other, l.model), name = `${vendorName(vendor)} ${clean(l.model)}`;
        const parent = other === brand ? cls : `${brand}.${cls}`;
        const list = matches(l.fingerprint.flatMap((f) => within(p, f)), [], 1000);
        if (list.length === 0) continue;
        written.set(path.join(src, other, own, own + end), file(other, p.file, `/// <summary>${xml(name)}: the same as the ${xml(`${vendorName(p.vendor)} ${clean(p.model)}`)}.</summary>
public partial class ${own} : ${parent}
{
    /// <summary>The product in the catalogue.</summary>
    public static new DeviceEntry Entry { get; } = new(${text(ownId)}, ${text(name)}, () => new ${own}(),
        new ZigbeeConnection([${list.join(", ")}]));

    /// <inheritdoc/>
    public override ${own}Info Info { get; } = new();
}

/// <summary>What the ${xml(name)} is.</summary>
public partial class ${own}Info : ${parent}Info
{
    /// <summary>Fills it in.</summary>
    public ${own}Info()
    {
        Id = ${text(ownId)};
        Vendor = Vendors.${vendors.get(vendor)};
        Name = ${text(clean(l.model))};
        Description = ${text(clean(l.description ?? p.description))};
        AlsoSoldAs = [${text(`${vendorName(p.vendor)} ${clean(p.model)}`)}];
    }
}
`, new Set()));
        compile.labels++;
    }
}
for (const old of fs.readdirSync(src, { recursive: true }).map(String).filter((f) => f.endsWith(end) && f.includes(path.sep)).map((f) => path.join(src, f))) if (!written.has(old)) { fs.unlinkSync(old); if (fs.readdirSync(path.dirname(old)).length === 0) fs.rmdirSync(path.dirname(old)); }
for (const [f, code] of written) { if (fs.existsSync(f) && fs.readFileSync(f, "utf8").replaceAll("\r\n", "\n") === code) continue; fs.mkdirSync(path.dirname(f), { recursive: true }); fs.writeFileSync(f, code); }
writeLists();
console.log(`zigbee-herdsman-converters ${version}: ${compile.products} products and ${compile.labels} more under other names; ${compile.complete} complete; ${(100 * compile.covered / compile.total).toFixed(1)} % of ${compile.total} features`);
if (compile.none.length) console.log(`without anything to recognise them by: ${compile.none.join(", ")}`);
if (problems.length) console.log(problems.join("\n"));
