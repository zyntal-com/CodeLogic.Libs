// Settings: one page with everything that can be set. A protocol has a page with its controllers, the mesh and what only it can do; all of them look the same.
import { act, add, ago, api, ask, badge, card, el, empty, house, icon, newId, on, pathOf, post, protocolLabel, toast, toggle } from './core.js';
import { kindBadge, mainState, powerBadge, powerOf, statusBadge } from './kinds.js';
import { readMenu, syncPanel } from './sync.js';
import { networkPage } from './network.js';
import { roomsEditor } from './home.js';
import { start } from './guide.js';

export const settingsMenu = () => [
  { header: 'Protocols' },
  ...house.protocols.map(p => ({ label: p.label, icon: 'broadcast', href: `#/settings/protocols/${p.name}` })),
  { label: 'Add a controller', icon: 'usb-symbol', href: '#/settings/protocols?guide=add' },
  { header: 'Home' },
  { label: 'Rooms', icon: 'door-open', href: '#/settings/rooms' },
  { label: 'Appearance', icon: 'circle-half', href: '#/settings/appearance' },
];

export function settingsPage(page, section = 'protocols', what, query) {
  const main = el('div.vstack.gap-7.min-w-0');
  let inner = null, stopped = false;
  const here = what ? `${section}/${what}` : section;
  const side = el('nav.settings-nav', { 'aria-label': 'Settings' }, settingsMenu().map(i => i.header ? el('p.settings-head', i.header)
    : el('a', { href: i.href, 'aria-current': i.href === `#/settings/${here}` ? 'page' : null }, icon(i.icon), i.label)));
  add(page, el('div.vstack.gap-7', el('h1.visually-hidden', 'Settings'), el('div.settings', side, main)));
  const title = (t, text, tools) => el('header.d-flex.flex-wrap.align-items-end.justify-content-between.gap-5', el('div', el('h2.h1.mb-1', t), text && el('p.fg-2.mb-0', text)), tools);
  const addButton = () => el('button.btn-solid.theme-primary', { type: 'button', onclick: () => start(null, null, 'addNetwork') }, icon('usb-symbol'), ' Add a controller');

  if (section === 'rooms') {
    const r = roomsEditor();
    main.append(title('Rooms', 'Buildings, floors and rooms. Devices of every protocol can be in one.'), el('section.card', el('div.card-body', r.element)));
    inner = r.stop;
  } else if (section === 'appearance') {
    const id = newId();
    main.append(title('Appearance', 'Only for this browser.'), el('fieldset.form-group.vstack.gap-3', { style: 'max-width: 24rem' }, el('legend.form-label', 'Light or dark'), [['auto', 'Like the system'], ['light', 'Light'], ['dark', 'Dark']].map(([v, t]) => {
      const i = newId();
      return el('div.form-field.form-field-card', el('input.radio', { type: 'radio', name: id, id: i, checked: window.getTheme() === v, onchange: () => { window.setTheme(v); dispatchEvent(new Event('themechange')); } }), el('label', { for: i }, t));
    })));
  } else if (!what) protocols();
  else protocol(what);
  if (query?.get('guide') === 'add') { history.replaceState(null, '', '#/settings/protocols'); start(null, null, 'addNetwork'); }

  // ── All protocols ─────────────────────────────────────────────────────
  function protocols() {
    const list = el('div.vstack.gap-7'), ports = el('div');
    const draw = () => {
      list.replaceChildren(...house.protocols.map(p => {
        const mine = house.networks.filter(n => n.protocol === p.name);
        return el('section.card', el('div.card-body.gap-5', el('div.d-flex.flex-wrap.align-items-center.justify-content-between.gap-4', el('h3.h4.mb-0', el('a.link-plain', { href: `#/settings/protocols/${p.name}` }, p.label)), p.available || mine.length ? el('a.btn-outline.theme-secondary.btn-sm', { href: `#/settings/protocols/${p.name}` }, 'Open') : badge('Comes later')),
          mine.length ? el('div.vstack.gap-3', mine.map(n => el('div.d-flex.flex-wrap.align-items-center.gap-3', badge(n.connected ? 'Connected' : 'Not connected', n.connected ? 'success' : 'danger'), el('strong', n.name), el('span.fg-2', `${n.controller?.name ?? n.health}, ${n.devices} devices`))))
            : el('p.fg-2.mb-0', p.available ? 'No controller yet.' : 'Its sticks are recognised already, but this version cannot use them.')));
      }));
      api('ports').then(all => !stopped && ports.replaceChildren(card('Free ports', all.length ? el('ul.list-unstyled.mb-0.vstack.gap-3', all.map(x => el('li.d-flex.flex-wrap.align-items-center.gap-3', icon(x.usb ? 'usb-symbol' : 'hdd-network', 'fg-3'), x.text, (x.protocols ?? []).map(t => badge(t))))) : el('p.fg-2.mb-0', 'No stick is waiting. Plug one in: it shows up here.'))));
    };
    main.append(title('Protocols', 'What your home speaks. Each has its own controller.', addButton()), list, ports);
    draw();
    inner = on('house', draw);
  }

  // ── One protocol ──────────────────────────────────────────────────────
  function protocol(name) {
    let network = null, tab = query?.get('tab') ?? 'overview', stop = null, known = '';
    const body = el('div'), head = el('div.vstack.gap-6');
    const tabs = [['overview', 'Controller'], ['mesh', 'Mesh'], ['devices', 'Devices'], ['options', 'Options']];
    function draw(force) {
      const mine = house.networks.filter(n => n.protocol === name);
      network = mine.find(n => n.name === network?.name) ?? mine[0] ?? null;
      const now = JSON.stringify([mine.map(n => [n.name, n.connected]), network?.name, tab]);
      if (!network) {
        stop?.(); stop = null; known = now;
        head.replaceChildren(title(protocolLabel(name), 'No controller yet.'));
        const p = house.protocols.find(x => x.name === name);
        body.replaceChildren(el('section.card', el('div.card-body.gap-5', el('p.guide-text.mb-0', p?.available ? 'Plug in your stick, and I set it up with you.' : `${protocolLabel(name)} comes later.`),
          el('p.fg-2.mb-0', p?.available ? 'I find it by myself, tell you what it is, and take over a network that is on it already.' : 'Its sticks are recognised already, but this version cannot use them.'), p?.available && el('div', addButton()))));
        return;
      }
      head.replaceChildren(title(protocolLabel(name), null, addButton()),
        mine.length > 1 && el('nav.nav.nav-pills', { 'aria-label': 'Networks' }, mine.map(n => el('button.nav-link', { type: 'button', class: n === network ? 'active' : '', onclick: () => { network = n; draw(true); } }, n.name))) || '',
        el('div.nav.nav-underline', { role: 'tablist' }, tabs.map(([k, t]) => el('button.nav-link', { type: 'button', role: 'tab', class: k === tab ? 'active' : '', 'aria-selected': String(k === tab), onclick: () => { tab = k; draw(true); } }, t))));
      // The mesh and the form follow by themselves; only another network or tab makes them new.
      if (!force && now === known && tab !== 'overview') return;
      known = now;
      stop?.(); stop = null;
      body.replaceChildren();
      if (tab === 'mesh') stop = networkPage(body, network.name, true);
      else if (tab === 'devices') devices();
      else if (tab === 'options') options();
      else overview();
    }
    function overview() {
      const c = network.controller, n = network, info = (k, v) => v && [el('dt.col-5.sm:col-4.fg-2.fw-normal', k), el('dd.col-7.sm:col-8.mb-0.text-break', v)];
      body.append(el('div.vstack.gap-7', el('section.card', el('div.card-body.gap-6', el('div.d-flex.align-items-center.gap-5', icon('usb-symbol', 'icon-xl'), el('div', el('p.guide-text.mb-1', c?.name ?? n.name), badge(n.connected ? 'Connected' : 'Not connected', n.connected ? 'success' : 'danger'))),
        el('dl.row.gy-3.mb-0', info('Network', n.name), info('Port', n.port), info('Devices', String(n.devices)), info('State', n.health), (c?.facts ?? []).map((f, i) => { const k = f.indexOf(': '); return k > 0 && k < 20 ? info(f.slice(0, k), f.slice(k + 2)) : info(i === 0 ? 'Firmware' : 'Note', f); })))),
      el('div.d-flex.flex-wrap.gap-3', el('button.btn-outline.theme-secondary', { type: 'button', onclick: () => { tab = 'mesh'; draw(true); } }, icon('diagram-3'), ' See the mesh'), el('a.btn-outline.theme-secondary', { href: '#/activity' }, icon('activity'), ' Log and radio'),
        el('button.btn-outline.theme-danger', { type: 'button', onclick: async e => {
          const b = e.currentTarget;
          if (await ask(`Disconnect ${n.name}?`, 'The app stops using this stick. Nothing on the stick changes, and keys, names and rooms stay here: add it again and everything is back.', 'Disconnect', 'danger') && await act(() => api(`networks/${encodeURIComponent(n.name)}`, 'DELETE'), b)) toast(`${n.name} is disconnected.`);
        } }, 'Disconnect it'))));
    }
    // Those on the mains and those on a battery apart: they are read, woken and cared for in different ways.
    function devices() {
      const n = network.name, of = () => house.devices.filter(d => d.network === n), sync = syncPanel(of), lists = el('div.vstack.gap-7'), tools = el('div');
      const group = (title, about, all) => all.length > 0 && card(`${title} (${all.length})`, [el('p.fs-sm.fg-2.mb-0', about), el('ul.list-unstyled.mb-0', all.map(d => el('li.device-line', el('div.min-w-0', el('a.link-plain.fw-semibold', { href: `#/device/${pathOf(d.key)}` }, d.name), el('span.d-block.fs-sm.fg-3', `${d.product}, number ${d.address}`)), el('div.d-flex.flex-wrap.gap-3', kindBadge(d), statusBadge(d), powerBadge(d)), el('span.value.fw-semibold', mainState(d)))))]);
      const fill = () => {
        const all = of(), battery = all.filter(d => powerOf(d).name === 'battery');
        tools.replaceChildren(...readMenu(of));
        lists.replaceChildren();
        add(lists, group('On the mains', 'They are always there, and pass on messages for others.', all.filter(d => powerOf(d).name === 'mains')), group('On a battery', 'Most of them sleep, and answer when they wake up.', battery), group('Not known yet', 'They were never read.', all.filter(d => powerOf(d).name === 'unknown')));
        if (!all.length) lists.append(empty('No devices yet', null, el('button.btn-solid.theme-primary', { type: 'button', onclick: () => start(n, null, 'add', { product: '' }) }, 'Add a device')));
      };
      fill();
      body.append(el('div.vstack.gap-7', el('div.d-flex.flex-wrap.align-items-center.justify-content-between.gap-4', el('p.fg-2.mb-0', 'Reading a device again finds out what it is, what it can do and how it is set. Names and rooms stay.'), tools), sync.element, lists));
      let soon = null;
      const off = [on('tile', () => { clearTimeout(soon); soon = setTimeout(() => { if (!tools.contains(document.activeElement)) fill(); }, 500); }), on('house', fill)];
      stop = () => { clearTimeout(soon); sync.stop(); off.forEach(f => f()); };
    }
    async function options() {
      const values = {}, form = el('form.vstack.gap-7', { onsubmit: e => e.preventDefault() }), n = network.name;
      const save = el('button.btn-solid.theme-primary', { type: 'button', disabled: true, onclick: async () => {
        if (!await ask('Save the options?', `${n} starts again with them. That takes some seconds.`, 'Save')) return;
        if (await act(() => post(`networks/${encodeURIComponent(n)}/options`, values), save)) { toast('Saved.'); for (const k in values) delete values[k]; }
        save.disabled = !Object.keys(values).length;
      } }, 'Save');
      body.append(form);
      const all = await api(`networks/${encodeURIComponent(n)}/options`).catch(e => { form.append(empty('No options', e.message)); return []; });
      if (!all.length) return;
      const set = (o, v) => { if (v === o.value) delete values[o.name]; else values[o.name] = v; save.disabled = !Object.keys(values).length; };
      const groups = [...new Set(all.map(o => o.group))];
      add(form, groups.map(g => card(g || 'General', el('div.vstack.gap-6', all.filter(o => o.group === g).map(o => {
        const id = newId(), about = o.description && el('p.fs-sm.fg-2.mb-0', o.description);
        const input = o.kind === 'flag' ? toggle(o.label, o.value, v => set(o, v), { id }) : o.options.length ? el('select.form-control', { id, onchange: e => set(o, Number(e.target.value)) }, o.options.map(x => el('option', { value: x.value, selected: x.value === o.value }, x.label)))
          : el('input.form-control', { id, type: o.kind === 'number' ? 'number' : 'text', value: o.value ?? '', oninput: e => set(o, o.kind === 'number' ? Number(e.target.value) : e.target.value) });
        return el('div.d-flex.align-items-start.justify-content-between.gap-6', el('div.min-w-0', el('label.fw-medium', { for: id }, o.label), about), el('div', { style: o.kind === 'flag' ? '' : 'width: 9rem; flex: none' }, input));
      })))), el('div', save));
    }
    main.append(head, body);
    draw(true);
    const off = on('house', () => draw());
    inner = () => { off(); stop?.(); };
  }
  return () => { stopped = true; inner?.(); };
}
