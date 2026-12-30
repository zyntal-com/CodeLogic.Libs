// Finds out what every product of zigbee-herdsman-converters does, by running its converters against a device that only writes down what it is told:
//
//   node CL.DeviceProtocols.Catalog/tools/zigbee/probe.cjs <folder with node_modules> <output.json>
//
// For each thing a product shows, it sets every value and notes what is sent, and sends every value and notes what is shown. That works for all converters,
// whatever they look like inside. What cannot be described that way is listed as missing. devices.cjs makes the classes from the result.
"use strict";
const fs = require("node:fs"), path = require("node:path"), os = require("node:os"), { fork } = require("node:child_process");
const [folder, output, part, parts] = process.argv.slice(2);
const zhc = path.resolve(folder, "node_modules/zigbee-herdsman-converters/dist");
const files = () => fs.readdirSync(path.join(zhc, "devices")).filter((f) => f.endsWith(".js") && f !== "index.js").sort();

if (part === undefined) {
    const count = Math.max(2, Math.min(12, os.cpus().length - 2)), names = [...Array(count).keys()].map((i) => `${output}.${i}`);
    Promise.all(names.map((name, i) => new Promise((done, fail) => fork(__filename, [folder, name, i, count], { stdio: "inherit" }).on("exit", (code) => (code ? fail(new Error(`part ${i} ended with ${code}`)) : done())))))
        .then(() => {
            const all = names.flatMap((n) => JSON.parse(fs.readFileSync(n, "utf8"))).sort((a, b) => a.file.localeCompare(b.file) || a.index - b.index);
            names.forEach((n) => fs.unlinkSync(n));
            fs.writeFileSync(output, JSON.stringify(all));
            console.log(`${all.length} products probed`);
        }).catch((e) => { console.error(e); process.exit(1); });
    return;
}

// Nothing here waits for a real device.
const realTimeout = global.setTimeout;
global.setTimeout = (f, _ms, ...a) => { setImmediate(() => { try { f(...a); } catch { } }); return { unref() { }, ref() { }, [Symbol.toPrimitive]: () => 0 }; };
global.setInterval = () => ({ unref() { }, ref() { } });
process.on("unhandledRejection", () => { });
console.log = console.warn = () => { };
const { Zcl } = require(path.join(path.dirname(zhc), "../zigbee-herdsman"));
const index = require(path.join(zhc, "index.js"));
require(path.join(zhc, "lib/logger.js")).setLogger?.({ debug() { }, info() { }, warning() { }, error() { } });
const limited = (p) => Promise.race([Promise.resolve(p), new Promise((_, no) => realTimeout(() => no(new Error("too slow")), 300))]);

let ops = [];
const idOf = (key) => (/^\d+$/.test(String(key)) ? Number(key) : undefined);
function clusterOf(device, key, manufacturer) { try { return Zcl.Utils.getCluster(typeof key === "string" && idOf(key) !== undefined ? idOf(key) : key, manufacturer, device.customClusters); } catch { return undefined; } }

