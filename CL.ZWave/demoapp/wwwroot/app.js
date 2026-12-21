// CL.ZWave demo front end (Bootstrap 6): lists the nodes and draws each node's views. Every widget type of the device
// app format has a renderer below; values and metadata come from /api/nodes/{controller}/{id}/views. Credential slot
// widgets (keypads) also get a guided learn wizard that ends with a test scan.
import { Dialog } from "./lib/bootstrap/bootstrap.bundle.min.js";
import { initMesh, showMesh, meshEvent } from "./mesh.js";
import { initBattery, showBattery, batteryEvent } from "./battery.js";

const state = { info: null, nodes: [], current: null, view: null, tab: 0, activity: {}, scans: {} };
const nodeKey = (controller, id) => `${controller}/${id}`;
const FRESH_MS = 4000;
const clock = (t) => new Date(t).toLocaleTimeString();
// Flash an item the first time it is drawn (views are redrawn on every event).
const fresh = (item) => (item.flashed || Date.now() - item.at > FRESH_MS ? "" : ((item.flashed = true), "fresh"));
const $ = (sel) => document.querySelector(sel);

function el(tag, attrs = {}, ...children) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (v === undefined || v === null || v === false) continue;
    if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (k === "class") e.className = v;
    else e.setAttribute(k, v === true ? "" : v);
  }
  for (const c of children.flat()) if (c !== null && c !== undefined && c !== false) e.append(c instanceof Node ? c : document.createTextNode(String(c)));
  return e;
}

const kbd = (text) => el("kbd", {}, text);
const spinner = (text) => el("div", { class: "wait fg-2" }, el("span", { class: "spinner-border spinner-sm", "aria-hidden": "true" }), text);
const alertBox = (theme, ...content) => el("div", { class: `alert theme-${theme}`, role: theme === "danger" ? "alert" : "status" }, el("div", {}, ...content));
const button = (cls, text, onclick, extra = {}) => el("button", { type: "button", class: cls, onclick, ...extra }, text);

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

const invokeUrl = (controller, id) => `/api/nodes/${encodeURIComponent(controller)}/${id}/invoke`;
const post = (controller, id, action, signal) => api(invokeUrl(controller, id), {
  method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(action), signal,
});

// ── Formatting ────────────────────────────────────────────────────────────

function stateLabel(bound) {
  const v = bound?.current;
  const states = bound?.metadata?.states;
  if (states && v !== null && v !== undefined && states[String(v)] !== undefined) return states[String(v)];
  return null;
}

