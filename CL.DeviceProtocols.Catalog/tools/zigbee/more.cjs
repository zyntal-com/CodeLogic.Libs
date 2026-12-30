// Writes classes for Zigbee products that zigbee-herdsman-converters does not have, from three other open sources:
//
//   node CL.DeviceProtocols.Catalog/tools/zigbee/more.cjs <probe.json> <SmartThingsEdgeDrivers> <deconz-rest-plugin> <zha.json>
//
// zha.json comes from quirks.py. Run it after devices.cjs. These products follow the standard, so the library runs them without a class; the class says what they are. When their
// source has something special for one that is not here, that is in its notes. Output: src/<Manufacturer>/<Device>/<Device>.more.g.cs and Vendors.more.g.cs.
"use strict";
const fs = require("node:fs"), path = require("node:path");
const { text } = require("./csharp.cjs");
const { brandOf, namesOf, vendorsOf, writeLists } = require("./lists.cjs");
const [probed, smartThings, deconz, zha] = process.argv.slice(2);
const src = path.join(__dirname, "../../src"), end = ".more.g.cs";
const clean = (s) => String(s ?? "").replace(/\0[^]*$/, "").replace(/\s+/g, " ").trim(), low = (s) => clean(s).toLowerCase();
const xml = (s) => clean(s).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
const walk = (d, f) => fs.readdirSync(d, { withFileTypes: true }).flatMap((e) => (e.isDirectory() ? walk(path.join(d, e.name), f) : f(e.name) ? [path.join(d, e.name)] : []));

const there = JSON.parse(fs.readFileSync(probed, "utf8"));
const models = new Set(there.flatMap((p) => p.zigbeeModel ?? []).map(low)), pairs = new Set(there.flatMap((p) => p.fingerprint ?? []).map((f) => `${low(f.modelID)}|${low(f.manufacturerName)}`));
const shared = (model) => /^ts\d+[a-z]?$/i.test(clean(model)); // the same few models in all of Tuya's devices
const seen = new Set();
function isNew(model, manufacturer) {
    if (!clean(model) || models.has(low(model)) || (shared(model) && !clean(manufacturer))) return false;
    const pair = `${low(model)}|${low(manufacturer)}`;
    // The first devices of Tuya: everything they do is in data points of their own.
    if (/^_TYST11_/i.test(clean(manufacturer))) return false;
    if (pairs.has(pair) || seen.has(pair) || (!shared(model) && [...pairs].some((p) => p.startsWith(`${low(model)}|`)))) return false;
    seen.add(pair);
    return true;
}
const found = [];

// ── SmartThings ─────────────────────────────────────────────────────────────

const kinds = [[/valve/, "Climate", null], [/button|remote/, "Remotes", null], [/lock/, "Security", null], [/bulb|light|on-off-level|level|dimmer|rgb|color/, "Lighting", true], [/power|energy|plug|outlet/, "Energy", false], [/switch|wallhero|relay/, "Other", false], [/window|shade|curtain|blind|projector/, "Covers", null],
    [/thermostat|heater|fan|valve/, "Climate", null], [/smoke|carbon-monoxide|siren|alarm/, "Security", null], [/contact|motion|humidity|temp|water|presence|air-quality|illuminance|sound|sensor/, "Sensors", null]];
for (const f of walk(path.join(smartThings, "drivers/SmartThings"), (x) => x === "fingerprints.yml").filter((f) => /zigbee-/.test(f))) {
    const folder = path.dirname(f), code = fs.existsSync(path.join(folder, "src")) ? walk(path.join(folder, "src"), (x) => x.endsWith(".lua") && x !== "test").filter((x) => !/[\\/]test[\\/]/.test(x)).map((x) => fs.readFileSync(x, "utf8")).join("\n") : "";
    for (const block of fs.readFileSync(f, "utf8").split(/\n\s*- id:/).slice(1)) {
        const get = (k) => { const m = new RegExp(`\\n[ \\t]*${k}:[ \\t]*(?:"([^"]*)"|([^\\n#]*))`).exec(block); return clean(m?.[1] ?? m?.[2]); };
        const [model, manufacturer, label, profile] = [get("model"), get("manufacturer"), get("deviceLabel"), get("deviceProfileName")];
        if (!isNew(model, manufacturer)) continue;
        const kind = kinds.find(([r]) => r.test(profile));
        // Without a maker the first word of its name says it; those with this form of model are all from one.
        const vendor = /^E2\d\d-K/.test(model) ? "eZEX" : manufacturer && manufacturer !== "None" && !/^_T/.test(manufacturer) ? manufacturer : /^_T/.test(manufacturer) ? "Tuya" : label.split(" ")[0];
        found.push({ model, manufacturer, vendor, name: shared(model) ? `${model} ${manufacturer}` : model, description: label.replace(/ 1( ?\([^)]*\))?$/, "$1"), category: kind?.[1] ?? "Other", dimmer: kind?.[2] ?? null,
            special: code.includes(`"${model}"`) ? "SmartThings" : null, source: `Sources.SmartThings(${text(path.relative(smartThings, f).replaceAll("\\", "/"))})` });
    }
}

