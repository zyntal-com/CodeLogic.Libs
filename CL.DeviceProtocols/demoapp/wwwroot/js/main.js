import { add, api, closeDialogs, device, el, emit, empty, house, icon, load, menu, on, pathOf, toast } from './core.js';
import { addDevice, guides, loadGuides, showGuide } from './guide.js';
import { homePage } from './home.js';
import { devicePage } from './device.js';
import { devicesPage } from './devices.js';
import { rulePage, rulesPage } from './rules.js';
import { networkPage } from './network.js';
import { activityPage } from './activity.js';
import { settingsMenu, settingsPage } from './settings.js';

// ── The top ─────────────────────────────────────────────────────────────
const actions = document.getElementById('top-actions');
const running = el('div.d-flex.gap-3');
const themes = { auto: ['Like the system', 'circle-half'], light: ['Light', 'sun'], dark: ['Dark', 'moon-stars'] };
const theme = el('div');
function drawTheme() {
  theme.replaceChildren(...menu(icon(themes[window.getTheme()][1]), Object.entries(themes).map(([k, [label, i]]) => ({ label: `${label}${window.getTheme() === k ? ' ✓' : ''}`, icon: i, onclick: () => { window.setTheme(k); drawTheme(); } })), { class: 'btn-text btn-icon top-icon', 'aria-label': 'Light or dark' }));
}
drawTheme();
addEventListener('themechange', drawTheme);
const drawSettings = () => document.getElementById('settings-menu').replaceChildren(...settingsMenu().map(i => i.header ? el('h6.menu-header', i.header) : el('a.menu-item.d-flex.align-items-center.gap-3', { href: i.href }, icon(i.icon), i.label)));
on('house', drawSettings);
const time = el('span.now.d-none.lg:d-inline', { 'aria-hidden': 'true' }), tick = () => { time.textContent = new Date().toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' }); };
tick();
setInterval(tick, 5000);
add(actions, time, running, el('button.btn-solid.top-add', { type: 'button', 'aria-label': 'Add a device', onclick: () => addDevice() }, icon('plus-lg'), el('span.d-none.sm:d-inline', ' Add a device')), theme);
on('add', addDevice);
// Guides go on when their window is closed, or when they were started on another screen.
on('guides', () => running.replaceChildren(...guides().map(g => el('button.top-guide', { type: 'button', title: g.step.text, 'aria-label': `Go on with: ${g.label}`, onclick: () => showGuide(g) }, icon('signpost'), el('span.d-none.lg:d-inline', ` ${g.label}`)))));

// ── Pages ───────────────────────────────────────────────────────────────
const page = document.getElementById('page');
let leave = null, current = null, turn = 0;
async function go() {
  const hash = location.hash || '#/';
  if (hash === current) return;
  if (leave?.mayLeave && !(await leave.mayLeave())) { history.replaceState(null, '', current); return; }
  const mine = ++turn, [path, query] = hash.slice(2).split('?'), parts = path.split('/').map(decodeURIComponent);
  current = hash;
  leave?.();
  leave = null;
  closeDialogs();
  page.replaceChildren();
  const [name, a, b] = parts, tab = { '': 'home', device: 'devices', rule: 'rules' }[name] ?? name;
  for (const l of document.querySelectorAll('#main-nav .nav-link')) { const mineToo = l.dataset.page === tab; l.classList.toggle('active', mineToo); if (mineToo) l.setAttribute('aria-current', 'page'); else l.removeAttribute('aria-current'); }
  const titles = { '': 'Home', device: device(`${a}/${b}`)?.name, devices: 'Devices', rules: 'Rules', rule: 'Rule', network: 'Mesh', activity: 'Activity', settings: 'Settings' };
  document.title = `${titles[name] ?? 'Page'} · DeviceProtocols`;
  const inside = el('div');
  page.append(inside);
  const stop = name === '' ? homePage(inside) : name === 'devices' ? devicesPage(inside) : name === 'device' ? devicePage(inside, `${a}/${b}`, new URLSearchParams(query)) : name === 'rules' ? rulesPage(inside) : name === 'rule' ? await rulePage(inside, a, new URLSearchParams(query)) : name === 'network' ? networkPage(inside, a) : name === 'activity' ? activityPage(inside) : name === 'settings' ? settingsPage(inside, a, b, new URLSearchParams(query))
    : (add(inside, empty('This page is not there', null, el('a.btn-outline.theme-secondary', { href: '#/' }, 'Home'))), null);
  if (mine === turn) leave = stop; else stop?.();
  window.scrollTo(0, 0);
}
addEventListener('hashchange', go);
document.getElementById('main-nav').addEventListener('click', e => { if (e.target.closest('a')) document.getElementById('menu').open && document.querySelector('#menu [data-bs-dismiss]')?.click(); });

// ── Live ────────────────────────────────────────────────────────────────
let lost = null;
const waiting = new Map();
function follow() {
  const s = new EventSource('/api/events');
  const listen = (kind, f) => s.addEventListener(kind, e => f(JSON.parse(e.data)));
  listen('hello', async () => {
    if (lost) { lost.remove(); lost = null; }
    await load();
    loadGuides();
  });
  // Many values of a device often change at once: it is asked for once.
  listen('device', ({ key }) => {
    if (waiting.has(key)) return;
    waiting.set(key, setTimeout(async () => {
      waiting.delete(key);
      const i = house.devices.findIndex(d => d.key === key);
      if (i < 0) return;
      try { house.devices[i] = await api(`tiles/${pathOf(key)}`); emit('tile', key); } catch { load(); }
    }, 120));
  });
  let soon = null;
  listen('home', () => { clearTimeout(soon); soon = setTimeout(load, 200); });
  listen('notify', n => toast(`${n.rule}: ${n.text}`, 'info'));
  for (const kind of ['guide', 'run', 'rules', 'repair', 'activity', 'log', 'radio']) listen(kind, d => emit(kind, d));
  s.onerror = () => { if (!lost) { lost = el('div.alert.theme-danger.rounded-0.mb-0.text-center', { role: 'alert' }, 'The house does not answer. Trying again…'); document.querySelector('header').after(lost); } };
}
try { await load(); } catch { page.replaceChildren(empty('The house does not answer', 'Is the program running?')); }
follow();
await go();
