// The overview: what needs attention, and every device in its room.
import { act, add, ago, api, ask, askText, dialog, device, el, emit, empty, house, icon, iconOf, menu, on, pathOf, post, range, rocker, room, show, state } from './core.js';
import { start } from './guide.js';
import { drawHouse } from './house.js';
import { mainState, statusBadge, statusOf } from './kinds.js';
import { isRunning, neverRead, readAgain } from './sync.js';

const run = (d, name, args, button) => act(() => post(`devices/${pathOf(d.key)}/run`, { function: name, arguments: args }), button);

// ── What a device can do ────────────────────────────────────────────────
const press = (text, label, onclick, round) => el(`button.press${round ? '.press-round' : ''}`, { type: 'button', 'aria-label': label, onclick }, text);
export function controls(d, full = false) {
  const has = c => d.capabilities.includes(c), parts = [];
  if (!d.online) return parts;
  const outputs = Object.keys(d.endpoints ?? {}).map(Number).filter(e => state(d, 'on', e));
  if (has('switch') && outputs.length > 1)
    parts.push(el('div.d-flex.flex-wrap.gap-6', outputs.map(e => el('div.d-flex.align-items-center.gap-3', rocker(`${d.name}: ${d.endpoints[e]}`, state(d, 'on', e).value, v => run(d, v ? 'turnOn' : 'turnOff', { endpoint: e }), !full), el('span.fs-sm', d.endpoints[e])))));
  if (has('dimmer')) parts.push(el('div.d-flex.align-items-center.gap-4', range(`Brightness of ${d.name}`, state(d, 'level')?.value ?? 0, 0, 100, v => run(d, 'setLevel', { level: v })),
    has('colorLight') && el('input.swatch', { type: 'color', value: `#${state(d, 'color')?.value ?? 'ffffff'}`, 'aria-label': `Colour of ${d.name}`, onchange: e => run(d, 'setColor', { color: e.target.value.slice(1) }) })));
  if (has('cover')) parts.push(el('div.d-flex.gap-3', [['open', 'arrow-up'], ['stop', 'stop'], ['close', 'arrow-down']].map(([f, i]) => press(icon(i), `${f[0].toUpperCase()}${f.slice(1)} ${d.name}`, e => run(d, f, {}, e.currentTarget), true))), full && range(`Position of ${d.name}`, state(d, 'position')?.value, 0, 100, v => run(d, 'setPosition', { position: v })));
  if (has('thermostat')) {
    const t = state(d, 'targetTemperature'), set = by => run(d, 'setTemperature', { temperature: Math.min(d.max ?? 40, Math.max(d.min ?? 0, (t?.value ?? 20) + by)) });
    parts.push(el('div.d-flex.align-items-center.gap-4', press('−', `${d.name} colder`, e => set(-0.5), true), el('span.value.fw-semibold.fs-lg', `Set to ${show(t)}`), press('+', `${d.name} warmer`, e => set(0.5), true)));
  }
  if (has('lock')) { const locked = state(d, 'locked')?.value; parts.push(el('div', press(locked ? 'Unlock' : 'Lock', `${locked ? 'Unlock' : 'Lock'} ${d.name}`, e => run(d, locked ? 'unlock' : 'lock', {}, e.currentTarget)))); }
  if (has('codeSlots') && d.lastUse) parts.push(lastKey(d));
  if (has('siren')) { const plays = state(d, 'playing')?.value; parts.push(el('div', press(plays ? 'Stop' : 'Play', d.name, e => run(d, plays ? 'stopTone' : 'play', {}, e.currentTarget)))); }
  return parts;
}