// ── deCONZ ──────────────────────────────────────────────────────────────────

const constants = { $MF_PHILIPS: "Philips", $MF_SIGNIFY: "Signify Netherlands B.V.", $MF_IKEA: "IKEA of Sweden", $MF_LUMI: "LUMI", $MF_OSRAM: "OSRAM", $MF_LEDVANCE: "LEDVANCE", $MF_HEIMAN: "Heiman", $MF_BOSCH: "Bosch", $MF_DEVELCO: "Develco Products A/S", $MF_TUYA: null };
for (const f of walk(path.join(deconz, "devices"), (x) => x.endsWith(".json"))) {
    let j;
    try { j = JSON.parse(fs.readFileSync(f, "utf8")); } catch { continue; }
    if (j.schema !== "devcap1.schema.json") continue;
    const items = j.subdevices.flatMap((s) => s.items), own = items.some((i) => ["read", "write", "parse"].some((k) => i[k] && (i[k].fn === "tuya" || i[k].script || (i[k].mf && !i.name.startsWith("attr/")))));
    const types = JSON.stringify(j.subdevices.map((s) => s.type));
    const category = /THERMOSTAT/.test(types) ? "Climate" : /WINDOW/.test(types) ? "Covers" : /LIGHT/.test(types) ? "Lighting" : /SWITCH/.test(types) ? "Remotes" : /FIRE|CARBON|ALARM|LOCK/.test(types) ? "Security" : /PLUG|SMART|OUTPUT/.test(types) ? "Energy" : /SENSOR/.test(types) ? "Sensors" : "Other";
    [].concat(j.modelid).forEach((m, i) => {
        const raw = [].concat(j.manufacturername), manufacturer = raw[i] ?? raw[0], real = manufacturer in constants ? constants[manufacturer] : manufacturer?.startsWith("$") ? null : manufacturer;
        // Those with data points of their own can do nothing without knowing them.
        if (low(m) === "ts0601" || items.some((i) => i.parse?.fn === "tuya") || !isNew(m, real)) return;
        found.push({ model: clean(m), manufacturer: real, vendor: clean(j.vendor) || brandOf(real ?? "Unknown"), name: shared(m) ? `${clean(m)} ${real}` : clean(m), description: clean(j.product), category, dimmer: category === "Lighting" ? (/DIMMABLE|COLOR/.test(types) ? true : null) : category === "Energy" ? false : null,
            special: own ? "deCONZ" : null, source: `Sources.Deconz(${text(path.relative(deconz, f).replaceAll("\\", "/"))})` });
    });
}

// ── ZHA ─────────────────────────────────────────────────────────────────────

for (const q of JSON.parse(fs.readFileSync(zha, "utf8"))) {
    if (low(q.model) === "ts0601" || Object.keys(q.dps ?? {}).length > 0 || !isNew(q.model, q.manufacturer)) continue;
    const said = q.name[1] ? clean(q.name[1]) : clean(q.doc.filter((d) => d && !/^(Custom|Implementation|A quirk)/i.test(d)).at(-1)).replace(/\.$/, "").replace(/ (custom )?(device|quirk)( implementation)?$/i, "");
    const file = q.file.replace(/\\/g, "/"), what = `${file} ${said}`.toLowerCase();
    const category = /trv|thermostat/.test(what) ? "Climate" : /light|cct|bulb|dimm|led/.test(what) ? "Lighting" : /remote|button|ts004/.test(what) ? "Remotes" : /cover|blind|ts130/.test(what) ? "Covers" : /plug|outlet|metering/.test(what) ? "Energy" : /smoke|alarm|siren|cooktop|lock/.test(what) ? "Security" : /motion|temp|flood|magnet|vibration|distance|sensor|contact|water/.test(what) ? "Sensors" : "Other";
    const tuya = /^_T/.test(clean(q.manufacturer));
    found.push({ model: clean(q.model), manufacturer: clean(q.manufacturer) || null, vendor: clean(q.name[0]) || (tuya ? "Tuya" : clean(q.manufacturer) || brandOf(file.split("/")[0])), name: tuya ? `${clean(q.model)} ${clean(q.manufacturer)}` : clean(q.model), description: said && !/^(Handle|Replace|Fix|Add)/.test(said) ? said : `Device of ${tuya ? "Tuya" : clean(q.manufacturer) || brandOf(file.split("/")[0])}`, category, dimmer: null,
        special: "ZHA", source: `Sources.Zha(${text(`zhaquirks/${file}`)})` });
}

