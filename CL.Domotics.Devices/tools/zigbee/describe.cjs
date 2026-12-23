// Turns what probe.cjs found out into what a class needs: settings, readings, detections, and parts in places of their own. Used by devices.cjs.
"use strict";

// What the library does for every device by itself: cluster → attributes.
const standard = {
    0x0001: [0x20, 0x21], 0x0006: [0, 0x4003], 0x0008: [0, 0x4000], 0x0101: [0], 0x0102: [8], 0x0201: [0, 3, 4, 0x10, 0x11, 0x12, 0x15, 0x16, 0x1b, 0x1c], 0x0204: [0, 1], 0x0300: [0, 1, 3, 4, 7, 8, 0x400b, 0x400c, 0x4010],
    0x0400: [0], 0x0402: [0], 0x0403: [0], 0x0404: [0], 0x0405: [0], 0x0406: [0, 0x10], 0x0407: [0], 0x0408: [0], 0x040c: [0], 0x040d: [0], 0x042a: [0], 0x042b: [0], 0x0500: [2], 0x0702: [0, 0x400], 0x0b04: [0x50b, 0x505, 0x508],
};
const standardDivisor = { "1026/0": 100, "1029/0": 100, "1032/0": 100, "1031/0": 100, "1027/0": 1, "1028/0": 10 };
const standardCommands = new Set([0x0003, 0x0005, 0x0006, 0x0008, 0x0101, 0x0102, 0x0300, 0x0502]);
const buttonClusters = new Set([0x0005, 0x0006, 0x0008, 0x0102, 0x0300]);

// The names that every protocol uses (StateNames), and those of zigbee-herdsman-converters.
const states = {
    temperature: "Temperature", local_temperature: "Temperature", humidity: "Humidity", occupancy: "Motion", presence: "Motion", water_leak: "Water", smoke: "Smoke", carbon_monoxide: "CarbonMonoxide", tamper: "Tamper", battery: "Battery", battery_low: "BatteryLow",
    illuminance: "Illuminance", power: "Power", energy: "Energy", voltage: "Voltage", current: "Current", contact: "Door",
};
const literal = { co2: "carbonDioxideLevel", co: "carbonMonoxideLevel", soil_moisture: "soilMoisture", produced_energy: "producedEnergy", gas: "gas" };

const camel = (s) => s.replace(/[^A-Za-z0-9]+(.)?/g, (_, c) => (c ?? "").toUpperCase()).replace(/^[A-Z]/, (c) => c.toLowerCase());
const isNumber = (v) => typeof v === "number" && Number.isFinite(v);

/** The straight line through some points, or null: raw = shown * factor. */
function line(points) {
    const good = points.filter(([a, b]) => isNumber(a) && isNumber(b) && a !== 0 && b !== 0);
    if (good.length === 0) return points.length > 0 && points.every(([a, b]) => a === 0 && b === 0) ? 1 : null;
    const factors = good.map(([shown, raw]) => raw / shown).sort((a, b) => a - b), middle = factors[factors.length >> 1];
    const nice = [1, 10, 100, 1000, 10000, 1000000, 2, 4, 5, 20, 25, 50, 0.1, 0.01, 0.001, 60, 3600, 1 / 60, 2.54, 2.55, 0.5, 0.2].find((n) => Math.abs(n - middle) / n < 0.02) ?? middle;
    // Rounding makes small numbers wrong by up to one.
    const fits = points.filter(([shown, raw]) => isNumber(shown) && isNumber(raw) && Math.abs(raw - shown * nice) <= Math.max(1, Math.abs(raw) * 0.01, nice > 1 ? 0.5 * nice : 1));
    return fits.length >= Math.max(1, points.length * 0.7) ? nice : null;
}

/** What is added after dividing, or 0: some count from one. */
function offset(points, factor) {
    const all = points.filter(([shown, raw]) => isNumber(shown) && isNumber(raw)).map(([shown, raw]) => shown - raw / factor);
    return all.length > 2 && all.every((d) => Math.abs(d - all[0]) < 1e-9) && Math.abs(all[0]) > 1e-9 ? all[0] : 0;
}

