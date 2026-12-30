// Every device of every network in one list: filter with the badges, sort with the columns.
import { add, ago, badge, el, emit, empty, house, icon, menu, newId, on, pathOf, protocolLabel, room, searchBox, show, state } from './core.js';
import { Kinds, kindBadge, kindOf, mainState, powerBadge, powerOf, Powers, statusBadge, Statuses, statusOf } from './kinds.js';
import { readAgain, readMenu, syncPanel } from './sync.js';

const saved = (() => { try { return JSON.parse(localStorage.getItem('devices')) ?? {}; } catch { return {}; } })();
const view = { text: '', kind: null, status: null, protocol: null, power: null, sort: 'kind', down: false, ...saved, text: '' };
const Columns = [
  ['name', 'Name', d => d.name.toLowerCase()], ['kind', 'Type', d => Kinds.indexOf(kindOf(d))], ['status', 'Status', d => Statuses.indexOf(statusOf(d))], ['now', 'Now', d => mainState(d)],
  ['room', 'Room', d => room(d.object)?.path.toLowerCase() ?? '\uffff'], ['protocol', 'Protocol', d => `${d.protocol} ${d.network}`], ['power', 'Power', d => Powers.indexOf(powerOf(d)) === 1 ? state(d, 'battery')?.value ?? 500 : 1000 + Powers.indexOf(powerOf(d))], ['heard', 'Last heard', d => -new Date(d.lastSeen ?? 0)],
];

