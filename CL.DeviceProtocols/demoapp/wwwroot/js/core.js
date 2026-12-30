// What every page uses: making elements, asking the server, what is known about the house, and messages.
import { Dialog, Menu, Range, Toast } from '../lib/bootstrap/bootstrap.bundle.min.js';

// el('button.btn-solid', { type: 'button', onclick }, 'Text', child): never from HTML, so names of devices cannot become code.
export function el(what, props, ...children) {
  const [tag, ...classes] = what.split('.');
  const e = document.createElement(tag || 'div');
  if (classes.length) e.className = classes.join(' ');
  if (props === null || props === undefined || props instanceof Node || typeof props !== 'object' || Array.isArray(props)) children.unshift(props);
  else for (const [k, v] of Object.entries(props)) {
    if (v === undefined || v === null || v === false) continue;
    if (k === 'class') e.className = `${e.className} ${v}`.trim();
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k in e && !['list', 'form', 'type', 'role'].includes(k) && !k.includes('-')) e[k] = v;
    else e.setAttribute(k, v === true ? '' : v);
  }
  add(e, children);
  return e;
}
export function add(parent, ...children) {
  for (const c of children.flat(Infinity)) if (c !== null && c !== undefined && c !== false) parent.append(c instanceof Node ? c : String(c));
  return parent;
}
export const icon = (name, extra = '') => {
  const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  s.setAttribute('class', `icon ${extra}`.trim());
  s.setAttribute('aria-hidden', 'true');
  const u = document.createElementNS('http://www.w3.org/2000/svg', 'use');
  u.setAttribute('href', `icons.svg#${name}`);
  s.append(u);
  return s;
};
let ids = 0;
export const newId = () => `x${++ids}`;

// ── The server ──────────────────────────────────────────────────────────
export class Refused extends Error { constructor(body, status) { super(body?.message || `It did not work (${status}).`); this.body = body; this.status = status; } }
export async function api(path, method = 'GET', body) {
  const r = await fetch(`/api/${path}`, { method, headers: method === 'GET' ? {} : { 'X-DeviceProtocols': '1', 'Content-Type': 'application/json' }, body: method === 'GET' || method === 'DELETE' ? undefined : JSON.stringify(body ?? {}) });
  const text = await r.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { /* not JSON */ }
  if (!r.ok) throw new Refused(data, r.status);
  return data;
}
export const post = (path, body) => api(path, 'POST', body);
// A file as it is.
export async function upload(path, file) {
  const r = await fetch(`/api/${path}`, { method: 'POST', headers: { 'X-DeviceProtocols': '1', 'Content-Type': 'application/octet-stream' }, body: file });
  const data = await r.json().catch(() => null);
  if (!r.ok) throw new Refused(data, r.status);
  return data;
}
export const pathOf = key => { const i = key.indexOf('/'); return `${encodeURIComponent(key.slice(0, i))}/${encodeURIComponent(key.slice(i + 1))}`; };

// Does something and tells how it ended. A button that is given cannot be pressed twice meanwhile.
export async function act(work, button) {
  if (button) button.disabled = true;
  try {
    const r = await work();
    if (r?.queued) toast(r.message, 'info');
    return r ?? true;
  } catch (e) {
    toast(e.message, 'danger');
    return null;
  } finally { if (button) button.disabled = false; }
}

export function toast(text, theme = 'success') {
  const t = el('div.toast', { role: theme === 'danger' ? 'alert' : 'status', 'aria-atomic': 'true', class: `theme-${theme}` },
    el('div.toast-body.d-flex.align-items-center.gap-4', icon({ danger: 'exclamation-triangle', info: 'info-circle', success: 'check-circle' }[theme] || 'bell'), el('span.flex-fill', text),
      el('button.btn-close', { type: 'button', 'data-bs-dismiss': 'toast', 'aria-label': 'Close' })));
  document.getElementById('toasts').append(t);
  t.addEventListener('hidden.bs.toast', () => t.remove());
  Toast.getOrCreateInstance(t, { delay: theme === 'danger' ? 8000 : 4000 }).show();
}

// ── Events ──────────────────────────────────────────────────────────────
const listeners = {};
export function on(kind, f) { (listeners[kind] ??= new Set()).add(f); return () => listeners[kind].delete(f); }
export function emit(kind, data) { for (const f of [...(listeners[kind] ?? [])]) f(data); }

