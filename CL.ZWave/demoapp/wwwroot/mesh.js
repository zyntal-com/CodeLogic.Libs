// Mesh page: the network drawn as an SVG (own renderer, no library), what the analyzer found, and healing.
// Everything it shows comes from /api/mesh/{controller}; the analysis (findings, score, links) is computed by the library.
let ctx; // { api, el, ago, toast, state }
const NS = "http://www.w3.org/2000/svg";
const svg = (tag, attrs = {}, ...kids) => {
  const e = document.createElementNS(NS, tag);
  for (const [k, v] of Object.entries(attrs)) if (v !== undefined && v !== null && v !== false) e.setAttribute(k, v === true ? "" : v);
  for (const k of kids.flat()) if (k) e.append(k);
  return e;
};
const $ = (s) => document.querySelector(s);
const el = (...a) => ctx.el(...a);
const RATES = { 1: "9.6 kbit/s", 2: "40 kbit/s", 3: "100 kbit/s", 4: "Long Range" };
const SEV = { problem: "danger", warning: "warning", info: "secondary" };
const ACTIONS = {
  refreshNeighbors: "Read neighbour tables",
  updateNeighbors: "Update neighbours",
  rebuildRoutes: "Rebuild routes",
  addRepeater: "Add a repeater (mains-powered)",
  moveNode: "Move the node closer",
  checkPower: "Check power / battery",
};

const m = { data: null, controller: null, layout: localStorage.getItem("mesh.layout") ?? "rings", sel: null, pos: {}, pins: {}, view: { x: 0, y: 0, w: 800, h: 600 }, heal: null, tests: {}, svg: null };
const pinKey = () => `mesh.pins.${m.controller}`;
const nodesOf = () => m.data.snapshot.nodes;
const hopsOf = (id) => m.data.analysis.nodes.find((n) => n.id === id)?.hops ?? null;
const sevOf = (id) => m.data.analysis.nodes.find((n) => n.id === id)?.worst;
const btn = (cls, text, onclick, extra = {}) => el("button", { type: "button", class: cls, onclick, ...extra }, text);
const writes = () => ctx.state.info?.allowWrites;

export function initMesh(c) {
  ctx = c;
  $("#mesh-layout").value = m.layout;
  $("#mesh-layout").onchange = (e) => { m.layout = e.target.value; localStorage.setItem("mesh.layout", m.layout); place(true); draw(); };
  $("#mesh-refresh").onclick = refreshNeighbors;
  $("#mesh-fit").onclick = () => { fit(); applyView(); };
  $("#mesh-unpin").onclick = () => { m.pins = {}; localStorage.removeItem(pinKey()); place(true); draw(); };
  $("#mesh-search").oninput = draw;
  for (const id of ["mesh-neighbors", "mesh-routes", "mesh-backup"]) $(`#${id}`).onchange = draw;
  wirePanZoom();
  $("#heal-form").onsubmit = (e) => { e.preventDefault(); saveSchedule(); };
  $("#heal-now").onclick = () => ask("Heal the whole network?", "Every node gets a neighbour update and new routes. Battery nodes are done when they wake up (press their button to speed it up). This writes to the controller and the nodes.", () => startHeal({}));
  $("#heal-flagged").onclick = () => ask("Heal the flagged nodes?", "Only nodes the analysis suggests a rebuild for. This writes to the controller and the nodes.", () => startHeal({ onlyFlagged: true }));
  $("#heal-cancel").onclick = () => ctx.api("/api/heal", { method: "DELETE" }).catch((e) => ctx.toast(e.message));
}

export async function showMesh() {
  if (!m.controller) m.controller = (await ctx.api("/api/controllers"))[0]?.name ?? null;
  await load();
  await loadHeal();
}

export function meshEvent(kind, e) {
  if (kind === "heal") { m.heal = e; renderHeal(); if (!e.running) load(); return; }
  if ($("#page-mesh").hidden) return;
  clearTimeout(meshEvent.t);
  meshEvent.t = setTimeout(load, 800);
}