const keyOf = (o) => (o.dp !== undefined ? `dp${o.dp}` : `${o.cluster}/${o.id}/${o.manufacturer ?? ""}`);
const isStandard = (o) => o.dp === undefined && (standard[o.cluster]?.includes(o.id) ?? false) && !o.manufacturer;

/** The one place that all values of a feature are sent to, with [value, raw], or null. */
function target(f) {
    if (!f.sent?.length) return null;
    // A number of eight bytes is not a number, but many things packed together.
    if (f.sent.some(([, ops]) => ops.some((o) => o.type === 0x27 || o.type === 0x1f || o.type === 0x0f))) return null;
    const places = new Map();
    let used = 0;
    for (const [value, ops] of f.sent) {
        if (ops.some((o) => o.op === "failed" || o.op === "unknown" || o.op === "command" || (o.op === "write" && o.type === undefined))) continue;
        used++;
        for (const o of ops) { const k = keyOf(o); if (!places.has(k)) places.set(k, { place: o, pairs: [] }); places.get(k).pairs.push([value, o.value]); }
    }
    if (used === 0 || used < f.sent.length * 0.6 || places.size === 0) return null;
    if (places.size === 1) { const [p] = places.values(); return p.pairs.length === used && p.pairs.every(([, r]) => (typeof r === "number" ? Number.isInteger(r) ? Number.isSafeInteger(r) : true : ["boolean", "string"].includes(typeof r))) ? p : null; }
    // Something else is always sent with it, e.g. a switch to the right way of working: only what changes says something, and then the rest would be lost.
    return null;
}

/** Where a feature is shown, the place that says most about it first. */
function source(f, prefer) {
    const all = (f.shown ?? []).filter((s) => s.dp !== undefined || s.type !== undefined).map((s) => ({ place: s, samples: s.samples, kinds: new Set(s.samples.map(([, v]) => JSON.stringify(v))).size })).map((s) => ({ ...s, fitting: s.samples.filter(([, v]) => (f.type === "binary" ? v === f.on || v === f.off : f.type === "enum" ? f.values.includes(v) : isNumber(v))).length }))
        .filter((s) => s.fitting > 0 && (s.kinds > 1 || f.type === "binary"));
    if (all.length === 0) return null;
    const good = prefer ? all.find((s) => keyOf(s.place) === keyOf(prefer) && (s.place.dp === undefined || s.place.datatype === prefer.datatype)) : null;
    return good ?? all.sort((a, b) => Number(isStandard(b.place)) - Number(isStandard(a.place)) || b.fitting / b.samples.length - a.fitting / a.samples.length || (f.type === "numeric" ? Number(b.place.datatype === 2) - Number(a.place.datatype === 2) : 0) || b.kinds - a.kinds || b.samples.length - a.samples.length)[0];
}

function active(f, samples) {
    const on = samples.filter(([, v]) => v === f.on || (f.on === undefined && v === true)).map(([r]) => Number(r)), off = samples.filter(([, v]) => v === f.off || (f.off === undefined && v === false)).map(([r]) => Number(r));
    if (on.some(Number.isNaN) || off.some(Number.isNaN) || on.length === 0) return null;
    if (new Set(on).size === 1) return { value: on[0], inverted: false };
    if (new Set(off).size === 1) return { value: off[0], inverted: true };
    return off.length === 0 ? null : on.every((n) => n > 0) && off.every((n) => n <= 0) ? { value: 0, inverted: true } : null;
}