// The last tag or code at a keypad. Its middle is hidden until someone asks for it: who can read a tag here can copy it.
const shown = new Set();
function lastKey(d) {
  const u = d.lastUse, all = u.typed ?? u.text?.replace(/(00)+$/, '') ?? '', open = shown.has(`${d.key} ${u.at}`), today = new Date(u.at).toDateString() === new Date().toDateString();
  const hidden = u.typed ? '•'.repeat(all.length) : all.length > 8 ? `${all.slice(0, 4)} •••• ${all.slice(-2)}` : '••••';
  const time = new Date(u.at).toLocaleString(undefined, today ? { hour: '2-digit', minute: '2-digit' } : { weekday: 'short', hour: '2-digit', minute: '2-digit' });
  const text = el('code.key-text', open ? (u.typed ? all : all.replace(/(..)(?=.)/g, '$1 ')) : hidden);
  const eye = el('button.press.press-round.key-eye', { type: 'button', 'aria-label': `Show the last key of ${d.name}`, 'aria-pressed': String(open), onclick: () => { const k = `${d.key} ${u.at}`; if (shown.has(k)) shown.delete(k); else shown.add(k); box.replaceWith(lastKey(d)); } }, icon(open ? 'eye-slash' : 'eye'));
  const box = el('div.key-box', { class: u.slot ? '' : 'is-new' }, el('div.d-flex.align-items-baseline.justify-content-between.gap-3.fs-sm', el('strong', u.slot ? [u.button, `Slot ${u.slot}`].filter(Boolean).join(', ') : u.typed ? 'Unknown code' : 'Unknown tag'), el('span.fg-2.value', time)),
    all && el('div.d-flex.align-items-center.justify-content-between.gap-3', text, eye),
    !u.slot && u.text && el('div', el('button.press', { type: 'button', onclick: () => start(d.network, d.address, 'store', { code: u.text, slot: d.freeSlot }) }, 'Add it')));
  return box;
}

function plate(d) {
  const on = state(d, 'on'), single = d.capabilities.includes('switch') && on, level = d.capabilities.includes('dimmer') ? state(d, 'level')?.value ?? 0 : null;
  const lit = d.online && d.states.some(s => s.name === 'on' && s.value === true), status = statusOf(d), power = d.states.filter(s => s.name === 'power').reduce((n, s) => n + (s.value ?? 0), 0);
  const more = [d.states.some(s => s.name === 'motion') && state(d, 'temperature') && (state(d, 'motion').value ? 'Someone is there' : null), power > 0 && show({ kind: 'number', value: power, unit: 'W' }), state(d, 'humidity') && `${show(state(d, 'humidity'))} humidity`, state(d, 'status') && `${state(d, 'status').label}: ${show(state(d, 'status')).toLowerCase()}`].filter(Boolean);
  const big = mainState(d);
  return el('article.plate', { 'data-key': d.key, class: `${lit ? 'is-lit' : ''} ${lit && level !== null && level < 100 ? 'is-dimmed' : ''} ${d.online ? '' : 'is-gone'}`, style: lit && level !== null ? `--fill: ${level / 100}` : '' },
    el('div.d-flex.align-items-start.justify-content-between.gap-4', el('div.min-w-0', el('h3.plate-name.text-break', el('a', { href: `#/device/${pathOf(d.key)}` }, d.name)), big !== '–' ? el('p.plate-big.mt-3.mb-0', big) : d.online && el('p.fg-2.mb-0.mt-1', !d.ready ? 'Not known yet' : d.capabilities.includes('codeSlots') ? (d.lastUse ? null : 'Waits for a tag or code') : d.capabilities.includes('buttons') ? 'Waits to be pressed' : d.product), more.length > 0 && el('p.fs-sm.fg-2.mb-0.mt-2', more.join(' · '))),
      d.online && single ? rocker(d.name, single.value, v => run(d, v ? 'turnOn' : 'turnOff')) : icon(iconOf(d), 'icon-lg')),
    el('div.plate-foot.vstack.gap-4', controls(d), (!d.online || ['battery', 'reading', 'waiting', 'unread'].includes(status.name)) && el('div.d-flex.gap-3', statusBadge(d))));
}