async function load() {
  if (!m.controller) return;
  try {
    m.data = await ctx.api(`/api/mesh/${encodeURIComponent(m.controller)}`);
  } catch (e) {
    $("#mesh-svg-wrap").replaceChildren(el("p", { class: "p-5 fg-3" }, e.message));
    return;
  }
  m.pins = JSON.parse(localStorage.getItem(pinKey()) ?? "{}");
  if (nodesOf().some((n) => !m.pos[n.id])) place(true);
  draw();
  renderPanels();
}

// ── Layout ─────────────────────────────────────────────────────────────────
function place(reset) {
  const nodes = nodesOf();
  const ctl = m.data.snapshot.controllerId;
  const pos = reset ? {} : m.pos;
  if (m.layout === "rings") {
    const byRing = new Map();
    for (const n of nodes) if (n.id !== ctl) { const h = hopsOf(n.id) ?? 99; byRing.set(h, [...(byRing.get(h) ?? []), n.id]); }
    [...byRing.keys()].sort((a, b) => a - b).forEach((r, ri) => {
      const ids = byRing.get(r).sort((a, b) => a - b);
      ids.forEach((id, i) => {
        const a = -Math.PI / 2 + (2 * Math.PI * (i + 0.5 * (ri % 2))) / ids.length;
        pos[id] = { x: Math.cos(a) * (150 + ri * 130), y: Math.sin(a) * (150 + ri * 130) };
      });
    });
    pos[ctl] = { x: 0, y: 0 };
  } else {
    force(pos, nodes, ctl);
  }
  for (const [id, p] of Object.entries(m.pins)) pos[id] = { ...p };
  m.pos = pos;
  fit();
}

// A small spring layout: neighbour links pull, every pair pushes, run to rest once (no jitter afterwards).
function force(pos, nodes, ctl) {
  const ids = nodes.map((n) => n.id);
  ids.forEach((id, i) => { if (!pos[id]) { const a = (i / ids.length) * 2 * Math.PI; pos[id] = { x: Math.cos(a) * 200, y: Math.sin(a) * 200 }; } });
  const edges = m.data.analysis.links.filter((l) => l.kind === "neighbor" || l.kind === "main");
  for (let it = 0; it < 300; it++) {
    const f = Object.fromEntries(ids.map((id) => [id, { x: 0, y: 0 }]));
    for (const a of ids) for (const b of ids) if (a < b) {
      const dx = pos[a].x - pos[b].x, dy = pos[a].y - pos[b].y, d = Math.hypot(dx, dy) || 0.1, push = 26000 / (d * d);
      f[a].x += (dx / d) * push; f[a].y += (dy / d) * push; f[b].x -= (dx / d) * push; f[b].y -= (dy / d) * push;
    }
    for (const l of edges) {
      const a = pos[l.from], b = pos[l.to];
      if (!a || !b) continue;
      const dx = b.x - a.x, dy = b.y - a.y, d = Math.hypot(dx, dy) || 0.1, pull = (d - 170) * 0.02;
      f[l.from].x += (dx / d) * pull; f[l.from].y += (dy / d) * pull; f[l.to].x -= (dx / d) * pull; f[l.to].y -= (dy / d) * pull;
    }
    for (const id of ids) {
      f[id].x -= pos[id].x * 0.004; f[id].y -= pos[id].y * 0.004;
      if (!m.pins[id]) { pos[id].x += Math.max(-12, Math.min(12, f[id].x)); pos[id].y += Math.max(-12, Math.min(12, f[id].y)); }
    }
  }
}

function fit() {
  const ps = Object.values(m.pos);
  if (!ps.length) return;
  const minX = Math.min(...ps.map((p) => p.x)) - 90, maxX = Math.max(...ps.map((p) => p.x)) + 90;
  const minY = Math.min(...ps.map((p) => p.y)) - 90, maxY = Math.max(...ps.map((p) => p.y)) + 90;
  m.view = { x: minX, y: minY, w: maxX - minX, h: maxY - minY };
}

