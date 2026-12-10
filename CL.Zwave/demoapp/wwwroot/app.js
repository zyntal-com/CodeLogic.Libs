// CL.Zwave demo front end: lists the nodes and draws each node's views. Every widget type of the device app format
// has a renderer below; values and metadata come from /api/nodes/{controller}/{id}/views.
"use strict";

const state = { info: null, nodes: [], current: null, view: null, tab: 0, activity: {}, scans: {} };
const nodeKey = (controller, id) => `${controller}/${id}`;
const FRESH_MS = 4000;
// Flash an item the first time it is drawn (views are redrawn on every event).
const fresh = (item) => (item.flashed || Date.now() - item.at > FRESH_MS ? "" : ((item.flashed = true), "fresh"));
const clock = (t) => new Date(t).toLocaleTimeString();
const $ = (sel) => document.querySelector(sel);

function el(tag, attrs = {}, ...children) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (v === undefined || v === null || v === false) continue;
    if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (k === "class") e.className = v;
    else e.setAttribute(k, v === true ? "" : v);
  }
  for (const c of children.flat()) if (c !== null && c !== undefined) e.append(c instanceof Node ? c : document.createTextNode(String(c)));
  return e;
}

function toast(text) {
  const t = $("#toast");
  t.textContent = text;
  t.classList.add("show");
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => t.classList.remove("show"), 4000);
}

async function api(path, options) {
  const r = await fetch(path, options);
  const body = r.headers.get("content-type")?.includes("json") ? await r.json() : null;
  if (!r.ok) throw new Error(body?.error ?? `${r.status} ${r.statusText}`);
  return body;
}

// ── Formatting ────────────────────────────────────────────────────────────

function stateLabel(bound) {
  const v = bound?.current;
  const states = bound?.metadata?.states;
  if (states && v !== null && v !== undefined && states[String(v)] !== undefined) return states[String(v)];
  return null;
}

function fmt(bound, unit) {
  if (!bound) return "–";
  const label = stateLabel(bound);
  if (label) return label;
  const v = bound.current;
  if (v === null || v === undefined) return "–";
  if (typeof v === "boolean") return v ? "On" : "Off";
  if (typeof v === "number") return Number.isInteger(v) ? String(v) : v.toFixed(2).replace(/0+$/, "").replace(/\.$/, "");
  if (typeof v === "object") return JSON.stringify(v);
  return String(v);
}

function valueBlock(bound, unit) {
  return el("div", {}, el("span", { class: "big" }, fmt(bound)), unit && !stateLabel(bound) ? el("span", { class: "unit" }, unit) : null);
}

function card(w, ...content) {
  return el("div", { class: "w" + (w.type === "credentialSlots" || w.type === "section" ? " wide" : "") },
    el("h3", {}, w.label), ...content, w.text ? el("div", { class: "hint" }, w.text) : null);
}

// ── Actions ───────────────────────────────────────────────────────────────

async function invoke(action) {
  const n = state.current;
  try {
    const r = await api(`/api/nodes/${encodeURIComponent(n.controller)}/${n.id}/invoke`, {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify(action),
    });
    toast(r?.result?.message ?? "Sent.");
    await loadView();
  } catch (e) {
    toast(e.message);
  }
}

const setValue = (target, value) => invoke({ kind: "set", value: target, argument: value });
const featureAction = (feature, action, argument) => invoke({ kind: "feature", feature, action, argument });

// ── Widget renderers ──────────────────────────────────────────────────────