const pressWords = [[/quadruple|quad/, "Pressed", 4], [/quintuple/, "Pressed", 5], [/triple/, "Pressed", 3], [/double/, "Pressed", 2], [/release/, "Released", 0], [/hold|long/, "Held", 0], [/single|press|click|short|toggle/, "Pressed", 1], [/(^|_)on($|_)/, "On", 0], [/(^|_)off($|_)/, "Off", 0]];
function press(text) {
    const t = String(text).toLowerCase(), word = pressWords.find(([r]) => r.test(t));
    if (!word) return null;
    const rest = t.replace(word[0], "").replace(/button|key|scene|switch|press|click|_/g, " ").trim();
    return { action: word[1], presses: word[2], button: /^\d+$/.test(rest) ? Number(rest) : null, label: rest };
}

/** Describes one product. */
function describe(p) {
    const r = { settings: [], readings: [], detections: [], switches: [], dimmers: [], covers: [], thermostat: null, lock: null, battery: null, buttons: [], quirks: {}, missing: [], covered: 0, total: 0 };
    const first = Math.min(...Object.values(p.endpoints), Object.keys(p.endpoints).length ? 255 : 1);
    const place = (o, f) => (o.dp !== undefined ? { dp: o.dp, datatype: o.datatype } : { cluster: o.cluster, id: o.id, type: o.type, manufacturer: o.manufacturer ?? null, endpoint: f.endpoint ? f.endpoint : o.op === "write" && o.endpoint !== first ? o.endpoint : 0 });
    const several = (name) => p.features.filter((f) => f.name === name).length > 1;
    // Some name several outputs that are all on one endpoint: then the order is the number.
    const number = (f) => { const all = p.features.filter((o) => o.name === f.name && o.parent === f.parent && o.endpointName); if (!f.endpointName || all.length < 2) return 0; const ids = all.map((o) => o.endpoint); return new Set(ids).size === ids.length && ids.every((i) => i > 0) ? f.endpoint : all.indexOf(f) + 1; };
    const done = () => { r.covered++; };
    const miss = (f) => r.missing.push(f.parent ? `${f.parent}.${f.name}` : f.property ?? f.name);
    const commandOnly = (f) => f.sent?.length > 0 && f.sent.some(([, ops]) => ops.length > 0) && f.sent.every(([, ops]) => ops.every((o) => o.op === "command" ? standardCommands.has(o.cluster) : o.op === "failed"));
    const by = (parent, name, endpoint) => p.features.find((f) => f.parent === parent && f.name === name && f.endpointName === endpoint);

    for (const f of p.features) {
        r.total++;
        const to = target(f), from = source(f, to?.place);
        const goes = commandOnly(f) || (to && isStandard(to.place)), comes = from && isStandard(from.place);

        // ── Lamps, switches, covers, locks and thermostats ──────────────────
        if (f.parent === "switch" || (f.parent === "light" && ["state", "brightness"].includes(f.name))) {
            if (goes || (comes && !to)) { done(); continue; }
            if (f.name === "state" && to) {
                const raw = Object.fromEntries(to.pairs.map(([v, n]) => [String(v), Number(n)]));
                const [on, off] = [raw[String(f.on)], raw[String(f.off)]];
                if (isNumber(on) && isNumber(off)) {
                    const s = { place: place(to.place, f), on, off, endpoint: number(f), name: f.endpointName };
                    const b = f.parent === "light" ? by("light", "brightness", f.endpointName) : null, level = b && target(b);
                    const max = level && Math.max(...level.pairs.map(([, n]) => Number(n)));
                    if (level && isNumber(max)) r.dimmers.push({ switch: s, place: place(level.place, b), max: Math.round(max) }); else r.switches.push(s);
                    done(); continue;
                }
            }
            if (f.name === "brightness" && r.dimmers.length > 0) { done(); continue; }
            miss(f); continue;
        }
        if (f.parent === "light") {
            const main = by("light", "state", f.endpointName), usual = main && commandOnly(main);
            if (goes || comes || (usual && /^color_|^level_config$/.test(f.name))) done(); else miss(f);
            continue;
        }
        if (f.parent === "cover") {
            if (goes || (comes && !to)) { done(); continue; }
            if (["state", "position"].includes(f.name) && to) {
                const c = r.covers.find((x) => x.name === f.endpointName) ?? { name: f.endpointName, endpoint: number(f) };
                if (f.name === "state") {
                    const raw = Object.fromEntries(to.pairs.map(([v, n]) => [String(v).toUpperCase(), Number(n)]));
                    if (!isNumber(raw.OPEN) || !isNumber(raw.CLOSE)) { miss(f); continue; }
                    Object.assign(c, { command: place(to.place, f), open: raw.OPEN, close: raw.CLOSE, stop: isNumber(raw.STOP) ? raw.STOP : null });
                } else {
                    const low = to.pairs.find(([v]) => v === 0)?.[1], high = to.pairs.find(([v]) => v === 100)?.[1];
                    if (!((low === 0 && high === 100) || (low === 100 && high === 0))) { miss(f); continue; }
                    c.position = place(to.place, f); c.inverted = low === 100;
                    const other = (f.shown ?? []).find((s) => s.dp !== undefined && s.dp !== to.place.dp && s.samples.some(([a, b]) => a === 10 && (b === 10 || b === 90)));
                    if (other && !(f.shown ?? []).some((s) => s.dp === to.place.dp && s.samples.length > 3)) c.reported = { dp: other.dp, datatype: other.datatype };
                }
                if (!r.covers.includes(c)) r.covers.push(c);
                done(); continue;
            }
            miss(f); continue;
        }
        if (f.parent === "lock") {
            if (goes || comes) { done(); continue; }
            if (f.name === "state" && to) {
                const raw = Object.fromEntries(to.pairs.map(([v, n]) => [String(v), Number(n)]));
                if (isNumber(raw[f.on]) && isNumber(raw[f.off])) { r.lock = { place: place(to.place, f), locked: raw[f.on], unlocked: raw[f.off] }; done(); continue; }
            }
            miss(f); continue;
        }
        if (f.parent === "climate" && !["preset", "running_state", "fan_mode", "swing_mode", "ac_louver_position", "running_mode", "pi_heating_demand", "pi_cooling_demand"].includes(f.name) && !/calibration/.test(f.name)) {
            const t = (r.thermostat ??= {});
            if (goes || (comes && !to)) { t.standard = true; done(); continue; }
            if (/setpoint/.test(f.name) && to && !t.target) {
                const factor = line(to.pairs);
                if (factor) { Object.assign(t, { target: place(to.place, f), divisor: factor, min: f.min, max: f.max }); done(); continue; }
            }
            if (f.name === "local_temperature" && from) {
                const factor = line(from.samples.map(([a, b]) => [b, a]));
                if (factor) { t.measured = { place: place(from.place, f), divisor: factor }; done(); continue; }
            }
            if (f.name === "system_mode" && to && to.pairs.every(([, n]) => isNumber(Number(n)))) {
                t.mode = place(to.place, f); t.modes = Object.fromEntries(to.pairs.map(([v, n]) => [Number(n), v]));
                done(); continue;
            }
            miss(f); continue;
        }

        // ── Buttons ─────────────────────────────────────────────────────────
        if (f.name === "action") {
            const own = f.shown.filter((s) => s.cluster !== undefined || s.dp !== undefined);
            const groups = new Map();
            for (const s of own) {
                const map = {};
                for (const [raw, text] of s.samples) { const what = press(text); if (what && isNumber(raw)) map[raw] ??= { ...what, text }; }
                if (Object.keys(map).length > 0) groups.set(JSON.stringify([s.cluster ?? "dp", s.id ?? s.dp, s.endpoint ?? 1]), { place: s, map });
            }
            for (const { place: s, map } of groups.values()) {
                const known = Object.values(map).find((m) => m.button !== null)?.button;
                r.buttons.push({ place: s.dp !== undefined ? { dp: s.dp, datatype: s.datatype } : { cluster: s.cluster, id: s.id, type: s.type, manufacturer: s.manufacturer, endpoint: s.endpoint }, button: known ?? (s.dp !== undefined ? s.dp : s.endpoint), map, label: Object.values(map)[0].label });
            }
            if (r.buttons.length > 0 || p.actions.some((c) => buttonClusters.has(c)) || p.actions.length === 0) done(); else miss(f);
            continue;
        }

        // ── Everything else ─────────────────────────────────────────────────
        if (((f.name === "identify" || f.name === "warning") && (commandOnly(f) || !f.sent)) || (f.name === "effect" && f.sent?.some(([, ops]) => ops.some((o) => o.cluster === 3)))) { done(); continue; }
        if (f.type === "composite" || f.type === "list") { miss(f); continue; }
        const label = f.label ?? f.name, base = { property: f.property, name: f.name, label, unit: f.unit, description: f.description, category: f.category, endpoint: several(f.name) || f.endpointName ? number(f) : 0, endpointName: f.endpointName };
        if (to && f.access & 2) {
            if (goes && to && isStandard(to.place)) { done(); continue; }
            const at = place(to.place, f), pairs = to.pairs.filter(([, n]) => n !== undefined).map(([v, n]) => [v, typeof n === "boolean" ? Number(n) : n]);
            const s = { ...base, place: at, writeOnly: (f.access & 5) === 0 };
            if (f.type === "numeric") {
                const factor = line(pairs);
                if (factor === null || pairs.some(([, n]) => typeof n === "string")) { miss(f); continue; }
                const raws = pairs.map(([, n]) => n);
                r.settings.push({ ...s, factor, min: f.min !== undefined ? Math.round(f.min * factor) : null, max: f.max !== undefined ? Math.round(f.max * factor) : null, presets: (f.presets ?? []).map(([v, n]) => [Math.round(v * factor), n]), negative: raws.some((n) => n < 0), limit: to.place.max });
            } else if (f.type === "text") {
                if (typeof pairs[0]?.[1] !== "string") { miss(f); continue; }
                r.settings.push({ ...s, text: true });
            } else {
                const options = {};
                for (const [v, n] of pairs) options[n] ??= f.type === "binary" ? (v === f.on ? (typeof f.on === "boolean" || /^on$/i.test(f.on) ? "On" : String(f.on)) : typeof f.off === "boolean" || /^off$/i.test(f.off) ? "Off" : String(f.off)) : String(v);
                if (Object.keys(options).length < (f.type === "binary" ? 2 : 1) || Object.keys(options).some((n) => !/^-?\d+$/.test(n))) { miss(f); continue; }
                r.settings.push({ ...s, options });
            }
            done(); continue;
        }
        if (commandOnly(f)) { done(); continue; }
        if (!from) {
            // The library works it out from the same values, or a button tells it.
            if (/^action_|^(click|last_seen|device_temperature_ignore)$/.test(f.name)) { done(); continue; }
            miss(f); continue;
        }
        const divisor = f.type === "numeric" ? line(from.samples.map(([a, b]) => [b, a])) : null;
        if (comes && (f.type !== "numeric" || !(`${from.place.cluster}/${from.place.id}` in standardDivisor) || divisor === null || divisor === standardDivisor[`${from.place.cluster}/${from.place.id}`])) {
            if (from.place.cluster === 0x500 && !["battery_low", "tamper", "ac_status", "test", "supervision_reports", "restore_reports", "trouble"].includes(f.name)) {
                // Which of the two alarms does not matter, but what it is for does.
                if (!f.endpoint) r.quirks.zone ??= f.name;
            }
            if (f.name === "battery" && from.place.id === 0x21) { const s = from.samples.find(([a]) => a === 100); if (s?.[1] === 100) r.quirks.wholeBattery = true; }
            done(); continue;
        }
        const at = place(from.place, f);
        if (f.name === "battery" && f.type === "numeric") {
            if (from.place.cluster === 0xfcc0 && from.place.id === 0xe001) { r.battery = { ...(r.battery ?? {}), curve: from.samples.filter(([a]) => a >= 2850).map(([a, b]) => [a, b]), place: at }; done(); continue; }
            if (divisor) { r.battery = { ...(r.battery ?? {}), place: at, divisor }; done(); continue; }
            miss(f); continue;
        }
        if (f.name === "battery" || f.name === "battery_state") {
            const map = Object.fromEntries(from.samples.map(([a, b]) => [a, String(b)]));
            r.readings.push({ ...base, state: "batteryState", place: at, options: map, divisor: 1 }); done(); continue;
        }
        if (f.type === "numeric") {
            if (!divisor) { miss(f); continue; }
            r.readings.push({ ...base, state: stateOf(f), place: at, divisor, offset: offset(from.samples.map(([a, b]) => [b, a]), divisor) }); done(); continue;
        }
        if (f.type === "binary") {
            const a = active(f, from.samples);
            if (!a) { miss(f); continue; }
            if (f.name === "battery_low") { r.battery = { ...(r.battery ?? {}), low: { place: at, ...a } }; done(); continue; }
            const flip = f.name === "contact"; // it says whether the door is closed
            r.detections.push({ ...base, state: stateOf(f), place: at, value: a.value, inverted: a.inverted !== flip }); done(); continue;
        }
        if (f.type === "enum") {
            const options = {};
            for (const [a, b] of from.samples) if (typeof b === "string" && f.values.includes(b)) options[a] ??= b;
            if (Object.keys(options).length === 0) { miss(f); continue; }
            r.readings.push({ ...base, state: stateOf(f), place: at, options, divisor: 1 }); done(); continue;
        }
        miss(f);
    }
    // Several settings in one place: values that exclude each other are fine, but of bits each one would delete the others.
    const places = Map.groupBy(r.settings, (s) => JSON.stringify(s.place));
    for (const list of places.values()) {
        if (list.length < 2) continue;
        const keys = list.map((s) => Object.keys(s.options ?? {}));
        if (keys.every((k) => k.length > 0) && new Set(keys.flat()).size === keys.flat().length && !(list[0].place.type >= 0x18 && list[0].place.type <= 0x1f)) continue;
        const same = keys[0].length > 0 && keys.every((k) => k.join() === keys[0].join());
        for (const s of same ? list.slice(1) : list) { r.settings.splice(r.settings.indexOf(s), 1); if (!same) { r.missing.push(s.property); r.covered--; } }
    }
    if (r.thermostat && !r.thermostat.target) { if (!r.thermostat.standard && r.thermostat.measured) r.readings.push({ property: "local_temperature", name: "local_temperature", label: "Temperature", unit: "°C", state: { known: "Temperature" }, place: r.thermostat.measured.place, divisor: r.thermostat.measured.divisor, endpoint: 0 }); r.thermostat = null; }
    r.covers = r.covers.filter((c) => c.command || c.position);
    // Each output needs a number of its own.
    for (const list of [[...r.dimmers.map((d) => d.switch), ...r.switches], r.covers]) if (new Set(list.map((x) => x.endpoint)).size < list.length) list.forEach((x, i) => { x.endpoint = i + 1; });
    if (p.meta.coverInverted) r.quirks.coverInverted = true;
    if (p.meta.battery?.dontDividePercentage) r.quirks.wholeBattery = true;
    if (p.meta.battery?.voltageToPercentage) r.quirks.curve = p.meta.battery.voltageToPercentage;
    const lamp = p.features.some((f) => f.parent === "light"), plug = p.features.some((f) => f.parent === "switch");
    if (lamp && p.features.some((f) => f.parent === "light" && f.name === "brightness")) r.quirks.dimmer = true; else if (plug) r.quirks.dimmer = false;
    return r;
}

function stateOf(f) {
    if (states[f.name]) return { known: states[f.name] };
    return literal[f.name] ?? camel(f.name);
}

module.exports = { describe, isStandard, camel };