// ── Drawing ────────────────────────────────────────────────────────────────
function shape(n, r) {
  if (n.isController) {
    const pts = Array.from({ length: 10 }, (_, i) => { const a = -Math.PI / 2 + (i * Math.PI) / 5, rr = i % 2 ? r * 0.55 : r * 1.15; return `${Math.cos(a) * rr},${Math.sin(a) * rr}`; });
    return svg("polygon", { points: pts.join(" ") });
  }
  if (n.isSleeping || !n.isRepeater) return svg("rect", { x: -r * 0.9, y: -r * 0.9, width: r * 1.8, height: r * 1.8, rx: 5 });
  const pts = Array.from({ length: 6 }, (_, i) => { const a = (i * Math.PI) / 3; return `${Math.cos(a) * r},${Math.sin(a) * r}`; });
  return svg("polygon", { points: pts.join(" ") });
}

function draw() {
  if (!m.data) return;
  const { snapshot, analysis } = m.data;
  const q = $("#mesh-search").value.trim().toLowerCase();
  const showN = $("#mesh-neighbors").checked, showR = $("#mesh-routes").checked, showB = $("#mesh-backup").checked;
  const sel = m.sel;
  const related = new Set();
  if (sel) for (const l of analysis.links) if (l.from === sel || l.to === sel || l.routesOf.includes(sel)) { related.add(l.from); related.add(l.to); }
  const root = svg("svg", { class: "mesh-svg", viewBox: `${m.view.x} ${m.view.y} ${m.view.w} ${m.view.h}`, role: "img", "aria-label": "Network graph" });
  const links = svg("g"), labels = svg("g"), nodesG = svg("g");
  const faded = (l) => sel && !(l.from === sel || l.to === sel || l.routesOf.includes(sel));
  for (const l of analysis.links) {
    const a = m.pos[l.from], b = m.pos[l.to];
    if (!a || !b) continue;
    if ((l.kind === "neighbor" && !showN) || (l.kind === "main" && !showR) || (l.kind === "backup" && !showB)) continue;
    const line = svg("line", { x1: a.x, y1: a.y, x2: b.x, y2: b.y, class: `link ${l.kind} ${l.oneWay ? "oneway" : ""} ${l.dataRate ? `rate-${l.dataRate}` : ""} ${faded(l) ? "faded" : ""}` });
    line.append(svg("title", {}, linkTitle(l)));
    links.append(line);
    if (l.kind === "main" && l.rssi != null && !faded(l))
      labels.append(svg("text", { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 - 5, class: `rssi ${l.rssi <= -85 ? "weak" : ""}` }, `${l.rssi}`));
  }
  for (const n of snapshot.nodes) {
    const p = m.pos[n.id];
    if (!p) continue;
    const hops = n.isController ? 0 : hopsOf(n.id);
    const match = q && (n.name.toLowerCase().includes(q) || String(n.id) === q);
    const dim = (sel && sel !== n.id && !related.has(n.id)) || (q && !match);
    const g = svg("g", { class: `node hop-${hops ?? "x"} ${n.status.toLowerCase()} ${n.isController ? "" : sevOf(n.id) ?? ""} ${sel === n.id ? "selected" : ""} ${dim ? "faded" : ""} ${m.pins[n.id] ? "pinned" : ""}`, transform: `translate(${p.x} ${p.y})`, tabindex: 0, role: "button", "aria-label": `${n.name}, node ${n.id}` });
    g.append(svg("circle", { r: 26, class: "ring" }), shape(n, 19), svg("text", { class: "id", y: 5 }, n.isController ? "★" : n.id));
    if (n.batteryPercent != null) g.append(svg("text", { class: `bat ${n.batteryPercent <= 20 ? "low" : ""}`, y: 42 }, `${n.batteryPercent}%`));
    if (n.moveSuspicion) g.append(svg("text", { class: "moved", x: 22, y: -18 }, "↻"));
    g.append(svg("title", {}, `${n.name} (node ${n.id})`));
    const choose = () => { m.sel = m.sel === n.id ? null : n.id; draw(); renderPanels(); };
    g.addEventListener("click", () => { if (!g.dragged) choose(); });
    g.addEventListener("keydown", (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); choose(); } });
    drag(g, n.id);
    nodesG.append(g);
  }
  root.append(links, labels, nodesG);
  $("#mesh-svg-wrap").replaceChildren(root);
  m.svg = root;
  $("#mesh-hint").textContent = m.layout === "rings" ? "Rings = hops from the controller. Drag a node to pin it." : "Force layout. Drag a node to pin it.";
}

