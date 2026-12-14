// Battery page: every battery device in one table, lowest charge first, with how long since it was heard.
let ctx;
const $ = (s) => document.querySelector(s);
const state = { rows: [], sort: "battery" };

export function initBattery(c) {
  ctx = c;
  $("#battery-sort").onchange = (e) => { state.sort = e.target.value; render(); };
  $("#battery-low").onchange = render;
}

export async function showBattery() {
  try { state.rows = await ctx.api("/api/battery"); } catch (e) { ctx.toast(e.message); return; }
  render();
}

export function batteryEvent() {
  if ($("#page-battery").hidden) return;
  clearTimeout(batteryEvent.t);
  batteryEvent.t = setTimeout(showBattery, 1500);
}

const LOW = 20;
const theme = (b) => (b == null ? "secondary" : b <= 10 ? "danger" : b <= LOW ? "warning" : "success");
const every = (s) => (s ? (s >= 3600 ? `${+(s / 3600).toFixed(1)} h` : `${Math.round(s / 60)} min`) : "unknown");

function render() {
  const { el } = ctx;
  let rows = [...state.rows];
  if ($("#battery-low").checked) rows = rows.filter((r) => r.battery != null && r.battery <= LOW);
  const by = {
    battery: (a, b) => (a.battery ?? 101) - (b.battery ?? 101),
    seen: (a, b) => (a.lastSeen ?? "").localeCompare(b.lastSeen ?? ""),
    node: (a, b) => a.id - b.id,
  }[state.sort];
  rows.sort(by);
  const low = state.rows.filter((r) => r.battery != null && r.battery <= LOW).length;
  const quiet = state.rows.filter((r) => r.findings.some((f) => f.code === "missed-wake-ups")).length;
  $("#battery-summary").replaceChildren(
    el("span", { class: "badge badge-subtle theme-secondary" }, `${state.rows.length} battery devices`),
    el("span", { class: `badge ${low ? "theme-warning" : "badge-subtle theme-secondary"}` }, `${low} low (≤ ${LOW}%)`),
    el("span", { class: `badge ${quiet ? "theme-warning" : "badge-subtle theme-secondary"}` }, `${quiet} stopped waking up`));
  $("#battery-rows").replaceChildren(...rows.map((r) => el("tr", {},
    el("td", {}, `${r.id}`),
    el("td", {}, r.name),
    el("td", { style: "min-width:10rem" }, r.battery == null ? el("span", { class: "fg-3" }, "unknown") :
      el("div", { class: "d-flex align-items-center gap-3" },
        el("div", { class: "progress flex-fill", role: "progressbar", "aria-label": `Battery ${r.battery}%`, "aria-valuenow": r.battery }, el("div", { class: `progress-bar theme-${theme(r.battery)}`, style: `width:${r.battery}%` })),
        el("span", { class: "fw-semibold" }, `${r.battery}%`))),
    el("td", {}, r.waiting ? el("span", { class: "badge theme-info" }, "waiting for wake-up") : el("span", { class: `badge ${r.status === "dead" ? "theme-danger" : "badge-subtle theme-secondary"}` }, r.status)),
    el("td", {}, r.lastSeen ? el("span", { class: "age", "data-updated": r.lastSeen, title: new Date(r.lastSeen).toLocaleString() }, ctx.ago(r.lastSeen)) : "never"),
    el("td", {}, every(r.wakeUpInterval)),
    el("td", {}, ...r.findings.map((f) => el("span", { class: `badge theme-${f.severity === "problem" ? "danger" : "warning"} me-1`, title: f.title }, f.code))))));
  if (!rows.length) $("#battery-rows").replaceChildren(el("tr", {}, el("td", { colspan: 7, class: "fg-3" }, "No battery devices to show.")));
}