// ── The house ───────────────────────────────────────────────────────────
export const house = { networks: [], objects: [], devices: [], summary: [], protocols: [], simulated: false, loaded: false };
let loading = null, again = false;
export async function load() {
  if (loading) { again = true; return loading; }
  loading = (async () => {
    do { again = false; Object.assign(house, await api('home'), { loaded: true }); } while (again);
    loading = null;
    emit('house');
  })().catch(e => { loading = null; throw e; });
  return loading;
}
export const device = key => house.devices.find(d => d.key === key);
export const room = id => house.objects.find(o => o.id === id);
export const protocolLabel = name => house.protocols.find(p => p.name === name)?.label ?? name;

// ── How things look ─────────────────────────────────────────────────────
export const state = (d, name, endpoint = 0) => d.states.find(s => s.name === name && (s.endpoint ?? 0) === endpoint);
// What yes and no mean for a state.
const Flags = { on: ['on', 'off'], door: ['open', 'closed'], motion: ['seen', 'not seen'], locked: ['locked', 'unlocked'], water: ['found', 'not found'], smoke: ['found', 'not found'], playing: ['playing', 'quiet'] };
export const flagWord = (name, value, small) => { const w = (Flags[name] ?? ['yes', 'no'])[value ? 0 : 1]; return small ? w : w[0].toUpperCase() + w.slice(1); };
// The same for a state, which may bring its own words, e.g. Armed and Disarmed.
export const stateWord = (s, value, small) => { const own = s.options?.find(o => o.value === (value ? 1 : 0))?.label; return own ? (small ? own.toLowerCase() : own) : flagWord(s.name, value, small); };
export function show(s) {
  if (!s || s.value === null || s.value === undefined) return '–';
  if (s.kind === 'flag') return stateWord(s, s.value);
  if (s.text) return s.text;
  if (s.kind === 'number') return `${new Intl.NumberFormat(undefined, { maximumFractionDigits: s.unit === 'kWh' ? 2 : 1 }).format(s.value)}${s.unit ? (s.unit === '%' || s.unit.startsWith('°') ? ` ${s.unit}` : ` ${s.unit}`) : ''}`;
  return String(s.value);
}
export function ago(time) {
  if (!time) return 'never';
  const s = (Date.now() - new Date(time)) / 1000;
  if (s < 60) return 'just now';
  const f = new Intl.RelativeTimeFormat(undefined, { numeric: 'auto' });
  return s < 3600 ? f.format(-Math.round(s / 60), 'minute') : s < 86400 ? f.format(-Math.round(s / 3600), 'hour') : f.format(-Math.round(s / 86400), 'day');
}
export const clock = t => new Date(t).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit' });
export function iconOf(d) {
  const has = c => d.capabilities.includes(c);
  if (has('codeSlots')) return 'grid-3x3-gap';
  if (has('lock')) return state(d, 'locked')?.value === false ? 'unlock' : 'lock';
  if (has('thermostat')) return 'thermometer-half';
  if (has('cover')) return 'window';
  if (has('siren')) return 'volume-up';
  if (has('detector')) return state(d, 'door') ? (state(d, 'door').value ? 'door-open' : 'door-closed') : state(d, 'water') ? 'droplet' : 'person-walking';
  if (has('dimmer') || has('colorLight')) return 'lightbulb';
  if (d.category === 'energy') return 'plug';
  if (has('switch')) return 'toggles';
  if (has('buttons')) return 'hand-index-thumb';
  if (has('sensor')) return 'thermometer';
  return 'cpu';
}
export const isOn = d => d.online && d.states.some(s => (s.name === 'on' && s.value === true) || (s.name === 'motion' && s.value === true) || (s.name === 'door' && s.value === true) || (s.name === 'locked' && s.value === false));