const renderers = {
  switch(w) {
    const on = w.value?.current === true || (typeof w.value?.current === "number" && w.value.current > 0);
    return card(w,
      el("div", { class: "big" + (on ? " on" : "") }, on ? "On" : "Off"),
      w.target ? el("div", { class: "row" },
        el("button", { class: "act", onclick: () => setValue(w.target, true) }, "On"),
        el("button", { class: "act", onclick: () => setValue(w.target, false) }, "Off")) : null);
  },
  slider(w) {
    const m = w.value?.metadata ?? {};
    const input = el("input", { type: "range", min: m.min ?? 0, max: m.max ?? 99, step: "any", value: w.value?.current ?? 0 });
    return card(w, valueBlock(w.value, w.unit),
      w.target ? el("div", { class: "row" }, input, el("button", { class: "act", onclick: () => setValue(w.target, Number(input.value)) }, "Set")) : null);
  },
  sensor: (w) => card(w, valueBlock(w.value, w.unit)),
  meter: (w) => card(w, valueBlock(w.value, w.unit)),
  battery: (w) => card(w, valueBlock(w.value, w.unit ?? "%")),
  binarySensor(w) {
    const v = w.value?.current;
    const on = w.on?.length ? w.on.includes(Number(v)) : v === true || (typeof v === "number" && v > 0);
    return card(w, el("div", { class: "big" + (on ? " on" : "") }, on ? "Active" : "Idle"),
      stateLabel(w.value) ? el("div", { class: "hint" }, stateLabel(w.value)) : null);
  },
  select(w) {
    const states = w.value?.metadata?.states ?? {};
    const sel = el("select", {}, Object.entries(states).map(([k, label]) => el("option", { value: k, selected: String(w.value?.current) === k }, label)));
    return card(w, valueBlock(w.value, w.unit),
      w.target ? el("div", { class: "row" }, sel, el("button", { class: "act", onclick: () => setValue(w.target, Number(sel.value)) }, "Set")) : null);
  },
  thermostat(w) {
    const b = w.bindings ?? {};
    const sp = b.setpoint;
    const m = sp?.metadata ?? {};
    const input = el("input", { type: "number", step: "0.5", min: m.min, max: m.max, value: sp?.current ?? "", style: "width: 90px" });
    return card(w,
      el("div", {}, el("span", { class: "big" }, fmt(sp)), el("span", { class: "unit" }, w.unit ?? "°C"), el("span", { class: "muted" }, "  setpoint")),
      b.temperature ? el("div", {}, "Room: ", fmt(b.temperature), " ", b.temperature.metadata?.unit ?? "°C") : null,
      b.mode ? el("div", {}, "Mode: ", fmt(b.mode)) : null,
      m.min !== undefined ? el("div", { class: "hint" }, `Range ${m.min}–${m.max} ${w.unit ?? ""}`) : null,
      w.target ? el("div", { class: "row" }, input, el("button", { class: "act", onclick: () => setValue(w.target, Number(input.value)) }, "Set")) : null);
  },
  parameter(w) {
    const m = w.value?.metadata ?? {};
    const states = m.states ?? {};
    const hasStates = Object.keys(states).length > 0;
    const input = hasStates
      ? el("select", {}, Object.entries(states).map(([k, label]) => el("option", { value: k, selected: String(w.value?.current) === k }, label)))
      : el("input", { type: "number", min: m.min, max: m.max, value: w.value?.current ?? "", style: "width: 110px" });
    const range = m.min !== undefined && m.max !== undefined ? `${m.min}–${m.max}` : "";
    return el("div", { class: "w" },
      el("h3", {}, `#${w.parameter}${w.value?.id?.propertyKey ? ` [${Number(w.value.id.propertyKey).toString(16)}]` : ""} ${w.label}`),
      valueBlock(w.value, w.unit),
      el("div", { class: "hint" }, [range, m.default !== undefined ? `default ${m.default}` : ""].filter(Boolean).join(" · ")),
      w.text ? el("div", { class: "hint" }, w.text) : null,
      w.target ? el("div", { class: "row" }, input,
        el("button", { class: "act", onclick: () => setValue(w.target, Number(input.value)) }, "Set"),
        el("button", { class: "act", title: "Read from the device", onclick: () => invoke({ kind: "refresh", value: w.value.id }) }, "Read")) : null);
  },
  button(w) {
    const actions = w.feature ? w.actions.map((a) => el("button", { class: "act", onclick: () => featureAction(w.feature, a) }, a))
      : [el("button", { class: "act", onclick: () => setValue(w.target, w.press) }, w.label)];
    return card(w, el("div", { class: "row" }, actions));
  },
  event(w) {
    const rows = Object.entries(w.bindings ?? {});
    return card(w,
      w.value ? valueBlock(w.value) : null,
      rows.length ? el("table", {}, rows.map(([key, b]) => el("tr", {}, el("td", {}, key), el("td", {}, fmt(b))))) : null,
      !w.value && !rows.length ? el("div", { class: "muted" }, "No events yet") : null);
  },
  info: (w) => card(w, w.value ? valueBlock(w.value, w.unit) : null),
  section: (w) => card(w, el("div", { class: "grid" }, w.widgets.map(render))),
  credentialSlots(w) {
    const s = w.state ?? { slots: [] };
    const can = (a) => w.actions.includes(a);
    const codeInput = el("input", { placeholder: s.raw ? "hex, e.g. 112233445566778899AA" : "code", style: "width: 260px" });
    const scans = (state.scans[nodeKey(state.current.controller, state.current.id)] ?? []).filter((x) => x.feature === w.feature);
    const last = scans[0];
    const free = s.slots.find((x) => !x.occupied);
    const scanPanel = last
      ? el("div", { class: ["scan", last.data?.slot ? "known" : "", fresh(last)].join(" ") },
          el("div", { class: "muted" }, `Scanned ${clock(last.time)}${last.data?.learning ? " · stored by the running learn" : ""}`),
          el("div", { class: "big" }, last.data?.credential ?? "?"),
          el("div", {}, last.data?.slot ? `Known: stored in slot ${last.data.slot}` : "Not stored in any slot",
            !last.data?.slot && free && can("store")
              ? el("button", { class: "act", style: "margin-left: 10px", onclick: () => featureAction(w.feature, "store", { slot: free.slot, code: last.data.credential }) }, `Store in slot ${free.slot}`)
              : null),
          scans.length > 1 ? el("ul", {}, scans.slice(1, 6).map((x) => el("li", {}, `${clock(x.time)} ${x.data?.credential}${x.data?.slot ? ` (slot ${x.data.slot})` : ""}`))) : null)
      : el("div", { class: "muted", style: "margin-bottom: 8px" }, "Waiting for a scan: press Home and swipe a tag, or type a code and press Enter.");
    return card(w,
      scanPanel,
      el("table", {},
        el("tr", {}, el("th", {}, "Slot"), el("th", {}, "Stored"), el("th", {}, "")),
        s.slots.map((slot) => el("tr", {},
          el("td", {}, slot.slot),
          el("td", {}, slot.occupied ? el("code", {}, slot.text) : el("span", { class: "muted" }, "empty")),
          el("td", { class: "row" },
            can("learn") ? el("button", { class: "act", onclick: () => featureAction(w.feature, "learn", { slot: slot.slot }) }, "Learn") : null,
            can("store") ? el("button", { class: "act", onclick: () => featureAction(w.feature, "store", { slot: slot.slot, code: codeInput.value }) }, "Store code") : null,
            can("clear") && slot.occupied ? el("button", { class: "act", onclick: () => featureAction(w.feature, "clear", { slot: slot.slot }) }, "Clear") : null)))),
      el("div", { class: "row", style: "margin-top: 8px" }, codeInput,
        can("refresh") ? el("button", { class: "act", onclick: () => featureAction(w.feature, "refresh") }, "Read all slots") : null));
  },
};