function linkTitle(l) {
  const kind = { neighbor: "Neighbours", main: "Last working route", backup: "Route before that", failed: "Failed hop" }[l.kind];
  const bits = [`${kind}: node ${l.from} ↔ node ${l.to}`];
  if (l.oneWay) bits.push("only one of them lists the other");
  if (l.rssi != null) bits.push(`${l.rssi} dBm`);
  if (l.dataRate) bits.push(RATES[l.dataRate] ?? `rate ${l.dataRate}`);
  if (l.routesOf.length) bits.push(`used by node ${l.routesOf.join(", ")}`);
  return bits.join(" · ");
}

// ── Pan, zoom, drag ────────────────────────────────────────────────────────
function toSvg(clientX, clientY) {
  const r = m.svg.getBoundingClientRect();
  const k = Math.max(m.view.w / r.width, m.view.h / r.height);
  const offX = (r.width - m.view.w / k) / 2, offY = (r.height - m.view.h / k) / 2;
  return { x: m.view.x + (clientX - r.left - offX) * k, y: m.view.y + (clientY - r.top - offY) * k };
}
function applyView() { m.svg?.setAttribute("viewBox", `${m.view.x} ${m.view.y} ${m.view.w} ${m.view.h}`); }
function wirePanZoom() {
  const wrap = $("#mesh-svg-wrap");
  wrap.addEventListener("wheel", (e) => {
    if (!m.svg) return;
    e.preventDefault();
    const p = toSvg(e.clientX, e.clientY), f = e.deltaY > 0 ? 1.15 : 1 / 1.15;
    m.view = { x: p.x - (p.x - m.view.x) * f, y: p.y - (p.y - m.view.y) * f, w: m.view.w * f, h: m.view.h * f };
    applyView();
  }, { passive: false });
  let pan = null;
  wrap.addEventListener("pointerdown", (e) => { if (e.target.closest(".node")) return; pan = { x: e.clientX, y: e.clientY, v: { ...m.view } }; wrap.setPointerCapture(e.pointerId); });
  wrap.addEventListener("pointermove", (e) => {
    if (!pan) return;
    const r = m.svg.getBoundingClientRect(), k = Math.max(pan.v.w / r.width, pan.v.h / r.height);
    m.view = { ...pan.v, x: pan.v.x - (e.clientX - pan.x) * k, y: pan.v.y - (e.clientY - pan.y) * k };
    applyView();
  });
  wrap.addEventListener("pointerup", () => { pan = null; });
}

// Dragging moves the node's group directly (no redraw until it is dropped), then pins it.
function drag(g, id) {
  g.addEventListener("pointerdown", (e) => {
    e.stopPropagation();
    g.setPointerCapture(e.pointerId);
    g.dragged = false;
    const start = { x: e.clientX, y: e.clientY };
    const move = (ev) => {
      if (!g.dragged && Math.hypot(ev.clientX - start.x, ev.clientY - start.y) < 4) return;
      g.dragged = true;
      const p = toSvg(ev.clientX, ev.clientY);
      m.pos[id] = { x: p.x, y: p.y };
      g.setAttribute("transform", `translate(${p.x} ${p.y})`);
    };
    const up = () => {
      g.removeEventListener("pointermove", move);
      g.removeEventListener("pointerup", up);
      if (g.dragged) { m.pins[id] = { ...m.pos[id] }; localStorage.setItem(pinKey(), JSON.stringify(m.pins)); setTimeout(draw, 0); }
    };
    g.addEventListener("pointermove", move);
    g.addEventListener("pointerup", up);
  });
}

// ── Panels ─────────────────────────────────────────────────────────────────
function renderPanels() { renderScore(); renderFindings(); renderNode(); }