class Endpoint {
    constructor(device, id) { this.ID = id; this.device = device; this.clusters = {}; this.binds = []; this.configuredReportings = []; this.meta = {}; this.profileID = 260; this.deviceID = 0; this.deviceIeeeAddress = device.ieeeAddr; this.deviceNetworkAddress = 1; this.inputClusters = []; this.outputClusters = []; }
    getDevice() { return this.device; }
    supportsInputCluster() { return true; }
    supportsOutputCluster() { return true; }
    all() { return [...Object.values(Zcl.Clusters), ...Object.values(this.device.customClusters)]; }
    getInputClusters() { return this.all(); }
    getOutputClusters() { return this.all(); }
    getClusterAttributeValue(_c, a) { if (/divisor|multiplier/i.test(String(a))) return 1; return { colorCapabilities: 31, colorTempPhysicalMin: 153, colorTempPhysicalMax: 500, currentLevel: 100, onOff: 1, multiplier: 1, divisor: 1 }[a]; }
    saveClusterAttributeKeyValue() { }
    hasBind() { return false; } addBinding() { } save() { } getClusterByName() { }
    async bind(cluster) { ops.push({ op: "bind", cluster: clusterOf(this.device, cluster)?.ID, endpoint: this.ID }); }
    async unbind() { } async addToGroup() { } async removeFromGroup() { }
    async read(cluster, attributes) { const r = {}; for (const a of attributes) r[a] = /divisor|multiplier/i.test(String(a)) ? 1 : a === "zclVersion" ? 3 : 0; return r; }
    async readResponse() { } async report() { } async waitForCommand() { throw new Error("nothing comes"); }
    async configureReporting(cluster, items, options) {
        const c = clusterOf(this.device, cluster, options?.manufacturerCode);
        for (const i of items) { const a = this.attribute(c, i.attribute?.ID ?? i.attribute, options); if (a) ops.push({ op: "report", cluster: c.ID, ...a, type: i.attribute?.type ?? a.type, endpoint: this.ID, min: i.minimumReportInterval, max: i.maximumReportInterval, change: Number(Array.isArray(i.reportableChange) ? i.reportableChange[1] : i.reportableChange) || 0 }); }
    }
    attribute(c, key, options) {
        if (!c) return undefined;
        const m = options?.manufacturerCode, a = Zcl.Utils.getClusterAttribute(c, idOf(key) ?? key, m) ?? c.attributes[key], id = a?.ID ?? idOf(key);
        // The number of the manufacturer is in the frame when it is in the options, or belongs to the attribute or the cluster.
        return id === undefined ? undefined : { id, type: a?.type, manufacturer: m ?? a?.manufacturerCode ?? c.manufacturerCode ?? null, max: a?.max };
    }
    async write(cluster, payload, options) {
        const c = clusterOf(this.device, cluster, options?.manufacturerCode);
        for (const [key, v] of Object.entries(payload)) {
            const a = this.attribute(c, key, options);
            const typed = v !== null && typeof v === "object" && "value" in v && "type" in v;
            ops.push(a ? { op: "write", cluster: c.ID, ...a, type: typed ? v.type : a.type, value: typed ? v.value : v, endpoint: this.ID } : { op: "unknown" });
        }
    }
    async writeUndiv(...a) { return this.write(...a); }
    async writeStructured() { ops.push({ op: "unknown" }); }
    async command(cluster, command, payload, options) {
        const c = clusterOf(this.device, cluster, options?.manufacturerCode);
        if (c?.ID === 0xef00 && payload?.dpValues) { for (const d of payload.dpValues) ops.push({ op: "dp", dp: d.dp, datatype: d.datatype, value: number(d), endpoint: this.ID }); return {}; }
        ops.push({ op: "command", cluster: c?.ID, command: String(command), payload, endpoint: this.ID });
        return {};
    }
    async commandResponse() { } async zclCommand() { ops.push({ op: "unknown" }); return {}; }
}
function number(d) {
    const b = Buffer.from(d.data ?? []);
    if (d.datatype === 1 || d.datatype === 4) return b[0];
    if (d.datatype === 2) return b.length === 4 ? b.readInt32BE() : undefined;
    if (d.datatype === 5) return b.length === 1 ? b[0] : b.length === 2 ? b.readUInt16BE() : b.length === 4 ? b.readUInt32BE() : undefined;
    return d.datatype === 3 ? b.toString("utf8") : undefined;
}
class Device {
    constructor(d) {
        const f = d.fingerprint?.[0] ?? {};
        Object.assign(this, { ieeeAddr: "0x00124b0000000001", networkAddress: 1, modelID: f.modelID ?? d.zigbeeModel?.[0] ?? "x", manufacturerName: f.manufacturerName ?? "x", manufacturerID: f.manufacturerID ?? 0x1234, type: f.type ?? "Router", powerSource: "Mains (single phase)",
            applicationVersion: f.applicationVersion ?? 100, softwareBuildID: f.softwareBuildID ?? "9.9.9", dateCode: f.dateCode ?? "20250101", hardwareVersion: 1, zclVersion: 3, stackVersion: 1, meta: {}, customClusters: {}, genBasic: { swBuildId: f.softwareBuildID ?? "9.9.9", appVersion: 100, modelId: f.modelID ?? d.zigbeeModel?.[0] ?? "x", manufacturerName: f.manufacturerName ?? "x", zclVersion: 3, dateCode: "20250101" }, endpoints: [new Endpoint(this, 1)], interviewState: "SUCCESSFUL", lastSeen: 1, linkquality: 100, skipDefaultResponse: false });
    }
    getEndpoint(id) { let e = this.endpoints.find((x) => x.ID === id); if (!e && Number.isInteger(id) && id > 0 && id < 241) { e = new Endpoint(this, id); this.endpoints.push(e); this.endpoints.sort((a, b) => a.ID - b.ID); } return e; }
    getEndpointByDeviceType() { return this.endpoints[0]; }
    addCustomCluster(name, c) { const known = Zcl.Clusters[name] ?? Object.values(this.customClusters).find((k) => k.ID === c.ID && k.name === name); this.customClusters[name] = known ? { ...known, ...c, attributes: { ...known.attributes, ...c.attributes }, commands: { ...known.commands, ...c.commands }, commandsResponse: { ...known.commandsResponse, ...c.commandsResponse } } : { name, commands: {}, commandsResponse: {}, attributes: {}, ...c }; (this.added ??= {})[name] = c; }
    save() { } on() { } removeListener() { } async ping() { } async removeFromNetwork() { } async interview() { }
    updateGenBasic() { } 
    get customReadResponse() { return undefined; } set customReadResponse(_v) { }
}