function render(w) {
  const r = renderers[w.type];
  return r ? r(w) : card(w, el("code", {}, JSON.stringify(w)));
}

// ── Pages ─────────────────────────────────────────────────────────────────

function drawNodes() {
  const nav = $("#nodes");
  nav.replaceChildren(...state.nodes.map((n) => el("button", {
    class: state.current && state.current.id === n.id && state.current.controller === n.controller ? "active" : "",
    onclick: () => { state.current = n; state.tab = 0; drawNodes(); loadView(); if ($("#log-node").checked) redrawLog(); },
  }, `${n.id} · ${n.name}`, el("small", {}, [n.controller, n.status.toLowerCase(), n.ready ? "ready" : "not interviewed", n.deviceId ?? "no device file"].join(" · ")))));
}

function drawView() {
  const v = state.view;
  const host = $("#node");
  if (!v) { host.replaceChildren(el("p", { class: "muted" }, "Pick a node.")); return; }
  const tab = v.views[state.tab] ?? v.views[0];
  host.replaceChildren(
    el("h2", {}, v.name),
    el("div", { class: "muted" }, [v.deviceId ? `Device file ${v.deviceId}` : "No device file", v.isGeneric ? "generic view" : "app file view", v.category, v.icon].filter(Boolean).join(" · ")),
    activityFeed(),
    el("div", { class: "tabs" }, v.views.map((view, i) => el("button", { class: view === tab ? "active" : "", onclick: () => { state.tab = i; drawView(); } }, view.title))),
    tab ? el("div", { class: "grid" }, tab.widgets.map(render)) : el("p", { class: "muted" }, "Nothing to show yet: the node has no values."));
}

function activityFeed() {
  const items = state.activity[nodeKey(state.current.controller, state.current.id)] ?? [];
  if (!items.length) return el("div", { class: "activity muted" }, "No activity from this node since the page opened.");
  return el("div", { class: "activity" }, items.map((a) => el("div", { class: fresh(a) }, el("span", { class: "t" }, clock(a.time)), a.text)));
}

function describe(e) {
  const short = (v) => (typeof v === "object" && v !== null ? JSON.stringify(v) : String(v));
  switch (e.type) {
    case "feature": return `${e.feature}: ${e.name}${e.data ? " " + short(e.data) : ""}`;
    case "notification": return `event ${e.commandClass} · ${e.property}${e.key ? " · " + e.key : ""} = ${short(e.value)}`;
    case "value": return `${e.commandClass} · ${e.property}${e.key ? " · " + e.key : ""} = ${short(e.value)}`;
    case "status": return `status: ${e.status.toLowerCase()}`;
    case "ready": return "interview complete";
    default: return null;
  }
}