// ── The files ───────────────────────────────────────────────────────────────

const aliases = { "Centralite Systems": "Centralite", "CentraLite Systems": "Centralite", CentraLite: "Centralite", "frient A/S": "Frient", LDS: "LEDVANCE", "Signify Netherlands B.V.": "Philips", DAWON_DNS: "Dawon DNS", "Sinope Technologies": "Sinopé", "_TZ": "Tuya" };
for (const p of found) p.vendor = aliases[p.vendor] ?? p.vendor;
const { vendors, vendorName, brands } = vendorsOf([...new Set(found.map((p) => p.vendor))], "Vendors.more.g.cs", ["Vendors.g.cs", "Vendors.zigbee.g.cs"]);
const { classFor, idFor } = namesOf([end]), written = new Map(), counts = {};
for (const p of found) {
    const brand = brands.get(p.vendor), cls = classFor(brand, p.name), id = idFor(brand, p.name), name = `${vendorName(p.vendor)} ${p.name}`;
    const what = p.source.slice(8, p.source.indexOf("(")), license = what === "Deconz" ? "BSD-3-Clause" : "Apache-2.0";
    counts[what] = (counts[what] ?? 0) + 1;
    written.set(path.join(src, brand, cls, cls + end), `// <auto-generated>
// From ${{ SmartThings: "SmartThings Edge Drivers. Copyright SmartThings, Inc.", Deconz: "the deCONZ REST plugin. Copyright (c) dresden elektronik ingenieurtechnik gmbh", Zha: "ZHA Device Handlers. Copyright the authors of zigpy" }[what]}, ${license} license (see THIRD-PARTY-NOTICES.md).
// Written by tools/zigbee/more.cjs. Add to it in files of your own next to it.
// </auto-generated>
#nullable enable
using CL.DeviceProtocols.Protocols.Zigbee.Devices;

namespace CL.DeviceProtocols.Catalog.${brand};

/// <summary>${xml(name)}: ${xml(p.description)}.</summary>
public partial class ${cls} : Device
{
    /// <summary>The product in the catalogue.</summary>
    public static DeviceEntry Entry { get; } = new(${text(id)}, ${text(name)}, () => new ${cls}(),
        new ZigbeeConnection([${p.manufacturer && shared(p.model) ? `new(${text(p.model)}, ${text(p.manufacturer)})` : `ZigbeeMatch.Named(${text(p.model)})`}]));

    /// <inheritdoc/>
    public override ${cls}Info Info { get; } = new();
${p.dimmer === null ? "" : `
    /// <inheritdoc/>
    public override IReadOnlyList<ProtocolPart> Protocols { get; } = [new ZigbeePart { Quirks = new() { IsDimmer = ${p.dimmer} } }];
`}}

/// <summary>What the ${xml(name)} is.</summary>
public partial class ${cls}Info : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public ${cls}Info()
    {
        Id = ${text(id)};
        Vendor = Vendors.${vendors.get(p.vendor)};
        Name = ${text(p.name)};
        Description = ${text(p.description)};
        Category = DeviceCategory.${p.category};
${p.special ? `        Notes = [${text(`${p.special} has something special for it that is not here: what follows the Zigbee standard works.`)}];\n` : ""}        Source = ${p.source};
        Status = DeviceClassStatus.Generated;
    }
}
`);
}
for (const old of walk(src, (x) => x.endsWith(end) && x !== "Vendors.more.g.cs")) if (!written.has(old)) { fs.unlinkSync(old); if (fs.readdirSync(path.dirname(old)).length === 0) fs.rmdirSync(path.dirname(old)); }
for (const [f, code] of written) { fs.mkdirSync(path.dirname(f), { recursive: true }); fs.writeFileSync(f, code); }
writeLists();
console.log(`${written.size} products: ${Object.entries(counts).map(([k, n]) => `${n} from ${k}`).join(", ")}`);
console.log(found.filter((_, i) => i % Math.ceil(found.length / 45) === 0).map((p) => `${p.vendor} | ${p.name} | ${p.description} | ${p.category}${p.special ? ` | ${p.special}` : ""}`).join("\n"));