const lumiNumbers = [...(require(path.join(zhc, "lib/lumi.js")).numericAttributes2Payload?.toString() ?? "").matchAll(/case "(\d+)"/g)].map((m) => m[1]).filter((n) => Number(n) >= 100);
const lumiParts = [...new Set([...(require(path.join(zhc, "lib/lumi.js")).numericAttributes2Payload?.toString() ?? "").matchAll(/case "(\d+)"/g)].map((m) => Number(m[1])).filter((n) => n < 240))];
let transaction = 1;

function flatten(exposes) {
    const all = [];
    for (const e of exposes) {
        if (e.features && !["composite", "list"].includes(e.type)) for (const f of e.features) all.push({ e: f, parent: e.type, endpoint: f.endpoint ?? e.endpoint });
        else all.push({ e, parent: null, endpoint: e.endpoint });
    }
    return all;
}

async function probe(definition, file, at) {
    const d = index.prepareDefinition(definition), device = new Device(definition);
    const result = { file, index: at, model: d.model, vendor: d.vendor, description: d.description, zigbeeModel: d.zigbeeModel, fingerprint: d.fingerprint, whiteLabel: d.whiteLabel, problems: [] };
    let endpoints = {};
    try { endpoints = d.endpoint?.(device) ?? {}; } catch { }
    for (const id of Object.values(endpoints)) device.getEndpoint(id);
    if (!Object.values(endpoints).includes(1) && Object.keys(endpoints).length > 0) device.endpoints = device.endpoints.filter((e) => e.ID !== 1);
    result.endpoints = endpoints;
    const meta = () => ({ state: {}, logger: { debug() { }, info() { }, warning() { }, error() { }, warn() { } }, device, mapped: d, options: {}, message: {}, publish() { }, deviceExposesChanged() { }, converterOptions: undefined });

    // Clusters of the manufacturer are added when the device starts, and what is set up once is done now.
    try { await limited(d.onEvent?.({ type: "start", data: { device, options: {}, state: {}, deviceExposesChanged() { } } })); } catch { }
    ops = [];
    const coordinator = new Endpoint(new Device(definition), 1);
    try { await limited(d.configure?.(device, coordinator, d)); } catch (e) { result.problems.push(`configure: ${e.message}`); }
    result.setup = ops.filter((o) => o.op === "write");
    result.setupCommands = ops.filter((o) => o.op === "command").map((o) => ({ cluster: o.cluster, command: o.command }));
    result.reports = ops.filter((o) => o.op === "report");
    result.clusters = Object.values(device.added ?? {}).filter((c) => c.ID !== undefined);
    result.meta = { battery: d.meta?.battery, coverInverted: d.meta?.coverInverted, disableDefaultResponse: d.meta?.disableDefaultResponse === true, multiEndpoint: d.meta?.multiEndpoint };

    let exposes = [];
    try { exposes = typeof d.exposes === "function" ? d.exposes(device, {}) : d.exposes; } catch (e) { result.problems.push(`exposes: ${e.message}`); }
    const features = flatten(exposes).filter(({ e }) => !["linkquality", "update"].includes(e.name));
    const labels = new Set(features.map(({ e }) => e.property));

    // ── What is shown for what comes in ─────────────────────────────────────
    const shown = {}; // property → place → [raw, shown]
    const pending = [];
    const run = (c, type, cluster, data, endpoint, place, raw) => {
        const m = meta();
        const msg = { data, endpoint, device, type, cluster, groupID: 0, linkquality: 100, meta: { zclTransactionSequenceNumber: transaction++ % 250, rawData: Buffer.alloc(20), frameControl: {}, manufacturerCode: undefined } };
        const note = (p) => { for (const [k, v] of Object.entries(p ?? {})) {
            if (v === undefined || (typeof v === "object" && v !== null)) continue;
            const s = ((shown[k] ??= {})[JSON.stringify(place)] ??= []);
            if (s.length < 60 && !s.some(([r]) => r === raw)) s.push([raw, v]);
        } };
        try { const r = c.convert(d, msg, note, {}, m); if (typeof r?.then === "function") pending.push(r.then(note, () => { })); else if (r && typeof r === "object") note(r); } catch { }
    };
    const usual = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 20, 50, 100, 150, 200, 255, 1000, 2000, 5000];
    const actions = new Set();
    for (const c of d.fromZigbee ?? []) {
        const types = [].concat(c.type);
        const cluster = clusterOf(device, c.cluster);
        if (!cluster) continue;
        const where = Object.keys(endpoints).length > 0 && d.meta?.multiEndpoint !== false ? device.endpoints : [device.endpoints[0]];
        const reads = types.find((t) => t === "attributeReport" || t === "readResponse");
        if (reads) {
            const keys = new Set();
            let everything = false;
            const spy = (target) => new Proxy(target, { get(t, k) { if (typeof k === "string") keys.add(k); return t[k]; }, has(t, k) { if (typeof k === "string") keys.add(k); return k in t; }, ownKeys(t) { everything = true; return Reflect.ownKeys(t); }, getOwnPropertyDescriptor(t, k) { if (typeof k === "string") keys.add(k); return Reflect.getOwnPropertyDescriptor(t, k); } });
            for (const e of where) run(c, reads, c.cluster, spy({}), e, {}, 0);
            if (everything) { for (const k of Object.keys(cluster.attributes)) keys.add(k); if (/umi/.test(String(c.cluster))) for (const n of lumiNumbers) keys.add(n); }
            for (const k of keys) {
                if (["hasOwnProperty", "toString", "valueOf", "constructor", "toJSON", "length"].includes(k)) continue;
                const a = device.endpoints[0].attribute(cluster, k);
                if (!a) continue;
                const values = a.type === 0x10 ? [0, 1] : a.type === 0x42 ? ["on", "off"] : a.type >= 0x28 && a.type <= 0x2f ? [-100, -10, ...usual] : usual;
                for (const e of where) for (const v of values) run(c, reads, c.cluster, { [k]: v }, e, { cluster: cluster.ID, id: a.id, type: a.type, manufacturer: a.manufacturer, endpoint: e.ID }, v);
            }
        }
        // Xiaomi puts numbered values into one attribute: a structure in 0xFCC0/0x00F7, and in Basic/0xFF01 for older ones. The driver takes them apart into 0xE000 and up.
        if (reads && (cluster.ID === 0xfcc0 || cluster.ID === 0)) for (const n of lumiParts) for (const v of [0, 1, 2, 10, 50, 100, 2850, 2900, 3000]) for (const type of n >= 149 && n <= 152 ? [0x39] : [0x21]) {
            const b = Buffer.alloc(type === 0x39 ? 6 : 4);
            b[0] = n; b[1] = type;
            if (type === 0x39) b.writeFloatLE(v, 2); else b.writeUInt16LE(v, 2);
            run(c, reads, c.cluster, cluster.ID === 0 ? { 65281: { [n]: v } } : { 247: b }, device.endpoints[0], { cluster: 0xfcc0, id: 0xe000 + n, type, manufacturer: null, endpoint: 1 }, v);
        }
        for (const t of types.filter((t) => t.startsWith("command"))) {
            if (cluster.ID === 0xef00) continue;
            if (t === "commandStatusChangeNotification") for (const e of where) for (const v of [0, 1, 2, 4, 8]) run(c, t, c.cluster, { zonestatus: v, extendedstatus: 0, zoneID: 1, delay: 0 }, e, { cluster: 0x500, id: 2, type: 25, manufacturer: null, endpoint: e.ID }, v);
            else actions.add(cluster.ID);
        }
        if (cluster.ID === 0xef00) {
            const type = types.find((t) => /Report|Response/.test(t) && !/Mcu/.test(t));
            if (!type) continue;
            const told = (d.meta?.tuyaDatapoints ?? []).map((x) => x[0]);
            const dps = told.length > 0 || /datapoint/i.test(c.convert.toString()) ? new Set(told) : new Set([...Array(150).keys()].map((i) => i + 1));
            // Extends keep their data points inside: ask for all then.
            if (told.length === 0) for (let i = 1; i < 150; i++) dps.add(i);
            for (const dp of dps) for (const [datatype, values] of [[1, [0, 1]], [4, [0, 1, 2, 3, 4, 5, 6, 7, 8, 9]], [2, [0, 1, 2, 5, 10, 50, 100, 215, 1000, 4000]], [5, [0, 1, 2, 4, 8]]])
                for (const v of values) {
                    const data = datatype === 2 ? Buffer.from([v >> 24 & 255, v >> 16 & 255, v >> 8 & 255, v & 255]) : Buffer.from([v]);
                    run(c, type, c.cluster, { seq: 1, dpValues: [{ dp, datatype, data }], dp, datatype, data, fn: 0 }, device.endpoints[0], { dp, datatype }, v);
                }
        }
    }

    try { await limited(Promise.all(pending)); } catch { result.problems.push("too slow"); }

    // Tuya: from which year its clock counts, and whether it must be asked after it was switched on.
    const time = d.fromZigbee.find((c) => [].concat(c.type).includes("commandMcuSyncTime"));
    if (time) {
        ops = [];
        try { time.convert(d, { data: { payloadSize: 1 }, endpoint: device.endpoints[0], device, type: "commandMcuSyncTime", cluster: "manuSpecificTuya", groupID: 0, linkquality: 1, meta: { zclTransactionSequenceNumber: 1 } }, () => { }, {}, meta()); } catch { }
        const sent = ops.find((o) => o.command === "mcuSyncTime")?.payload?.payload;
        result.timeFrom1970 = sent ? Buffer.from(sent).readUInt32BE(0) > 1.5e9 : false;
    }
    ops = [];
    try { await limited(d.onEvent?.({ type: "deviceAnnounce", data: { device, options: {}, state: {} } })); } catch { }
    result.queryWhenAnnounced = ops.some((o) => o.command === "dataQuery");

    // ── What is sent for what is set ────────────────────────────────────────
    result.features = [];
    for (const { e, parent, endpoint } of features) {
        const f = { name: e.name, property: e.property, type: e.type, parent, access: e.access, unit: e.unit, min: e.value_min, max: e.value_max, step: e.value_step, values: e.values, on: e.value_on, off: e.value_off, label: e.label, description: e.description, category: e.category, endpoint: endpoint !== undefined ? endpoints[endpoint] ?? null : 0, endpointName: endpoint };
        f.presets = e.presets?.map((p) => [p.value, p.name]);
        const target = f.endpoint ? device.getEndpoint(f.endpoint) : device.endpoints[0];
        if (e.access & 2 && target && ["numeric", "binary", "enum", "text"].includes(e.type)) {
            const keys = [e.name, e.property];
            const converter = d.toZigbee.find((c) => (c.key === undefined || c.key.some((k) => keys.includes(k))) && (!c.endpoints || c.endpoints.includes(endpoint)) && c.convertSet);
            const key = converter?.key?.find((k) => keys.includes(k)) ?? e.property;
            const values = e.type === "binary" ? [e.value_on, e.value_off] : e.type === "enum" ? e.values.slice(0, 64) : e.type === "text" ? ["abc"] : [...new Set([e.value_min, e.value_max, ...[1, 2, 5, 10, 20, 21, 30, 50].filter((n) => (e.value_min === undefined || n >= e.value_min) && (e.value_max === undefined || n <= e.value_max))].filter((n) => Number.isFinite(n)))];
            f.sent = [];
            for (const v of values) {
                ops = [];
                const m = meta();
                m.message = { [key]: v, [e.property]: v };
                m.endpoint_name = endpoint;
                try { await limited(converter?.convertSet(target, key, v, m)); } catch { ops.push({ op: "failed" }); }
                f.sent.push([v, ops.filter((o) => !["bind", "report"].includes(o.op))]);
            }
            if (!converter) f.sent = undefined;
        }
        f.shown = Object.entries(shown[e.property] ?? {}).map(([place, samples]) => ({ ...JSON.parse(place), samples }));
        if (e.name === "action") f.shown = Object.entries(shown.action ?? {}).map(([place, samples]) => ({ ...JSON.parse(place), samples }));
        result.features.push(f);
    }
    result.actions = [...actions];
    void labels;
    return result;
}

(async () => {
    const all = [];
    let n = 0;
    for (const file of files()) {
        const { definitions } = require(path.join(zhc, "devices", file));
        for (const [i, d] of definitions.entries()) {
            if (n++ % Number(parts) !== Number(part)) continue;
            try { all.push(await probe(d, file.replace(/\.js$/, ""), i)); }
            catch (e) { console.error(`${file} ${d.model}: ${e.stack}`); process.exitCode = 1; }
        }
    }
    fs.writeFileSync(output, JSON.stringify(all, (_k, v) => (typeof v === "bigint" ? Number(v) : v instanceof RegExp ? v.source : typeof v === "function" ? undefined : v)));
    process.exit();
})();