// ── The page ────────────────────────────────────────────────────────────
export function homePage(page) {
  const list = el('div.rooms'), attention = el('div'), say = el('p.front-say'), drawing = el('div');
  const go = id => { const e = document.getElementById(`room-${id}`); e?.scrollIntoView({ block: 'start', behavior: 'smooth' }); e?.querySelector('a, button, input')?.focus({ preventScroll: true }); };

  // What a person would say about the house. No numbers without a meaning.
  function sentence() {
    const lights = house.devices.filter(d => d.online).flatMap(d => d.states.filter(s => s.name === 'on' && s.value)).length, power = house.summary.find(s => s.state === 'power')?.value ?? 0;
    const open = house.devices.filter(d => d.online && (state(d, 'door')?.value || state(d, 'locked')?.value === false)), there = house.devices.filter(d => d.online && state(d, 'motion')?.value).map(d => room(d.object)?.name ?? d.name);
    const list = names => names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names.at(-1)}` : names[0];
    return [lights ? `${lights} ${lights === 1 ? 'thing is' : 'things are'} on${power >= 1 ? `, using ${Math.round(power)} watts` : ''}.` : 'Everything is off.', open.length ? `${list(open.map(d => d.name))} ${open.length === 1 ? 'is' : 'are'} open.` : house.devices.some(d => state(d, 'locked') || state(d, 'door')) ? 'Doors and gates are shut.' : '', there.length ? `Someone is in the ${list([...new Set(there)]).toLowerCase()}.` : ''].filter(Boolean);
  }
  function front() {
    if (!house.networks.length) return;
    say.replaceChildren(...sentence().map(t => el('span.d-block', t)));
    drawing.replaceChildren(...[drawHouse(go)].filter(Boolean));
    const bad = house.devices.filter(d => ['lost', 'battery'].includes(statusOf(d).name)), lost = house.networks.filter(x => !x.connected);
    const busy = house.devices.filter(d => isRunning(d) && d.reading.state !== 'waitingToWake'), fresh = house.devices.filter(neverRead);
    attention.replaceChildren(...(bad.length + lost.length + busy.length + fresh.length ? [el('ul.list-unstyled.vstack.gap-3.mb-0', lost.map(x => el('li', el('strong', `${x.name} is not connected.`), ` ${x.health}`)),
      busy.length > 0 && el('li.d-flex.flex-wrap.align-items-center.gap-3', el('span.spinner-border', { style: '--bs-spinner-width: 1rem; --bs-spinner-height: 1rem', 'aria-hidden': 'true' }), `Finding out what your devices are: ${busy.length} to go.`, el('a', { href: '#/devices' }, 'Watch')),
      fresh.length > 0 && el('li.d-flex.flex-wrap.align-items-center.gap-3', statusBadge(fresh[0]), fresh.length === 1 ? fresh[0].name : `${fresh.length} devices`, el('button.link-button', { type: 'button', onclick: () => { readAgain(fresh); location.hash = '#/devices'; } }, 'Read now')),
      bad.map(d => el('li.d-flex.flex-wrap.align-items-center.gap-3', statusBadge(d), el('span', d.name, !d.online && el('span.fg-2', `, last heard ${ago(d.lastSeen)}`)), el('a', { href: `#/device/${pathOf(d.key)}?guide=check` }, 'Find out why'))))] : []));
  }
  // Nothing is connected yet: the first thing to do is the controller.
  function welcome() {
    list.replaceChildren(el('section.card', { style: 'max-width: 46rem' }, el('div.card-body.gap-6', el('p.guide-text.mb-0', 'Plug in your stick, and we set it up together.'),
      el('p.fg-2.mb-0', 'I find it by myself, tell you what it is, and take over a network that is on it already. It takes about a minute.'), el('div', el('button.btn-solid.theme-primary.btn-lg', { type: 'button', onclick: () => start(null, null, 'addNetwork') }, icon('usb-symbol'), ' Add a controller')),
      el('p.fs-sm.fg-3.mb-0', 'No stick at hand? Start the program with ', el('code', '--simulate'), ' to look around in a made-up house.'))));
    say.textContent = 'Welcome home.';
    attention.replaceChildren();
    drawing.replaceChildren();
  }
  function draw() {
    if (!house.networks.length) return welcome();
    const groups = [...house.objects.map(o => ({ id: o.id, name: o.name, path: o.path.split('/').slice(0, -1).join(', '), devices: house.devices.filter(d => d.object === o.id) })), { id: 0, name: 'Not in a room', devices: house.devices.filter(d => !d.object) }].filter(g => g.devices.length);
    list.replaceChildren(...groups.map(g => el('section.room-box', { id: `room-${g.id}`, style: `--n: ${Math.min(g.devices.length, 5)}` }, el('div.room-head', el('h2.h4.mb-0', g.name), g.path && el('span.fg-3', g.path)), el('div.plates', g.devices.map(plate)))));
    if (!groups.length) list.append(empty('No devices yet', 'Add the first one: it takes a minute.', el('button.btn-solid.theme-primary', { type: 'button', onclick: () => emit('add') }, 'Add a device')));
    front();
  }
  add(page, el('div.vstack.gap-9', el('header.front', el('div.vstack.gap-6', el('h1.visually-hidden', 'Home'), say, attention, house.networks.length > 0 && el('div', el('button.btn-outline.theme-secondary', { type: 'button', onclick: rooms }, 'Edit rooms'))), drawing), list));
  draw();
  let soon = null;
  const off = [on('house', () => { if (!list.querySelector('[data-busy]')) draw(); }), on('tile', key => {
    const old = list.querySelector(`[data-key="${CSS.escape(key)}"]`), d = device(key);
    if (!old || !d || old.querySelector('[data-busy]')) return;
    const focus = old.contains(document.activeElement) ? document.activeElement.getAttribute('aria-label') : null, now = plate(d);
    old.replaceWith(now);
    if (focus) now.querySelector(`[aria-label="${CSS.escape(focus)}"]`)?.focus({ preventScroll: true });
    clearTimeout(soon);
    soon = setTimeout(front, 60);
  })];
  return () => { clearTimeout(soon); off.forEach(f => f()); };
}