function fmt(bound) {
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

const valueBlock = (bound, unit) =>
  el("div", { class: "value" }, fmt(bound), unit && !stateLabel(bound) ? el("span", { class: "unit" }, unit) : null);

const toolbar = (...items) => el("div", { class: "d-flex flex-wrap align-items-center gap-3" }, ...items);
const hint = (text) => (text ? el("small", { class: "fg-3" }, text) : null);

// How fresh a value is: "2 min ago" (kept current by a timer) and an "unconfirmed" mark for values the node has not
// reported in this run (from the cache, or set by a command, or from a node that stopped answering).
function ago(iso) {
  const s = Math.max(0, Math.round((Date.now() - Date.parse(iso)) / 1000));
  if (s < 60) return "just now";
  if (s < 3600) return `${Math.floor(s / 60)} min ago`;
  if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
  return `${Math.floor(s / 86400)} d ago`;
}

function freshness(w) {
  const states = [w.value, ...Object.values(w.bindings ?? {})].map((b) => b?.state).filter(Boolean);
  if (!states.length) return null;
  const known = states.filter((s) => s.updatedAt && !s.updatedAt.startsWith("0001"));
  const newest = known.length ? known.map((s) => s.updatedAt).sort().at(-1) : null;
  const unconfirmed = states.some((s) => !s.confirmed);
  return el("small", { class: "d-flex flex-wrap align-items-center gap-2 fg-3" },
    newest ? el("span", { class: "age", "data-updated": newest, title: `${new Date(newest).toLocaleString()} · ${states.at(-1).source}` }, ago(newest)) : el("span", {}, "age unknown"),
    unconfirmed ? el("span", { class: "badge badge-subtle theme-warning", title: "The node has not reported this value in this run; it may be out of date." }, "unconfirmed") : null);
}
setInterval(() => { for (const e of document.querySelectorAll(".age")) e.textContent = ago(e.dataset.updated); }, 15000);

// A widget card. Wide widgets (sections, optimized settings) take the whole row.
function card(w, ...content) {
  const wide = w.type === "section" || w.type === "recommendations";
  return el("section", { class: `card h-100 ${wide ? "g-col-12" : "g-col-12 md:g-col-6 xl:g-col-4"}` },
    el("div", { class: "card-body" },
      el("h3", { class: "fs-sm fw-semibold fg-3 mb-0" }, w.label),
      ...content,
      hint(w.text),
      w.type === "section" || w.type === "recommendations" ? null : freshness(w)));
}

// ── Actions ───────────────────────────────────────────────────────────────

async function invoke(action) {
  const n = state.current;
  try {
    const r = await post(n.controller, n.id, action);
    toast(r?.result?.message ?? "Sent.");
    await loadView();
  } catch (e) {
    toast(e.message);
  }
}

const setValue = (target, value) => invoke({ kind: "set", value: target, argument: value });

// Reads the current values of the optimized settings (read only). Sleeping devices answer at their next wake-up.
async function readSettings(btn, settings) {
  const n = state.current;
  const abort = new AbortController();
  const cancel = quietButton("Cancel", () => abort.abort());
  btn.disabled = true;
  btn.replaceChildren(el("span", { class: "spinner-border spinner-sm me-2", "aria-hidden": "true" }), "Reading… (waiting for the device)");
  btn.after(cancel);
  let failed = 0;
  try {
    await Promise.all(settings.map((s) => post(n.controller, n.id, { kind: "refresh", value: s.value }, abort.signal).catch(() => { failed++; })));
    toast(abort.signal.aborted ? "Cancelled." : failed ? `${failed} setting(s) could not be read.` : "Current values read.");
  } finally {
    await loadView();
  }
}

// "Load optimized settings": writes what differs; a sleeping device takes them at its next wake-up, so the request
// can wait a long time. Cancel drops the commands that were not sent yet.
async function loadOptimized(btn) {
  const n = state.current;
  const abort = new AbortController();
  const bar = btn.parentElement;
  const cancel = quietButton("Cancel", () => abort.abort());
  btn.disabled = true;
  btn.replaceChildren(el("span", { class: "spinner-border spinner-sm me-2", "aria-hidden": "true" }), "Loading… (waiting for the device)");
  bar.append(cancel);
  try {
    const r = await post(n.controller, n.id, { kind: "recommended" }, abort.signal);
    const count = Array.isArray(r?.result) ? r.result.length : 0;
    toast(count ? `Optimized settings loaded: ${count} written.` : "Everything was already in place.");
  } catch (e) {
    toast(abort.signal.aborted ? "Cancelled: settings not sent yet were dropped." : e.message);
  } finally {
    await loadView();
  }
}
const featureAction = (feature, action, argument) => invoke({ kind: "feature", feature, action, argument });
const setButton = (onclick, text = "Set") => button("btn-solid theme-primary btn-sm", text, onclick);
const quietButton = (text, onclick, extra) => button("btn-outline theme-secondary btn-sm", text, onclick, extra);

function statesSelect(states, current) {
  const known = current !== null && current !== undefined && states[String(current)] !== undefined;
  return el("select", { class: "form-control form-control-sm w-auto", "aria-label": "Value" },
    known ? null : el("option", { value: "", selected: true, disabled: true }, "Choose…"),
    Object.entries(states).map(([k, label]) => el("option", { value: k, selected: String(current) === k }, label)));
}

// A parameter's input: a number, its named values, or both when other values may be entered too
// ("Value…" shows the number field). The returned element's .value is what Set writes ("" when nothing is chosen).
function parameterInput(m, current, label) {
  const states = m.states ?? {};
  const number = () => el("input", { type: "number", class: "form-control form-control-sm input-num", min: m.min, max: m.max, value: current ?? "", "aria-label": label });
  if (!Object.keys(states).length) return number();
  if (!m.allowManualEntry) return statesSelect(states, current);
  const known = current !== null && current !== undefined && states[String(current)] !== undefined;
  const select = el("select", { class: "form-control form-control-sm w-auto", "aria-label": label },
    Object.entries(states).map(([k, text]) => el("option", { value: k, selected: known && String(current) === k }, text)),
    el("option", { value: "custom", selected: !known }, "Value…"));
  const input = number();
  input.hidden = known;
  select.addEventListener("change", () => {
    input.hidden = select.value !== "custom";
    if (!input.hidden) input.focus();
  });
  const box = el("div", { class: "hstack gap-3 align-items-center" }, select, input);
  Object.defineProperty(box, "value", { get: () => (select.value === "custom" ? input.value : select.value) });
  return box;
}

// ── Widget renderers ──────────────────────────────────────────────────────

const renderers = {
  switch(w) {
    const on = w.value?.current === true || (typeof w.value?.current === "number" && w.value.current > 0);
    return card(w,
      el("div", { class: `value ${on ? "fg-success" : ""}` }, on ? "On" : "Off"),
      w.target ? toolbar(setButton(() => setValue(w.target, true), "On"), quietButton("Off", () => setValue(w.target, false))) : null);
  },
  slider(w) {
    const m = w.value?.metadata ?? {};
    const input = el("input", { type: "range", class: "form-range-input", min: m.min ?? 0, max: m.max ?? 99, step: "any", value: w.value?.current ?? 0, "aria-label": w.label });
    return card(w, valueBlock(w.value, w.unit),
      w.target ? toolbar(el("div", { class: "form-range flex-grow-1" }, input), setButton(() => (input.value === "" ? toast("Choose a value first.") : setValue(w.target, Number(input.value))))) : null);
  },
  sensor: (w) => card(w, valueBlock(w.value, w.unit)),
  meter: (w) => card(w, valueBlock(w.value, w.unit)),
  battery: (w) => card(w, valueBlock(w.value, w.unit ?? "%")),
  binarySensor(w) {
    const v = w.value?.current;
    const on = w.on?.length ? w.on.includes(Number(v)) : v === true || (typeof v === "number" && v > 0);
    return card(w,
      el("div", {}, el("span", { class: `badge ${on ? "theme-warning" : "badge-subtle theme-secondary"}` }, on ? "Active" : "Idle")),
      hint(stateLabel(w.value)));
  },
  select(w) {
    const sel = statesSelect(w.value?.metadata?.states ?? {}, w.value?.current);
    return card(w, valueBlock(w.value, w.unit),
      w.target ? toolbar(sel, setButton(() => setValue(w.target, Number(sel.value)))) : null);
  },
  thermostat(w) {
    const b = w.bindings ?? {};
    const sp = b.setpoint;
    const m = sp?.metadata ?? {};
    const input = el("input", { type: "number", class: "form-control form-control-sm input-num", step: "0.5", min: m.min, max: m.max, value: sp?.current ?? "", "aria-label": "Setpoint" });
    return card(w,
      el("div", { class: "d-flex align-items-baseline gap-3" }, valueBlock(sp, w.unit ?? "°C"), el("span", { class: "fg-3 fs-sm" }, "setpoint")),
      el("dl", { class: "fs-sm mb-0" },
        b.temperature ? el("div", { class: "d-flex gap-3" }, el("dt", { class: "fw-normal fg-3" }, "Room"), el("dd", { class: "mb-0" }, `${fmt(b.temperature)} ${b.temperature.metadata?.unit ?? "°C"}`)) : null,
        b.mode ? el("div", { class: "d-flex gap-3" }, el("dt", { class: "fw-normal fg-3" }, "Mode"), el("dd", { class: "mb-0" }, fmt(b.mode))) : null),
      m.min !== undefined ? hint(`Range ${m.min}–${m.max} ${w.unit ?? ""}`) : null,
      w.target ? toolbar(input, setButton(() => (input.value === "" ? toast("Choose a value first.") : setValue(w.target, Number(input.value))))) : null);
  },
  recommendations(w) {
    const settings = w.state ?? [];
    const pending = settings.filter((s) => !s.applied).length;
    // Labels and units come from the parameter widgets of the same values, when the view has them.
    const all = (state.view?.views ?? []).flatMap((v) => v.widgets.flatMap((x) => [x, ...(x.widgets ?? [])]));
    const meta = (id) => all.find((x) => x.value && JSON.stringify(x.value.id) === JSON.stringify(id))?.value?.metadata ?? {};
    const show = (value, id) => {
      if (value === null || value === undefined) return "not read yet";
      const m = meta(id);
      return m.states?.[String(value)] ?? `${value}${m.unit ? " " + m.unit : ""}`;
    };
    const status = el("div", { class: "d-flex flex-wrap align-items-center gap-3" },
      el("span", { class: `badge ${pending ? "theme-warning" : "theme-success"}` }, pending ? `${pending} to load` : "All in place"),
      hint(`${settings.length - pending} of ${settings.length} settings match the recommendation.`));
    const loadButton = button("btn-solid theme-primary btn-sm", "Load optimized settings", () => loadOptimized(loadButton));
    if (!pending || !w.actions.includes("apply")) loadButton.disabled = true;
    const unread = settings.filter((s) => s.current === null || s.current === undefined);
    const readButton = quietButton(unread.length ? `Read current values (${unread.length} not read)` : "Read current values",
      () => readSettings(readButton, settings), { title: "Ask the device for these settings (read only)" });
    return el("section", { class: "card g-col-12" },
      el("div", { class: "card-body vstack gap-5" },
        el("div", { class: "d-flex flex-wrap justify-content-between align-items-start gap-5" },
          el("div", { class: "vstack gap-1" },
            el("h3", { class: "fs-lg fw-semibold mb-0" }, w.label),
            hint(w.text?.replace(/ \d+ of \d+ in place\.$/, ""))),
          toolbar(readButton, loadButton)),
        status,
        el("div", { class: "table-responsive" }, el("table", { class: "table table-sm mb-0 align-middle" },
          el("thead", {}, el("tr", {},
            el("th", { scope: "col" }, "Setting"), el("th", { scope: "col" }, "Now"), el("th", { scope: "col" }, "Optimized"),
            el("th", { scope: "col" }, "Why"), el("th", { scope: "col" }, el("span", { class: "visually-hidden" }, "State")))),
          el("tbody", {}, settings.map((s) => el("tr", {},
            el("td", {}, s.parameter ? el("span", { class: "badge badge-outline theme-secondary me-2" }, `#${s.parameter}`) : null, s.label),
            el("td", { class: "text-nowrap" }, show(s.current, s.value)),
            el("td", { class: "text-nowrap fw-semibold" }, show(s.recommended, s.value)),
            el("td", { class: "fg-3 fs-sm" }, s.reason),
            el("td", { class: "text-nowrap" }, el("span", { class: `badge badge-subtle ${s.applied ? "theme-success" : "theme-warning"}` }, s.applied ? "in place" : "differs"))))))),
        hint("Only settings that differ are written. A sleeping device gets them at its next wake-up: keep this page open, or wake the device.")));
  },
  parameter(w) {
    const m = w.value?.metadata ?? {};
    const states = m.states ?? {};
    const input = parameterInput(m, w.value?.current, w.label);
    const manual = !Object.keys(states).length || m.allowManualEntry;
    const range = manual && m.min != null && m.max != null ? `${m.min}–${m.max}` : "";
    const key = w.value?.id?.propertyKey ? ` [${Number(w.value.id.propertyKey).toString(16)}]` : "";
    return el("section", { class: "card h-100 g-col-12 md:g-col-6 xl:g-col-4" },
      el("div", { class: "card-body" },
        el("h3", { class: "fs-sm fw-semibold fg-3 mb-0" }, el("span", { class: "badge badge-outline theme-secondary me-2" }, `#${w.parameter}${key}`), w.label),
        valueBlock(w.value, w.unit),
        hint([range, m.default !== undefined ? `default ${states[String(m.default)] ?? m.default}` : ""].filter(Boolean).join(" · ")),
        hint(w.text),
        w.recommended ? el("div", { class: `recommended ${w.recommended.applied ? "ok" : ""}` },
          el("span", { class: `badge badge-subtle ${w.recommended.applied ? "theme-success" : "theme-warning"}` },
            `Optimized: ${states[String(w.recommended.value)] ?? w.recommended.value}${w.recommended.applied ? " ✓" : ""}`),
          !w.recommended.applied && w.target ? quietButton("Use", () => setValue(w.target, w.recommended.value), { title: "Write the optimized value" }) : null,
          el("small", { class: "fg-3 w-100" }, w.recommended.reason)) : null,
        w.target ? toolbar(input,
          setButton(() => (input.value === "" ? toast("Choose a value first.") : setValue(w.target, Number(input.value)))),
          quietButton("Read", () => invoke({ kind: "refresh", value: w.value.id }), { title: "Read from the device" })) : null));
  },
  button(w) {
    const actions = w.feature
      ? w.actions.map((a) => quietButton(a, () => featureAction(w.feature, a)))
      : [button("btn-solid theme-primary btn-sm", w.label, () => setValue(w.target, w.press))];
    return card(w, toolbar(actions));
  },
  event(w) {
    const rows = Object.entries(w.bindings ?? {});
    return card(w,
      w.value ? valueBlock(w.value) : null,
      rows.length ? el("table", { class: "table table-sm mb-0" }, el("tbody", {}, rows.map(([key, b]) => el("tr", {}, el("th", { scope: "row", class: "fw-normal fg-3" }, key), el("td", {}, fmt(b)))))) : null,
      !w.value && !rows.length ? hint("No events yet.") : null);
  },
  info: (w) => card(w, w.value ? valueBlock(w.value, w.unit) : null),
  section: (w) => card(w, el("div", { class: "contains-inline" }, el("div", { class: "grid gap-5" }, w.widgets.map(render)))),
  credentialSlots(w) {
    const s = w.state ?? { slots: [] };
    const can = (a) => w.actions.includes(a);
    const key = nodeKey(state.current.controller, state.current.id);
    const scans = (state.scans[key] ?? []).filter((x) => x.feature === w.feature);
    const last = scans[0];
    const free = s.slots.find((x) => !x.occupied);
    const codeInput = el("input", { id: "store-code", class: "form-control form-control-sm", placeholder: s.raw ? "Hex, e.g. 112233445566778899AA" : "Code" });
    const slotSelect = el("select", { class: "form-control form-control-sm w-auto", "aria-label": "Slot" },
      s.slots.map((x) => el("option", { value: x.slot }, `Slot ${x.slot}${x.occupied ? " (replace)" : ""}`)));

    const scanText = (x) => (x.used
      ? `slot ${x.data?.slot} used${x.data?.credential ? ` (${x.data.credential})` : ""}`
      : `${x.data?.credential}${x.data?.slot ? ` (slot ${x.data.slot})` : ""}`);
    const scanPanel = last
      ? el("div", { class: `alert ${last.data?.slot ? "theme-success" : "theme-info"} ${fresh(last)}`, role: "status" },
          el("div", { class: "vstack gap-3" },
            el("small", {}, `${last.used ? "Recognised" : "Scanned"} ${clock(last.time)}${last.data?.learning ? " · taken by a running learn" : ""}`),
            el("div", { class: "scan-tag" }, last.used ? `Slot ${last.data?.slot}` : last.data?.credential ?? "?"),
            toolbar(
              el("span", {}, last.used
                ? `The keypad knows this tag or code and reported it as user ${last.data?.slot}${last.data?.credential ? `: ${last.data.credential}` : " (read the slots to see its bytes)"}.`
                : last.data?.slot ? `Known: stored in slot ${last.data.slot}.` : "Not stored in any slot."),
              !last.used && !last.data?.slot && free && can("store")
                ? quietButton(`Store in slot ${free.slot}`, () => featureAction(w.feature, "store", { slot: free.slot, code: last.data.credential, verify: true }))
                : null),
            scans.length > 1
              ? el("ul", { class: "fs-sm mb-0" }, scans.slice(1, 6).map((x) => el("li", {}, el("span", { class: "t" }, clock(x.time)), el("span", { class: "code" }, scanText(x)))))
              : null))
      : hint("Waiting for a scan: press Home and swipe a tag, or type a code and press Enter.");

    return el("section", { class: "card g-col-12" },
      // .card-header is a flex column in v6: the row goes in a wrapper.
      el("div", { class: "card-header" }, el("div", { class: "d-flex flex-wrap justify-content-between align-items-center gap-5" },
        el("h3", { class: "fs-md fw-semibold mb-0" }, w.label),
        toolbar(
          can("learn") && can("store") ? button("btn-solid theme-primary btn-sm", "Learn a tag (guided)", () => openWizard(w)) : null,
          can("refresh") ? quietButton("Read all slots", () => featureAction(w.feature, "refresh")) : null))),
      el("div", { class: "card-body" },
        scanPanel,
        el("table", { class: "table table-sm mb-0" },
          el("thead", {}, el("tr", {}, el("th", { scope: "col" }, "Slot"), el("th", { scope: "col" }, "Stored"), el("th", { scope: "col", class: "text-end" }, el("span", { class: "visually-hidden" }, "Actions")))),
          el("tbody", {}, s.slots.map((slot) => el("tr", {},
            el("td", { class: "font-tabular-nums" }, slot.slot),
            el("td", {}, slot.occupied ? el("span", { class: "code" }, slot.text) : el("span", { class: "fg-3" }, "empty")),
            el("td", {}, el("div", { class: "d-flex flex-wrap justify-content-end gap-3" },
              can("learn") && can("store") ? quietButton("Learn", () => openWizard(w, slot.slot)) : null,
              can("clear") && slot.occupied ? button("btn-outline theme-danger btn-sm", "Clear", () => featureAction(w.feature, "clear", { slot: slot.slot })) : null)))))),
        can("store")
          ? el("div", { class: "vstack gap-3" },
              el("label", { class: "form-label fs-sm mb-0", for: "store-code" }, "Store a known tag or code (e.g. exported from Jeedom)"),
              toolbar(codeInput, slotSelect,
                quietButton("Store", () => featureAction(w.feature, "store", { slot: Number(slotSelect.value), code: codeInput.value, verify: true }))))
          : null,
        hint(w.text)));
  },
};

function render(w) {
  const r = renderers[w.type];
  return r ? r(w) : card(w, el("code", {}, JSON.stringify(w)));
}

// ── Guided learning (credential slots) ────────────────────────────────────
// Slot → Scan (Home + swipe; the feature reports credentialRead) → Store (store + read back, sent at the next
// wake-up: Home, 1, Enter) → Test (a normal swipe; the keypad's Access Control event must name the slot).

const STEPS = ["Slot", "Scan", "Store", "Test"];
let wiz = null;
const learnDialog = () => Dialog.getOrCreateInstance($("#learn"));

// The latest slots from the open view, or what the wizard saw last.
function currentSlots() {
  if (!state.view || state.current?.controller !== wiz.controller || state.current?.id !== wiz.nodeId) return wiz.slots;
  const found = state.view.views.flatMap((v) => v.widgets).find((x) => x.type === "credentialSlots" && x.feature === wiz.feature);
  if (found?.state?.slots) wiz.slots = found.state.slots;
  return wiz.slots;
}

function openWizard(w, slot) {
  const n = state.current;
  const slots = w.state?.slots ?? [];
  wiz = {
    controller: n.controller, nodeId: n.id, nodeName: state.view?.name ?? `Node ${n.id}`, feature: w.feature,
    step: 0, slot: slot ?? slots.find((x) => !x.occupied)?.slot ?? slots[0]?.slot ?? 1, slots,
    credential: null, known: null, busy: null, error: null, abort: null, stored: null, test: null,
  };
  drawWizard();
  learnDialog().show();
}

function cancelPending() {
  wiz?.abort?.abort();
  if (wiz) { wiz.abort = null; wiz.busy = null; }
}

function closeWizard() {
  cancelPending();
  wiz = null;
  learnDialog().hide();
  loadView();
}

function go(step) {
  cancelPending();
  wiz.step = step;
  wiz.error = null;
  if (step === 1) { wiz.credential = null; wiz.known = null; wiz.usedSlot = null; wiz.usedCredential = null; }
  if (step === 3) wiz.test = { events: [], result: null };
  drawWizard();
  if (step === 2) runStore();
}

// Runs a feature action that may wait for the keypad to wake up. Cancelling aborts the request, which also stops
// the driver from waiting.
async function runAction(action, argument, busyText) {
  cancelPending();
  const abort = new AbortController();
  Object.assign(wiz, { abort, busy: busyText, error: null });
  drawWizard();
  try {
    const r = await post(wiz.controller, wiz.nodeId, { kind: "feature", feature: wiz.feature, action, argument }, abort.signal);
    return r?.result ?? {};
  } catch (e) {
    if (wiz && !abort.signal.aborted) wiz.error = e.message;
    return null;
  } finally {
    if (wiz && wiz.abort === abort) { wiz.abort = null; wiz.busy = null; }
  }
}

async function readSlots() {
  const r = await runAction("refresh", null, "readSlots");
  if (r && wiz) toast("Slots read from the keypad.");
  await loadView();
  if (wiz) drawWizard();
}

async function runStore() {
  wiz.stored = null;
  const r = await runAction("store", { slot: wiz.slot, code: wiz.credential, verify: true }, "store");
  if (!wiz) return;
  if (r) wiz.stored = r.message ?? `Stored in slot ${wiz.slot}.`;
  await loadView();
  if (wiz) drawWizard();
}

const wakeUpHint = () =>
  el("p", { class: "mb-0" }, "Wake the keypad so it takes the command: press ", kbd("Home"), " ", kbd("1"), " ", kbd("Enter"), ".");

// Called for every event: feeds the scan and test steps.
function wizardEvent(e) {
  if (!wiz || e.controller !== wiz.controller || e.nodeId !== wiz.nodeId) return;
  if (e.type === "feature" && e.feature === wiz.feature && e.name === "credentialUsed") {
    const slot = e.data?.slot;
    if (wiz.step === 1 && !wiz.credential && !wiz.usedSlot) {
      wiz.usedSlot = slot;
      wiz.usedCredential = e.data?.credential ?? null;
      drawWizard();
    } else if (wiz.step === 3 && wiz.test && !wiz.test.result) {
      wiz.test.events.unshift({ time: e.time, text: `recognised as user ${slot}` });
      wiz.test.result = slot === wiz.slot
        ? { ok: true, text: `The keypad recognised the tag as slot ${wiz.slot}.` }
        : { ok: false, text: `The keypad recognised it as slot ${slot}, not slot ${wiz.slot}.` };
      drawWizard();
    }
    return;
  }
  if (e.type === "feature" && e.feature === wiz.feature && e.name === "credentialRead") {
    if (wiz.step === 1 && !wiz.credential) {
      wiz.credential = e.data?.credential;
      wiz.known = e.data?.slot ?? null;
      drawWizard();
    } else if (wiz.step === 3 && wiz.test && !wiz.test.result) {
      wiz.test.events.unshift({ time: e.time, text: `read ${e.data?.credential}${e.data?.slot ? ` (slot ${e.data.slot})` : ""}` });
      if (e.data?.slot === wiz.slot) wiz.test.result = { ok: true, text: `The keypad read the tag, and it matches slot ${wiz.slot}.` };
      else if (e.data?.credential) wiz.test.result = { ok: false, text: `The keypad read ${e.data.credential}, which is ${e.data.slot ? `stored in slot ${e.data.slot}` : "not stored in any slot"}.` };
      drawWizard();
    }
    return;
  }
  if (wiz.step === 3 && wiz.test && !wiz.test.result && e.type === "notification" && e.commandClass === "Notification") {
    const v = e.value ?? {};
    const label = v.eventLabel ?? v.label ?? String(e.property);
    const userId = v.parameters?.userId ?? v.parameters?.UserId;
    wiz.test.events.unshift({ time: e.time, text: `${e.property}: ${label}${userId !== undefined ? ` (user ${userId})` : ""}` });
    if (/invalid|unknown|wrong/i.test(label)) wiz.test.result = { ok: false, text: `The keypad rejected it: ${label}.` };
    else if (userId === wiz.slot) wiz.test.result = { ok: true, text: `The keypad recognised the tag as slot ${wiz.slot} (${label}).` };
    else if (userId !== undefined) wiz.test.result = { ok: false, text: `The keypad recognised it as user ${userId}, not slot ${wiz.slot} (${label}).` };
    else wiz.test.result = { ok: null, text: `The keypad reported "${label}" without a user number.` };
    drawWizard();
  }
}

function drawWizard() {
  if (!wiz) return;
  const slots = currentSlots();
  $("#learn-title").textContent = `Learn a tag · ${wiz.nodeName}`;
  $("#learn-steps").replaceChildren(...STEPS.map((name, i) =>
    el("li", { class: `stepper-item ${i <= wiz.step ? "active" : ""} ${i < wiz.step ? "theme-success" : ""}`, "aria-current": i === wiz.step ? "step" : null }, name)));
  const body = [];
  const footer = [];
  const cancel = button("btn-outline theme-secondary", "Cancel", closeWizard);
  const back = (step) => button("btn-text theme-secondary", "Back", () => go(step));

  if (wiz.error) body.push(alertBox("danger", wiz.error));

  if (wiz.step === 0) {
    body.push(el("p", { class: "mb-0" }, "Pick the memory slot for the tag or code. A slot that is in use gets replaced."));
    if (!slots.some((x) => x.occupied)) {
      body.push(alertBox("info",
        el("p", {}, "All slots show as empty. Either they are, or they have not been read from the keypad yet. Read them first so you do not replace a tag by mistake."),
        wiz.busy === "readSlots"
          ? el("div", { class: "vstack gap-3" }, spinner("Waiting for the keypad to wake up…"), wakeUpHint())
          : button("btn-outline theme-info btn-sm", "Read the slots from the keypad", readSlots)));
    }
    body.push(el("fieldset", { class: "form-group" },
      el("legend", { class: "form-label" }, "Slot"),
      el("div", { class: "list-group" }, slots.map((x) => el("label", { class: "list-group-item d-flex align-items-center gap-5" },
        el("input", { type: "radio", class: "radio", name: "learn-slot", value: x.slot, checked: x.slot === wiz.slot, onchange: () => { wiz.slot = x.slot; drawWizard(); } }),
        el("span", { class: "fw-semibold font-tabular-nums" }, `Slot ${x.slot}`),
        x.occupied ? el("span", { class: "fg-3 fs-sm" }, "holds ", el("span", { class: "code" }, x.text), " · will be replaced") : el("span", { class: "fg-3 fs-sm" }, "empty"))))));
    footer.push(cancel, button("btn-solid theme-primary", `Next: scan for slot ${wiz.slot}`, () => go(1), { disabled: wiz.busy ? true : null }));
  }

  if (wiz.step === 1) {
    body.push(el("ol", { class: "vstack gap-3 mb-0" },
      el("li", {}, "Press ", kbd("Home"), " on the keypad."),
      el("li", {}, "Swipe the tag over the reader, or type a code and press ", kbd("Enter"), ".")));
    if (wiz.usedSlot) {
      body.push(alertBox("info",
        el("p", {}, el("strong", {}, `The keypad already knows this tag: it is stored in slot ${wiz.usedSlot}.`),
          " A known tag is not read out again; the keypad reported it as user ", String(wiz.usedSlot), " instead."),
        el("p", { class: "mb-0" }, wiz.usedCredential
          ? ["Its bytes: ", el("span", { class: "code" }, wiz.usedCredential), "."]
          : `The slot list here shows it as empty only because the slots have not been read from the keypad yet.`)));
      footer.push(back(0), button("btn-outline theme-secondary", "Scan another tag", () => go(1)),
        button("btn-solid theme-primary", `Test slot ${wiz.usedSlot}`, () => { wiz.slot = wiz.usedSlot; go(3); }));
    } else if (!wiz.credential) {
      body.push(spinner("Waiting for the keypad to report the tag…"),
        hint("A new tag is reported with its bytes. A tag the keypad already knows is reported as its slot."));
      footer.push(back(0), cancel);
    } else {
      body.push(el("div", { class: "card card-subtle" }, el("div", { class: "card-body" },
        el("small", { class: "fg-3" }, "The keypad read"), el("div", { class: "scan-tag" }, wiz.credential))));
      if (wiz.known && wiz.known !== wiz.slot) {
        body.push(alertBox("warning", `This tag is already stored in slot ${wiz.known}. A tag can only be in one slot.`));
        footer.push(back(0), button("btn-outline theme-secondary", "Scan another tag", () => go(1)),
          button("btn-solid theme-primary", `Test slot ${wiz.known} instead`, () => { wiz.slot = wiz.known; go(3); }));
      } else if (wiz.known === wiz.slot) {
        body.push(alertBox("info", `This tag is already stored in slot ${wiz.slot}. Nothing to store, so you can test it straight away.`));
        footer.push(back(0), button("btn-solid theme-primary", "Next: test it", () => go(3)));
      } else {
        footer.push(back(0), button("btn-outline theme-secondary", "Scan again", () => go(1)),
          button("btn-solid theme-primary", `Next: store in slot ${wiz.slot}`, () => go(2)));
      }
    }
  }

  if (wiz.step === 2) {
    body.push(el("p", { class: "mb-0" }, "Storing ", el("span", { class: "code" }, wiz.credential), ` in slot ${wiz.slot}, then reading the slot back to check it.`));
    if (wiz.busy === "store") {
      body.push(spinner("Waiting for the keypad to wake up…"), wakeUpHint());
      footer.push(cancel);
    } else if (wiz.stored) {
      body.push(alertBox("success", wiz.stored));
      footer.push(cancel, button("btn-solid theme-primary", "Next: test the tag", () => go(3)));
    } else {
      footer.push(back(1), cancel, button("btn-solid theme-primary", "Try again", () => go(2)));
    }
  }

  if (wiz.step === 3) {
    const t = wiz.test;
    body.push(el("ol", { class: "vstack gap-3 mb-0" },
      el("li", {}, "Swipe the tag the normal way, without pressing ", kbd("Home"), " first."),
      el("li", {}, "If the keypad waits for it, press ", kbd("Home"), " or ", kbd("Away"), " after the swipe.")));
    if (!t.result) body.push(spinner("Listening for the keypad…"));
    else if (t.result.ok === true) body.push(alertBox("success", el("strong", {}, "Test passed. "), t.result.text));
    else if (t.result.ok === false) body.push(alertBox("danger", el("strong", {}, "Test failed. "), t.result.text));
    else body.push(alertBox("warning", t.result.text, " Did the keypad accept the tag (green light, confirmation beep)?"));
    if (t.events.length) {
      body.push(el("div", { class: "vstack gap-3" }, el("h3", { class: "fs-sm fw-semibold fg-3 mb-0" }, "What the keypad sent"),
        el("ul", { class: "fs-sm mb-0" }, t.events.map((x) => el("li", {}, el("span", { class: "t" }, clock(x.time)), x.text)))));
    }
    if (t.result?.ok === true) {
      footer.push(button("btn-outline theme-secondary", "Learn another tag", () => go(0)), button("btn-solid theme-primary", "Done", closeWizard));
    } else if (t.result?.ok === false) {
      footer.push(button("btn-outline theme-secondary", "Learn it again", () => go(1)), cancel, button("btn-solid theme-primary", "Test again", () => go(3)));
    } else if (t.result) {
      footer.push(button("btn-outline theme-danger", "No", () => { t.result = { ok: false, text: "You saw the keypad reject the tag." }; drawWizard(); }),
        button("btn-solid theme-success", "Yes, it worked", () => { t.result = { ok: true, text: "You saw the keypad accept the tag." }; drawWizard(); }));
    } else {
      footer.push(button("btn-text theme-secondary", "Skip the test", closeWizard));
    }
  }

  $("#learn-body").replaceChildren(...body);
  $("#learn-footer").replaceChildren(...footer);
}

$("#learn-close").addEventListener("click", closeWizard);
// Escape or any other close of the native dialog: stop waiting as well.
$("#learn").addEventListener("close", () => { if (wiz) { cancelPending(); wiz = null; loadView(); } });

// ── Pages ─────────────────────────────────────────────────────────────────

async function refreshNode(ev) {
  const n = state.current;
  const button = ev.currentTarget;
  button.disabled = true;
  try {
    await api(`/api/nodes/${encodeURIComponent(n.controller)}/${n.id}/refresh`, { method: "POST" });
    toast(n.sleeping ? `${n.name}: sleeps, refreshed at its next wake-up` : `${n.name}: refreshed`);
  } catch (e) {
    toast(`${n.name}: ${e.message}`);
  } finally {
    button.disabled = false;
    await loadView();
  }
}

$("#refresh-all").addEventListener("click", async (ev) => {
  const button = ev.currentTarget;
  button.disabled = true;
  button.textContent = "Refreshing…";
  try {
    await api("/api/refresh", { method: "POST" });
    toast("Refreshed every node that can be reached; sleeping ones at their next wake-up");
  } catch (e) {
    toast(e.message);
  } finally {
    button.disabled = false;
    button.textContent = "Refresh all";
    await loadNodes();
    await loadView();
  }
});

function drawNodes() {
  $("#nodes").replaceChildren(...state.nodes.map((n) => {
    const active = state.current && state.current.id === n.id && state.current.controller === n.controller;
    return el("button", {
      type: "button",
      class: `list-group-item list-group-item-action vstack gap-1 text-start ${active ? "active" : ""}`,
      "aria-current": active ? "true" : null,
      onclick: () => { state.current = n; state.tab = 0; drawNodes(); loadView(); if ($("#log-node").checked) redrawLog(); },
    },
    el("span", { class: "fw-semibold" }, `${n.id} · ${n.name}`),
    el("small", { class: "d-flex flex-wrap align-items-center gap-3" },
      el("span", { class: `badge badge-subtle ${n.status === "Dead" ? "theme-danger" : n.status === "Alive" || n.status === "Awake" ? "theme-success" : "theme-secondary"}` }, n.status.toLowerCase()),
      n.waitingForWakeUp ? el("span", { class: "badge badge-subtle theme-warning" }, "waiting for wake-up") : null,
      el("span", {}, [n.ready ? "ready" : "not interviewed", n.deviceId ?? "no device file"].join(" · "))));
  }));
}

function activityFeed(open) {
  const items = state.activity[nodeKey(state.current.controller, state.current.id)] ?? [];
  return el("details", { class: "card card-subtle", open: open || null },
    el("summary", { class: "card-body py-3 fs-sm fw-semibold" }, `Activity (${items.length})`),
    el("div", { class: "card-body pt-0 activity fs-sm" },
      items.length
        ? items.map((a) => el("div", { class: fresh(a) }, el("span", { class: "t" }, clock(a.time)), a.text))
        : el("span", { class: "fg-3" }, "Nothing from this node since the page opened.")));
}

function drawView() {
  const v = state.view;
  const host = $("#node");
  if (!v) { host.replaceChildren(el("p", { class: "fg-3" }, "Pick a node.")); return; }
  const tab = v.views[state.tab] ?? v.views[0];
  const activityOpen = host.querySelector("details")?.open ?? false;
  host.replaceChildren(el("div", { class: "vstack gap-7" },
    el("div", { class: "vstack gap-3" },
      el("h1", { class: "fs-2xl mb-0" }, v.name),
      el("div", { class: "d-flex flex-wrap align-items-center gap-3 fs-sm fg-3" },
        el("span", {}, v.deviceId ? `Device file ${v.deviceId}` : "No device file"),
        el("span", { class: "badge badge-outline theme-secondary" }, v.isGeneric ? "generic view" : "app file view"),
        v.category ? el("span", {}, v.category) : null,
        el("button", { type: "button", class: "btn btn-sm btn-outline theme-secondary", onclick: refreshNode, title: "Read this node's changing values again" }, "Refresh"))),
    activityFeed(activityOpen),
    v.views.length > 1
      ? el("div", { class: "nav nav-underline", role: "tablist" }, v.views.map((view, i) => el("button", {
          type: "button", role: "tab", class: `nav-link ${view === tab ? "active" : ""}`, "aria-selected": view === tab ? "true" : "false",
          onclick: () => { state.tab = i; drawView(); },
        }, view.title)))
      : null,
    tab
      ? el("div", { class: "contains-inline" }, el("div", { class: "grid gap-5" }, tab.widgets.map(render)))
      : el("p", { class: "fg-3" }, "Nothing to show yet: the node has no values.")));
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
  if (wiz) drawWizard();
}

async function loadNodes() {
  const [controllers, nodes] = await Promise.all([api("/api/controllers"), api("/api/nodes")]);
  $("#controllers").textContent = controllers.map((c) => c.health).join(" | "); // the health text starts with the name
  state.nodes = nodes;
  drawNodes();
}

function describe(e) {
  const short = (v) => (typeof v === "object" && v !== null ? JSON.stringify(v) : String(v));
  switch (e.type) {
    case "feature": return `${e.feature}: ${e.name}${e.data ? " " + short(e.data) : ""}`;
    case "notification": return `event ${e.commandClass} · ${e.property}${e.key ? " · " + e.key : ""} = ${short(e.value)}`;
    case "value": return `${e.commandClass} · ${e.property}${e.key ? " · " + e.key : ""} = ${short(e.value)}`;
    case "status": return `status: ${e.status.toLowerCase()}`;
    case "ready": return "interview complete";
    case "refreshed": return e.success ? "values refreshed" : `refresh incomplete: ${e.error}`;
    default: return null;
  }
}

function remember(e) {
  if (e.nodeId === undefined) return;
  const key = nodeKey(e.controller, e.nodeId);
  const text = describe(e);
  if (text) (state.activity[key] ??= []).unshift({ time: e.time ?? new Date().toISOString(), at: Date.now(), text });
  if (state.activity[key]?.length > 50) state.activity[key].length = 50;
  if (e.type === "feature" && (e.name === "credentialRead" || e.name === "credentialUsed")) {
    const used = e.name === "credentialUsed";
    (state.scans[key] ??= []).unshift({ feature: e.feature, time: e.time, at: Date.now(), data: e.data, used });
    const n = state.nodes.find((x) => x.controller === e.controller && x.id === e.nodeId);
    const c = state.current;
    if (!wiz && (!c || nodeKey(c.controller, c.id) !== key))
      toast(`${n?.name ?? "Node " + e.nodeId}: ${used ? `slot ${e.data?.slot} used` : `scanned ${e.data?.credential}`}`);
  }
  wizardEvent(e);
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
  const t = new Date(line.time);
  return el("div", { class: line.level },
    el("span", { class: "t" }, t.toLocaleTimeString([], { hour12: false }) + "." + String(t.getMilliseconds()).padStart(3, "0")),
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
  $("#log-toggle").onclick = () => {
    const collapsed = $("#log").classList.toggle("collapsed");
    $("#log-arrow").textContent = collapsed ? "▲" : "▼";
    if (!collapsed) redrawLog();
  };
  for (const id of ["#log-level", "#log-node", "#log-filter", "#log-pause"]) $(id).addEventListener("input", redrawLog);
  $("#log-clear").onclick = () => { log.lines = []; $("#log-count").textContent = 0; redrawLog(); };
}

// ── Serial monitor ────────────────────────────────────────────────────────
// Every frame on the wire (the "serial" events of /api/stream) and every node command the driver decoded, newest at the bottom.

const serial = { lines: [], max: 5000, shown: 1000, nodes: new Set() };
const serialVisible = () => !$("#page-serial").hidden;

function serialMatches(line) {
  if (line.kind === "handshake" && !$("#serial-handshakes").checked) return false;
  if (line.kind === "command" && !$("#serial-commands").checked) return false;
  if ((line.kind === "frame" || line.kind === "discarded") && !$("#serial-frames").checked) return false;
  const node = $("#serial-node").value;
  if (node && String(line.nodeId ?? "") !== node) return false;
  const f = $("#serial-filter").value.trim().toLowerCase();
  return !f || line.summary.toLowerCase().includes(f) || line.hex.toLowerCase().includes(f);
}

function serialRow(line) {
  const t = new Date(line.time);
  const inbound = line.direction === "in";
  return el("tr", { class: `k-${line.kind}` },
    el("td", {}, t.toLocaleTimeString([], { hour12: false }) + "." + String(t.getMilliseconds()).padStart(3, "0")),
    el("td", { class: inbound ? "dir-in" : "dir-out", title: inbound ? "in" : "out" }, inbound ? "«" : "»"),
    el("td", {}, el("span", { class: `badge ${line.kind === "command" ? "theme-info" : line.kind === "discarded" ? "theme-danger" : "badge-subtle theme-secondary"}` }, line.kind)),
    el("td", {}, line.nodeId ?? ""),
    el("td", { class: "what" }, line.summary),
    el("td", { class: "hex" }, line.hex));
}

function redrawSerial() {
  if (!serialVisible()) return;
  $(".serial-table").classList.toggle("with-hex", $("#serial-hex").checked);
  $("#serial-rows").replaceChildren(...serial.lines.filter(serialMatches).slice(-serial.shown).map(serialRow));
  const box = $("#serial-box");
  box.scrollTop = box.scrollHeight;
}

function addSerial(line) {
  serial.lines.push(line);
  if (serial.lines.length > serial.max) serial.lines.splice(0, serial.lines.length - serial.max);
  $("#serial-count").textContent = `${serial.lines.length} lines`;
  if (line.nodeId != null && !serial.nodes.has(line.nodeId)) {
    serial.nodes.add(line.nodeId);
    const select = $("#serial-node");
    const options = [...serial.nodes].sort((a, b) => a - b).map((id) => el("option", { value: id, selected: select.value === String(id) }, `Node ${id}`));
    select.replaceChildren(el("option", { value: "" }, "All"), ...options);
  }
  if (serial.paused || !serialVisible() || !serialMatches(line)) return;
  const box = $("#serial-box");
  const atBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 40;
  const rows = $("#serial-rows");
  rows.append(serialRow(line));
  while (rows.childElementCount > serial.shown) rows.firstChild.remove();
  if (atBottom) box.scrollTop = box.scrollHeight;
}

async function startSerial() {
  for (const line of await api("/api/serial/recent")) addSerial(line);
  for (const id of ["#serial-commands", "#serial-frames", "#serial-handshakes", "#serial-hex", "#serial-node", "#serial-filter"])
    $(id).addEventListener("input", redrawSerial);
  $("#serial-pause").onclick = () => {
    serial.paused = !serial.paused;
    $("#serial-pause").textContent = serial.paused ? "Resume" : "Pause";
    if (!serial.paused) redrawSerial();
  };
  $("#serial-clear").onclick = () => { serial.lines = []; $("#serial-count").textContent = "0 lines"; redrawSerial(); };
}

const PAGES = ["devices", "mesh", "battery", "serial"];
function showPage(name, push = true) {
  if (!PAGES.includes(name)) name = "devices";
  for (const p of PAGES) {
    $(`#page-${p}`).hidden = p !== name;
    $(`#go-${p}`).classList.toggle("active", p === name);
    $(`#go-${p}`).setAttribute("aria-selected", String(p === name));
  }
  if (push && location.hash !== `#${name}`) history.replaceState(null, "", `#${name}`);
  document.title = `CL.ZWave · ${$(`#go-${name}`).textContent}`;
  if (name === "serial") redrawSerial();
  if (name === "mesh") showMesh().catch((e) => toast(e.message));
  if (name === "battery") showBattery();
}

for (const p of PAGES) $(`#go-${p}`).addEventListener("click", () => showPage(p));
addEventListener("hashchange", () => showPage(location.hash.slice(1), false));

// ── Start ─────────────────────────────────────────────────────────────────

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
  const shared = { api, el, ago, toast, state };
  initMesh(shared);
  initBattery(shared);
  const mode = $("#mode");
  mode.textContent = state.info.allowWrites ? "writes allowed" : "read-only";
  mode.className = `badge ${state.info.allowWrites ? "theme-warning" : "badge-subtle theme-secondary"}`;
  if (state.info.deviceFileErrors.length) toast(`Device file problems: ${state.info.deviceFileErrors.join("; ")}`);
  await loadNodes();
  await Promise.all([
    startLog().catch((e) => toast(`Live log: ${e.message}`)),
    startSerial().catch((e) => toast(`Serial monitor: ${e.message}`)),
  ]);
  $("#serial-file").textContent = state.info.serialLogs?.length
    ? `Also written to ${state.info.serialLogs.join(", ")}`
    : "Not written to a file (set serialLog: true on the controller to keep a log).";
  // One stream for everything: a browser opens at most six connections to a host, shared by all its tabs.
  const stream = new EventSource("/api/stream");
  stream.addEventListener("log", (m) => addLog(JSON.parse(m.data)));
  stream.addEventListener("serial", (m) => addSerial(JSON.parse(m.data)));
  stream.addEventListener("mesh", (m) => meshEvent("mesh", JSON.parse(m.data)));
  stream.addEventListener("heal", (m) => meshEvent("heal", JSON.parse(m.data)));
  stream.addEventListener("event", (m) => {
    batteryEvent();
    const e = JSON.parse(m.data);
    remember(e);
    const c = state.current;
    scheduleRefresh(c && e.controller === c.controller && e.nodeId === c.id);
  });
  addEventListener("pagehide", () => stream.close());
  showPage(location.hash.slice(1), false);
}

start().catch((e) => toast(e.message));