function renderScore() {
  const a = m.data.analysis;
  const theme = a.score >= 85 ? "success" : a.score >= 60 ? "warning" : "danger";
  const counts = { problem: 0, warning: 0, info: 0 };
  for (const f of a.findings) counts[f.severity]++;
  const age = nodesOf().map((n) => n.neighborsUpdatedAt).filter(Boolean).sort()[0];
  $("#mesh-score").replaceChildren(
    el("span", { class: `badge theme-${theme} fs-5` }, `${a.score}`),
    el("div", { class: "d-flex flex-column" },
      el("span", { class: "fw-semibold" }, "Mesh health"),
      el("small", { class: "fg-3" }, `${counts.problem} problems · ${counts.warning} warnings · ${counts.info} notes`),
      el("small", { class: "fg-3" }, age ? `Oldest neighbour table read ${ctx.ago(age)}` : "Neighbour tables not read yet")));
}

function renderFindings() {
  const box = $("#mesh-findings");
  const list = m.data.analysis.findings;
  if (!list.length) { box.replaceChildren(el("p", { class: "fg-3 mb-0" }, "Nothing to remark. The mesh looks healthy.")); return; }
  const off = writes() ? {} : { disabled: true, title: "Start the demo with --allow-writes" };
  box.replaceChildren(...list.map((f) => {
    const node = f.nodes[0];
    const canAct = ["rebuildRoutes", "updateNeighbors"].includes(f.action) && node;
    return el("div", { class: `finding sev-${f.severity}`, tabindex: 0, role: "button", onclick: () => { if (node) { m.sel = node; draw(); renderPanels(); } } },
      el("div", { class: "d-flex align-items-start gap-3" },
        el("span", { class: `badge theme-${SEV[f.severity]}` }, f.severity),
        el("div", { class: "flex-fill" },
          el("div", { class: "fw-semibold" }, f.title),
          el("small", { class: "fg-2 d-block" }, f.why),
          el("small", { class: "fg-3 d-block mt-1" }, `Suggested: ${ACTIONS[f.action] ?? f.action}`),
          canAct ? el("div", { class: "mt-2 d-flex gap-3" },
            btn("btn btn-sm btn-outline theme-primary", f.action === "rebuildRoutes" ? "Rebuild routes…" : "Update neighbours…", (ev) => { ev.stopPropagation(); askRebuild(node); }, off),
            f.code === "moved" ? btn("btn btn-sm btn-outline theme-secondary", "It did not move", (ev) => { ev.stopPropagation(); dismissMove(node); }) : null) : null)));
  }));
}