// ── Rooms ───────────────────────────────────────────────────────────────
function rooms() { const r = roomsEditor(); dialog('Rooms', r.element, null, { onclose: r.stop }); }
export function roomsEditor() {
  const body = el('div.vstack.gap-4');
  const draw = () => body.replaceChildren(
    ...house.objects.map(o => el('div.d-flex.align-items-center.gap-3', { style: `padding-inline-start: ${(o.path.split('/').length - 1) * 1.5}rem` }, icon(o.icon || 'square', 'fg-3'), el('span.flex-fill', o.name),
      el('span.fs-sm.fg-3', (n => n === 0 ? '' : n === 1 ? '1 device' : `${n} devices`)(house.devices.filter(d => d.object === o.id).length)),
      menu(icon('three-dots'), [
        { label: 'Rename', icon: 'pencil', onclick: async () => { const name = await askText(`Rename ${o.name}`, 'Name', o.name); if (name) act(() => api(`objects/${o.id}`, 'PUT', { name, parent: o.parent, icon: o.icon })); } },
        { label: 'Add a room in it', icon: 'plus-lg', onclick: () => create(o) }, null,
        { label: 'Remove', icon: 'trash', danger: true, onclick: async () => { if (await ask(`Remove ${o.name}?`, 'Its devices and rooms go to the one above it.', 'Remove', 'danger')) act(() => api(`objects/${o.id}`, 'DELETE')); } },
      ], { class: 'btn-text theme-secondary btn-icon btn-sm', 'aria-label': `More about ${o.name}` }))),
    house.objects.length === 0 ? el('p.fg-2.mb-0', 'There are no rooms yet.') : '',
    el('div', el('button.btn-outline.theme-primary', { type: 'button', onclick: () => create(null) }, icon('plus-lg'), ' Add a building or room')));
  async function create(parent) {
    const name = await askText(parent ? `A room in ${parent.name}` : 'A building or room', 'Name', '');
    if (name) act(() => post('objects', { name, parent: parent?.id }));
  }
  draw();
  return { element: body, stop: on('house', draw) };
}