function remember(e) {
  if (e.nodeId === undefined) return;
  const key = nodeKey(e.controller, e.nodeId);
  const text = describe(e);
  if (text) (state.activity[key] ??= []).unshift({ time: e.time ?? new Date().toISOString(), at: Date.now(), text });
  if (state.activity[key]?.length > 50) state.activity[key].length = 50;
  if (e.type === "feature" && e.name === "credentialRead") {
    (state.scans[key] ??= []).unshift({ feature: e.feature, time: e.time, at: Date.now(), data: e.data });
    const n = state.nodes.find((x) => x.controller === e.controller && x.id === e.nodeId);
    const c = state.current;
    if (!c || nodeKey(c.controller, c.id) !== key) toast(`${n?.name ?? "Node " + e.nodeId}: scanned ${e.data?.credential}`);
  }
}

// ── Live log ──────────────────────────────────────────────────────────────

const LEVELS = ["Trace", "Debug", "Info", "Warning", "Error", "Critical"];
const log = { lines: [], max: 2000 };

function logVisible(line) {
  if (LEVELS.indexOf(line.level) < Number($("#log-level").value)) return false;
  const c = state.current;
  if ($("#log-node").checked && c && !new RegExp(`\\bnode ${c.id}\\b`, "i").test(line.message)) return false;
  const f = $("#log-filter").value.trim().toLowerCase();
  return !f || line.message.toLowerCase().includes(f);
}

function logRow(line) {
  return el("div", { class: line.level }, el("span", { class: "t" }, new Date(line.time).toLocaleTimeString([], { hour12: false }) + "." + String(new Date(line.time).getMilliseconds()).padStart(3, "0")),
    el("span", { class: "l" }, line.level.slice(0, 4).toUpperCase()), line.message, line.exception ? "\n" + line.exception : "");
}

function redrawLog() {
  const box = $("#log-lines");
  box.replaceChildren(...log.lines.filter(logVisible).slice(-600).map(logRow));
  box.scrollTop = box.scrollHeight;
}

function addLog(line) {
  log.lines.push(line);
  if (log.lines.length > log.max) log.lines.splice(0, log.lines.length - log.max);
  $("#log-count").textContent = log.lines.length;
  if ($("#log-pause").checked || $("#log").classList.contains("collapsed") || !logVisible(line)) return;
  const box = $("#log-lines");
  const atBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 40;
  box.append(logRow(line));
  while (box.childElementCount > 600) box.firstChild.remove();
  if (atBottom) box.scrollTop = box.scrollHeight;
}

async function startLog() {
  for (const line of await api("/api/logs/recent")) addLog(line);
  const toggle = $("#log-toggle");
  toggle.onclick = () => {
    const collapsed = $("#log").classList.toggle("collapsed");
    toggle.firstChild.textContent = collapsed ? "▲ Live log " : "▼ Live log ";
    if (!collapsed) redrawLog();
  };
  for (const id of ["#log-level", "#log-node", "#log-filter", "#log-pause"]) $(id).addEventListener("input", redrawLog);
  $("#log-clear").onclick = () => { log.lines = []; $("#log-count").textContent = 0; redrawLog(); };
  new EventSource("/api/logs").onmessage = (m) => addLog(JSON.parse(m.data));
}

async function loadView() {
  const n = state.current;
  if (!n) return;
  try {
    state.view = await api(`/api/nodes/${encodeURIComponent(n.controller)}/${n.id}/views`);
  } catch (e) {
    state.view = null;
    toast(e.message);
  }
  drawView();
}

async function loadNodes() {
  const [controllers, nodes] = await Promise.all([api("/api/controllers"), api("/api/nodes")]);
  $("#controllers").textContent = controllers.map((c) => `${c.name}: ${c.health}`).join(" | ");
  state.nodes = nodes;
  drawNodes();
}

let refreshTimer = null;
function scheduleRefresh(nodeChanged) {
  clearTimeout(refreshTimer);
  refreshTimer = setTimeout(async () => {
    await loadNodes();
    if (nodeChanged) await loadView();
  }, 300);
}

async function start() {
  state.info = await api("/api/info");
  const mode = $("#mode");
  mode.textContent = state.info.allowWrites ? "writes allowed" : "read-only";
  mode.classList.toggle("write", state.info.allowWrites);
  if (state.info.deviceFileErrors.length) toast(`Device file problems: ${state.info.deviceFileErrors.join("; ")}`);
  await loadNodes();
  startLog().catch((e) => toast(`Live log: ${e.message}`));
  const events = new EventSource("/api/events");
  events.onmessage = (m) => {
    const e = JSON.parse(m.data);
    remember(e);
    const c = state.current;
    scheduleRefresh(c && e.controller === c.controller && e.nodeId === c.id);
  };
}

start().catch((e) => toast(e.message));
