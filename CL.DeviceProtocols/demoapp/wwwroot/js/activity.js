// What happens: in plain words, as a log, and what the radio sends and hears.
import { add, api, badge, clock, el, empty, house, icon, newId, on, pathOf } from './core.js';

const Icons = { state: 'activity', button: 'hand-index-thumb', online: 'wifi', offline: 'wifi-off', added: 'plus-lg', removed: 'trash', rule: 'signpost-split', warning: 'exclamation-triangle', network: 'router', done: 'check-lg', failed: 'x-lg', notice: 'bell' };

export function activityPage(page) {
  let tab = 'activity', items = [], text = '', level = 'debug', paused = false, stopped = false;
  const list = el('div.stream', { role: 'log', 'aria-label': 'What happens', tabindex: 0 }), filters = el('div.d-flex.flex-wrap.align-items-end.gap-5');
  const levels = ['trace', 'debug', 'info', 'warning', 'error', 'critical'];
  const fits = i => (tab !== 'log' || levels.indexOf(i.level) >= levels.indexOf(level)) && (!text || JSON.stringify(i).toLowerCase().includes(text));
  const line = i => el('div.stream-line', el('span.time', clock(i.time)),
    tab === 'activity' ? el('span.d-flex.gap-3', icon(Icons[i.kind] ?? 'dot', i.kind === 'warning' || i.kind === 'failed' || i.kind === 'offline' ? 'fg-danger' : 'fg-3'), el('span.min-w-0.text-break', i.name && [el('a.fw-medium', { href: `#/device/${pathOf(i.key)}` }, i.name), ' '], i.text))
      : tab === 'log' ? el('span.min-w-0.text-break', ['warning', 'error', 'critical'].includes(i.level) && [badge(i.level, i.level === 'warning' ? 'warning' : 'danger'), ' '], i.message, i.exception && el('span.d-block.fg-3.font-monospace.fs-xs.lines', i.exception))
      : el('span.min-w-0.text-break', badge(i.direction === 'in' ? 'in' : 'out', i.direction === 'in' ? 'info' : 'secondary'), ` ${i.text}`, i.hex && el('span.d-block.fg-3.font-monospace.fs-xs', i.hex)));
  const draw = () => { const shown = items.filter(fits).slice(-300).reverse(); list.replaceChildren(...(shown.length ? shown.map(line) : [empty('Nothing yet', tab === 'radio' ? 'Only a real stick has a radio.' : 'It shows up here when something happens.')])); };
  async function open(name) {
    tab = name;
    const id = newId(), lv = newId();
    filters.replaceChildren(el('div.form-field.flex-fill', { style: 'max-width: 20rem' }, el('label.form-label', { for: id }, 'Find'), el('input.form-control', { id, type: 'search', value: text, oninput: e => { text = e.target.value.toLowerCase(); draw(); } })),
      tab === 'log' ? el('div.form-field', el('label.form-label', { for: lv }, 'At least'), el('select.form-control', { id: lv, onchange: e => { level = e.target.value; draw(); } }, levels.slice(0, 5).map(l => el('option', { value: l, selected: l === level }, l)))) : '',
      el('button.btn-outline.theme-secondary', { type: 'button', onclick: e => { paused = !paused; e.currentTarget.textContent = paused ? 'Go on' : 'Pause'; if (!paused) open(tab); } }, paused ? 'Go on' : 'Pause'));
    for (const b of tabs.children) { b.classList.toggle('active', b.dataset.tab === name); b.setAttribute('aria-selected', b.dataset.tab === name); }
    items = await api(`recent/${name}`);
    if (!stopped && tab === name) draw();
  }
  const tabs = el('div.nav.nav-underline', { role: 'tablist' }, [['activity', 'What happens'], ['log', 'Log'], ['radio', 'Radio']].map(([k, t]) => el('button.nav-link', { type: 'button', role: 'tab', 'data-tab': k, onclick: () => open(k) }, t)));
  add(page, el('div.vstack.gap-7', el('header', el('h1.mb-1', 'Activity'), el('p.fg-2.mb-0', 'Live, the newest first. It is not kept.')), tabs, filters, el('section.card', el('div.card-body', list))));
  open('activity');
  const off = ['activity', 'log', 'radio'].map(k => on(k, i => {
    if (k !== tab || paused) return;
    items.push(i);
    if (items.length > 1000) items.shift();
    if (!fits(i)) return;
    if (list.firstElementChild && !list.firstElementChild.classList.contains('stream-line')) list.replaceChildren();
    list.prepend(line(i));
    while (list.children.length > 300) list.lastElementChild.remove();
  }));
  return () => { stopped = true; off.forEach(f => f()); };
}