// ── Dialogs ─────────────────────────────────────────────────────────────
const opened = new Set();
export const closeDialogs = () => { for (const close of [...opened]) close(); };
export function dialog(title, body, footer, options = {}) {
  const id = newId();
  const d = el('dialog.dialog', { 'aria-labelledby': id, class: `${options.size ?? ''} dialog-scrollable sm-down:dialog-fullscreen` },
    el('div.dialog-header', el('h2.dialog-title', { id }, title), el('button.btn-close', { type: 'button', 'data-bs-dismiss': 'dialog', 'aria-label': 'Close' })),
    el('div.dialog-body', body), footer && el('div.dialog-footer', footer));
  const close = () => instance.hide();
  document.body.append(d);
  const instance = Dialog.getOrCreateInstance(d, options.isStatic ? { backdrop: 'static' } : {});
  d.addEventListener('hidden.bs.dialog', e => { if (e.target === d) { opened.delete(close); instance.dispose(); d.remove(); options.onclose?.(); } });
  opened.add(close);
  instance.show();
  return { element: d, close };
}
export function ask(title, text, yes, theme = 'primary') {
  return new Promise(done => {
    let answer = false;
    const d = dialog(title, el('p.mb-0', text), [
      el('button.btn-outline.theme-secondary', { type: 'button', 'data-bs-dismiss': 'dialog' }, 'Cancel'),
      el(`button.btn-solid.theme-${theme}`, { type: 'button', onclick: () => { answer = true; d.close(); } }, yes)], { onclose: () => done(answer) });
  });
}
export function askText(title, label, value, help) {
  return new Promise(done => {
    let answer = null;
    const id = newId();
    const input = el('input.form-control', { id, value: value ?? '', maxLength: 100, autocomplete: 'off' });
    const form = el('form', { id: `${id}f`, onsubmit: e => { e.preventDefault(); answer = input.value; d.close(); } }, el('div.form-field', el('label.form-label', { for: id }, label), input, help && el('small.form-text', help)));
    const d = dialog(title, form, [el('button.btn-outline.theme-secondary', { type: 'button', 'data-bs-dismiss': 'dialog' }, 'Cancel'), el('button.btn-solid.theme-primary', { type: 'submit', form: `${id}f` }, 'Save')], { onclose: () => done(answer) });
    setTimeout(() => input.select(), 50);
  });
}

// ── Small parts ─────────────────────────────────────────────────────────
export function toggle(label, checked, onchange, props = {}) {
  const input = el('input', { type: 'checkbox', role: 'switch', checked: !!checked, 'aria-label': label, ...props, onchange: () => onchange(input.checked, input) });
  input.setAttribute('switch', '');
  return el('div.switch', input);
}
// A light switch, as on the wall.
export function rocker(label, on, onchange, small) {
  const b = el('button.rocker', { type: 'button', role: 'switch', 'aria-checked': String(!!on), 'aria-label': label, class: small ? 'rocker-sm' : '', onclick: () => { const now = b.getAttribute('aria-checked') !== 'true'; b.setAttribute('aria-checked', String(now)); onchange(now, b); } });
  return b;
}
export function range(label, value, min, max, onchange, step = 1) {
  const input = el('input.form-range-input', { type: 'range', min, max, step, value: value ?? min, 'aria-label': label });
  const box = el('div.form-range.flex-fill', input);
  input.addEventListener('pointerdown', () => { box.dataset.busy = '1'; });
  input.addEventListener('change', () => { delete box.dataset.busy; onchange(Number(input.value)); });
  requestAnimationFrame(() => { if (box.isConnected) Range.getOrCreateInstance(box); });
  return box;
}
export function menu(label, items, props = {}) {
  const button = el('button', { type: 'button', 'data-bs-toggle': 'menu', 'aria-expanded': 'false', class: props.class ?? 'btn-outline theme-secondary', 'aria-label': props['aria-label'] }, label);
  const list = el('div.menu', items.map(i => i === null ? el('hr.menu-divider') : el('button.menu-item.d-flex.align-items-center.gap-3', { type: 'button', class: i.danger ? 'fg-danger' : '', onclick: i.onclick, disabled: i.disabled }, i.icon && icon(i.icon), i.label)));
  return [button, list];
}
// A search field with its glass, as Bootstrap has it.
export const searchBox = (props) => el('label.form-control.form-adorn', el('span.form-adorn-icon', { 'aria-hidden': 'true' }, icon('search')), el('input.form-ghost', { type: 'search', autocomplete: 'off', ...props }));
export const badge = (text, theme = 'secondary') => el(`span.badge.badge-subtle.theme-${theme}`, text);
export const card = (title, body, tools) => el('section.card', el('div.card-header.flex-row.flex-wrap.align-items-center.justify-content-between.gap-3', el('h2.h6.mb-0', title), tools), el('div.card-body', body));
export const empty = (title, text, ...actions) => el('div.text-center.py-9.vstack.gap-4.align-items-center', el('p.fw-medium.mb-0', title), text && el('p.fg-2.mb-0', text), actions);
export function crumbs(...parts) {
  return el('nav', { 'aria-label': 'Breadcrumb' }, el('ol.breadcrumb.mb-0', parts.flatMap(([text, href], i) => [
    i > 0 && el('li.breadcrumb-divider'),
    el('li.breadcrumb-item', href ? el('a.breadcrumb-link', { href }, text) : el('span.breadcrumb-link.active', { 'aria-current': 'page' }, text))])));
}
export { Dialog, Menu };