function renderNode() {
  const box = $("#mesh-node");
  const n = nodesOf().find((x) => x.id === m.sel);
  if (!n) { box.replaceChildren(el("p", { class: "fg-3 mb-0" }, "Click a node to see its routes and neighbours.")); return; }
  const a = m.data.analysis.nodes.find((x) => x.id === n.id);
  const s = n.statistics ?? {};
  const route = (r, label) => r && el("div", { class: "mb-2" },
    el("div", { class: "fw-semibold fs-sm" }, label),
    el("div", {}, `Controller → ${(r.repeaters ?? []).map((x) => `${x} → `).join("")}${n.id} · ${RATES[r.dataRate] ?? ""}`),
    el("small", { class: "fg-3" }, [r.rssi != null && r.rssi < 125 ? `ack ${r.rssi} dBm` : null, ...(r.repeaterRssi ?? []).map((x, i) => `hop ${i + 1}: ${x < 125 ? `${x} dBm` : "?"}`)].filter(Boolean).join(" · ")));
  const rows = [
    ["Type", n.isController ? "Controller" : n.isSleeping ? "Battery (sleeps)" : n.isRepeater ? "Mains, repeats" : "Mains, no repeating"],
    ["Status", n.status],
    n.batteryPercent != null ? ["Battery", `${n.batteryPercent}%`] : null,
    n.lastSeen ? ["Last heard", ctx.ago(n.lastSeen)] : null,
    a ? ["Hops", a.hops == null ? "unknown" : `${a.hops}${a.hopsEstimated ? " (estimated)" : ""}`] : null,
    a ? ["Score", a.score] : null,
    ["Neighbours", n.neighbors ? (n.neighbors.length ? n.neighbors.join(", ") : "none") : "not read"],
    s.commandsTx != null ? ["Frames", `${s.commandsTx} sent · ${s.commandsDroppedTx} lost · ${s.commandsRx} received`] : null,
    s.roundTripMs ? ["Round trip", `${s.roundTripMs} ms`] : null,
  ].filter(Boolean);
  const t = m.tests[n.id];
  const sleepingOff = n.isSleeping && n.status !== "awake" ? { disabled: true, title: "Wake the node first" } : {};
  box.replaceChildren(
    el("div", { class: "d-flex justify-content-between align-items-start" },
      el("h3", { class: "fs-6 fw-semibold mb-2" }, `${n.name} · node ${n.id}`),
      btn("btn-close", "", () => { m.sel = null; draw(); renderPanels(); }, { "aria-label": "Close" })),
    n.moveSuspicion ? el("div", { class: "alert theme-warning mb-3" }, el("div", {}, el("strong", {}, "Probably moved. "), (n.moveSuspicion.reasons ?? []).join(" "), " Rebuilding its routes teaches the network where it is now.")) : null,
    el("dl", { class: "row mb-2" }, ...rows.flatMap(([k, v]) => [el("dt", { class: "col-4 fw-normal fg-3" }, k), el("dd", { class: "col-8 mb-1" }, String(v))])),
    route(s.lwr, "Last working route"), route(s.nlwr, "Route before that"),
    n.isController ? null : el("div", { class: "d-flex flex-wrap gap-3 mt-2" },
      btn("btn btn-sm btn-outline theme-primary", "Test link", () => linkTest(n.id), sleepingOff),
      btn("btn btn-sm btn-outline theme-secondary", "Rebuild routes…", () => askRebuild(n.id), writes() ? {} : { disabled: true, title: "Start the demo with --allow-writes" }),
      n.moveSuspicion ? btn("btn btn-sm btn-outline theme-secondary", "It did not move", () => dismissMove(n.id)) : null),
    t ? el("div", { class: "mt-3 fs-sm" }, t === "running" ? "Testing…" : t.error ? t.error :
      `${t.acknowledged}/${t.sent} acknowledged${t.avgMs != null ? ` · ${t.minMs}/${t.avgMs}/${t.maxMs} ms (min/avg/max)` : ""}${t.rssi != null && t.rssi < 125 ? ` · ${t.rssi} dBm` : ""}`) : null);
}

async function linkTest(id) {
  m.tests[id] = "running";
  renderNode();
  try { m.tests[id] = await ctx.api(`/api/mesh/${encodeURIComponent(m.controller)}/nodes/${id}/link-test?count=5`, { method: "POST" }); }
  catch (e) { m.tests[id] = { error: e.message }; }
  await load();
}

async function refreshNeighbors() {
  const b = $("#mesh-refresh");
  b.disabled = true;
  try { const r = await ctx.api(`/api/mesh/${encodeURIComponent(m.controller)}/neighbors/refresh`, { method: "POST" }); ctx.toast(`Read the neighbour tables of ${r.nodes} nodes.`); await load(); }
  catch (e) { ctx.toast(e.message); }
  finally { b.disabled = false; }
}

async function dismissMove(id) {
  try { await ctx.api(`/api/mesh/${encodeURIComponent(m.controller)}/nodes/${id}/dismiss-move`, { method: "POST" }); await load(); }
  catch (e) { ctx.toast(e.message); }
}

// An inline confirmation (no browser dialog) that says what will be written first.
function ask(title, body, run) {
  const box = $("#heal-confirm");
  box.hidden = false;
  box.replaceChildren(el("div", { class: "alert theme-warning" }, el("div", {},
    el("strong", {}, title), el("p", { class: "mb-2" }, body),
    el("div", { class: "d-flex gap-3" },
      btn("btn btn-sm theme-warning", "Yes, do it", async () => { box.hidden = true; await run(); }),
      btn("btn btn-sm btn-outline theme-secondary", "Cancel", () => { box.hidden = true; })))));
  box.scrollIntoView({ block: "nearest" });
}
const askRebuild = (id) => ask(`Rebuild the routes of node ${id}?`,
  `The node finds its neighbours again and gets new return routes. ${nodesOf().find((n) => n.id === id)?.isSleeping ? "It sleeps: the work starts when it wakes up (press its button to speed that up). " : ""}This writes to the controller and the node.`,
  () => startHeal({ nodes: [id] }));