export function devicesPage(page) {
  const search = newId(), chips = el('div.vstack.gap-4'), list = el('div'), count = el('p.fg-2.mb-0');
  const keep = () => localStorage.setItem('devices', JSON.stringify({ kind: view.kind, status: view.status, protocol: view.protocol, power: view.power, sort: view.sort, down: view.down }));

  // One row of badges for each question. The numbers are those that are left with the other filters.
  function filterRow(label, name, all, of) {
    const others = found({ [name]: null });
    return el('div.d-flex.flex-wrap.align-items-center.gap-3', { role: 'group', 'aria-label': label }, el('span.fs-sm.fg-2', { style: 'width: 4.5rem' }, label), all.map(x => {
      const n = others.filter(d => of(d) === x.name).length, chosen = view[name] === x.name;
      return (n > 0 || chosen) && el('button.chip', { type: 'button', 'aria-pressed': chosen, class: `theme-${x.theme} ${chosen ? 'active' : ''}`, onclick: () => { view[name] = chosen ? null : x.name; draw(); chips.querySelector('[aria-pressed=true]')?.focus(); } }, x.icon && el('span.chip-icon', icon(x.icon)), x.label, el('span.value.fw-semibold', n));
    }));
  }
  // On a phone there are no columns to press.
  const sortId = newId(), sorter = el('div.form-field.lg:d-none', el('label.form-label', { for: sortId }, 'Sort by'), el('select.form-control', { id: sortId, onchange: e => { view.sort = e.target.value; view.down = false; draw(); } }, Columns.map(([k, t]) => el('option', { value: k, selected: k === view.sort }, t))));
  function found(change = {}) {
    const v = { ...view, ...change }, words = v.text.toLowerCase().split(/\s+/).filter(Boolean);
    return house.devices.filter(d => (!v.kind || kindOf(d).name === v.kind) && (!v.status || statusOf(d).name === v.status) && (!v.protocol || d.protocol === v.protocol) && (!v.power || powerOf(d).name === v.power) && words.every(w => `${d.path} ${d.product} ${d.key} ${kindOf(d).label}`.toLowerCase().includes(w)));
  }
  function draw() {
    keep();
    const by = Columns.find(c => c[0] === view.sort) ?? Columns[0], devices = found().sort((a, b) => { const [x, y] = [by[2](a), by[2](b)]; return (x < y ? -1 : x > y ? 1 : a.name.localeCompare(b.name)) * (view.down ? -1 : 1); });
    count.textContent = devices.length === house.devices.length ? `${devices.length} devices in ${house.networks.length} network${house.networks.length === 1 ? '' : 's'}` : `${devices.length} of ${house.devices.length} devices`;
    again.replaceChildren(...readMenu(() => house.devices));
    chips.replaceChildren(filterRow('Type', 'kind', Kinds, d => kindOf(d).name), filterRow('Status', 'status', Statuses, d => statusOf(d).name), filterRow('Power', 'power', Powers, d => powerOf(d).name), filterRow('Protocol', 'protocol', house.protocols.map(p => ({ ...p, theme: 'secondary' })), d => d.protocol));
    if (!devices.length) {
      list.replaceChildren(house.devices.length ? empty('No device fits', null, el('button.btn-outline.theme-secondary', { type: 'button', onclick: () => { Object.assign(view, { text: '', kind: null, status: null, protocol: null, power: null }); document.getElementById(search).value = ''; draw(); } }, 'Show all')) : empty('No devices yet', 'Add the first one: it takes a minute.', el('button.btn-solid.theme-primary', { type: 'button', onclick: () => emit('add') }, 'Add a device')));
      return;
    }
    list.replaceChildren(el('section.card.overflow-hidden', el('div.table-card.border-0.rounded-0.mb-0', el('div.table-responsive', el('table.table.devices.table-hover.align-middle.mb-0',
      el('thead', el('tr', Columns.map(([key, label]) => el('th.text-nowrap', { scope: 'col', 'aria-sort': view.sort === key ? (view.down ? 'descending' : 'ascending') : null }, el('button.sort', { type: 'button', onclick: () => { view.down = view.sort === key && !view.down; view.sort = key; draw(); list.querySelector('[aria-sort] button')?.focus(); } }, label, view.sort === key && icon(view.down ? 'arrow-down' : 'arrow-up')))), el('th', { scope: 'col' }, el('span.visually-hidden', 'More')))),
      el('tbody', devices.map(d => el('tr', el('th', { scope: 'row', style: 'min-width: 12rem' }, el('a.fw-semibold.link-plain', { href: `#/device/${pathOf(d.key)}` }, d.name), el('span.d-block.fs-sm.fg-3.fw-normal', d.product)),
        el('td', { 'data-cell': 'Type' }, kindBadge(d)), el('td', { 'data-cell': 'Status' }, statusBadge(d)), el('td.value.text-nowrap.fw-semibold', { 'data-cell': 'Now' }, mainState(d)), el('td.text-nowrap', { 'data-cell': 'Room' }, room(d.object)?.name ?? el('span.fg-3', 'None')), el('td.text-nowrap', { 'data-cell': 'Protocol' }, badge(protocolLabel(d.protocol)), el('span.fs-sm.fg-3', ` ${d.key}`)),
        el('td.text-nowrap', { 'data-cell': 'Power' }, powerBadge(d)), el('td.text-nowrap.fs-sm.fg-2', { 'data-cell': 'Last heard' }, ago(d.lastSeen)),
        el('td.text-end', menu(icon('three-dots'), [{ label: 'Open', icon: 'box-arrow-up-right', onclick: () => { location.hash = `#/device/${pathOf(d.key)}`; } }, { label: 'Set up', icon: 'magic', onclick: () => { location.hash = `#/device/${pathOf(d.key)}?guide=setup`; } }, { label: 'Read it again', icon: 'arrow-repeat', onclick: () => readAgain([d]) }, { label: 'Find out what is wrong', icon: 'search', onclick: () => { location.hash = `#/device/${pathOf(d.key)}?guide=check`; } }], { class: 'btn-text theme-secondary btn-icon btn-sm', 'aria-label': `More about ${d.name}` }))))))))));
  }
  const sync = syncPanel(() => house.devices), again = el('div.align-self-end');
  add(page, el('div.vstack.gap-7', el('header.d-flex.flex-wrap.align-items-end.justify-content-between.gap-5', el('div', el('h1.mb-1', 'Devices'), count),
    el('div.d-flex.flex-wrap.gap-5', again, sorter, el('div.form-field', el('label.form-label', { for: search }, 'Search'), searchBox({ id: search, value: view.text, placeholder: 'Name, room, product…', oninput: e => { view.text = e.target.value; draw(); } })))), sync.element, chips, list));
  draw();
  let soon = null;
  // Not while a menu is open: it would close under the pointer.
  const later = () => { clearTimeout(soon); soon = setTimeout(() => list.querySelector('.menu.show') || list.contains(document.activeElement) && document.activeElement.matches('td button') ? later() : draw(), 400); };
  const off = [on('house', draw), on('tile', later)];
  return () => { clearTimeout(soon); sync.stop(); off.forEach(f => f()); };
}