// ── Heal ───────────────────────────────────────────────────────────────────
async function loadHeal() { try { m.heal = await ctx.api("/api/heal"); renderHeal(); } catch (e) { ctx.toast(e.message); } }

async function startHeal(body) {
  try { m.heal = await ctx.api(`/api/mesh/${encodeURIComponent(m.controller)}/heal`, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ confirm: true, includeSleeping: true, ...body }) }); renderHeal(); }
  catch (e) { ctx.toast(e.message); }
}

async function saveSchedule() {
  const days = [...document.querySelectorAll("#heal-days input:checked")].map((i) => Number(i.value));
  const body = { enabled: $("#heal-enabled").checked, time: $("#heal-time").value, days, onlyFlagged: $("#heal-only-flagged").checked, includeSleeping: $("#heal-sleeping").checked };
  try { m.heal = await ctx.api("/api/heal/schedule", { method: "PUT", headers: { "content-type": "application/json" }, body: JSON.stringify(body) }); ctx.toast("Schedule saved."); }
  catch (e) { ctx.toast(e.message); }
  renderHeal(true);
}

function renderHeal(force) {
  const h = m.heal;
  if (!h) return;
  const s = h.schedule;
  if (force || !document.activeElement?.closest("#heal-form")) {
    $("#heal-enabled").checked = s.enabled;
    $("#heal-time").value = s.time;
    $("#heal-only-flagged").checked = s.onlyFlagged;
    $("#heal-sleeping").checked = s.includeSleeping;
    for (const i of document.querySelectorAll("#heal-days input")) i.checked = s.days.includes(Number(i.value));
  }
  $("#heal-enabled").disabled = !h.allowWrites && !s.enabled;
  $("#heal-enabled").title = h.allowWrites ? "" : "Start the demo with --allow-writes";
  $("#heal-next").textContent = s.enabled ? (h.next ? `Next run ${new Date(h.next).toLocaleString()}` : "Next run: none") : "The schedule is off.";
  for (const id of ["heal-now", "heal-flagged"]) { $(`#${id}`).disabled = !h.allowWrites || h.running; $(`#${id}`).title = h.allowWrites ? "" : "Start the demo with --allow-writes"; }
  $("#heal-cancel").hidden = !h.running;
  const p = h.progress, last = h.last;
  const status = el("div", {});
  if (h.running) status.append(
    el("div", { class: "progress mb-2", role: "progressbar", "aria-label": "Heal progress" }, el("div", { class: "progress-bar", style: `width:${p && p.total ? Math.round((p.done / p.total) * 100) : 5}%` })),
    el("small", { class: "fg-2 d-block" }, p ? `${p.done}/${p.total} done${p.status ? ` · node ${p.nodeId}: ${p.status}` : ""}` : "Starting…"),
    p?.waiting?.length ? el("small", { class: "fg-3 d-block" }, `Waiting for ${p.waiting.join(", ")} to wake up (battery nodes are done at their next wake-up; the button on the node speeds it up).`) : null);
  else if (last) status.append(
    el("small", { class: "fg-3 d-block mb-1" }, `Last run (${last.trigger}) ${ctx.ago(last.started)}${last.cancelled ? " · cancelled" : ""}${last.error ? ` · ${last.error}` : ""}`),
    ...last.nodes.map((n) => el("div", { class: "fs-sm" }, el("span", { class: `badge theme-${n.status === "Succeeded" ? "success" : n.status === "Skipped" ? "secondary" : n.status === "Partial" ? "warning" : "danger"} me-2` }, n.status), `node ${n.nodeId}${n.message ? ` · ${n.message}` : ""}`)));
  else status.append(el("small", { class: "fg-3" }, "No heal has run yet."));
  $("#heal-status").replaceChildren(status);
}
