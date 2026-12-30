// How the devices are connected. The same for every protocol whose devices pass on messages.
import { act, add, ago, api, badge, card, device, el, empty, house, icon, iconOf, on, pathOf, post, protocolLabel, show, state, toast } from './core.js';
import { start } from './guide.js';

const svg = (tag, props, ...children) => { const e = document.createElementNS('http://www.w3.org/2000/svg', tag); for (const [k, v] of Object.entries(props ?? {})) if (typeof v === 'function') e.addEventListener(k.slice(2), v); else if (v !== null && v !== undefined && v !== false) e.setAttribute(k, v); e.append(...children.filter(Boolean)); return e; };

export function networkPage(page, name, embedded = false) {
  const network = house.networks.find(n => n.name === name) ?? house.networks[0];
  if (!network) { add(page, empty('No network yet', 'Add a controller first.', el('a.btn-solid.theme-primary', { href: '#/settings/protocols' }, 'Protocols'))); return () => {}; }
  const tested = new Map();
  let map = null, chosen = null, stopped = false, all = false;
  const picture = el('div'), side = el('div.vstack.gap-7'), table = el('div'), score = el('span'), repair = el('div'), batteries = el('div');
  const at = `networks/${encodeURIComponent(network.name)}`;

  async function read() {
    try {
      const r = await api(`${at}/map`);
      if (stopped) return;
      map = r.map;
      if (r.repair) progress(r.repair); else idle();
      draw();
    } catch (e) { if (!stopped) picture.replaceChildren(empty('There is no map', e.message)); }
  }

  // ── The picture: the stick in the middle, a ring for each step away from it ──
  function draw() {
    // A tree: who passes on for whom. Each gets a slice of the circle as wide as what is behind it, on the ring of its number of steps.
    const W = 820, H = 560, cx = W / 2, cy = H / 2, place = new Map(), stick = map.nodes.find(n => n.isController), others = map.nodes.filter(n => !n.isController);
    const parent = new Map(map.links.filter(l => l.kind === 'route').map(l => [l.to, l.from])), children = new Map();
    const reaches = n => { const seen = new Set(); for (let a = n; a !== stick.address; a = parent.get(a)) { if (!a || seen.has(a)) return false; seen.add(a); } return true; };
    for (const n of others) { const p = reaches(n.address) ? parent.get(n.address) : stick.address; (children.get(p) ?? children.set(p, []).get(p)).push(n); }
    const leaves = a => (children.get(a) ?? []).reduce((s, c) => s + leaves(c.address), 0) || 1, deep = a => Math.max(0, ...(children.get(a) ?? []).map(c => 1 + deep(c.address))), rings = Math.max(1, deep(stick.address));
    const ring = d => rings === 1 ? 0.8 : 0.5 + 0.5 * (d - 1) / (rings - 1);
    place.set(stick.address, [cx, cy]);
    (function spread(address, from, to, depth) {
      const all = leaves(address);
      let a = from;
      for (const c of children.get(address) ?? []) {
        const w = (to - from) * leaves(c.address) / all, mid = a + w / 2;
        place.set(c.address, [cx + Math.cos(mid) * W * 0.43 * ring(depth), cy + Math.sin(mid) * H * 0.43 * ring(depth)]);
        spread(c.address, a, a + w, depth + 1);
        a += w;
      }
    })(stick.address, -Math.PI / 2, Math.PI * 1.5, 1);
    const shown = map.links.filter(l => all || l.kind === 'route' || l.kind === 'failed' || (chosen && (l.from === chosen || l.to === chosen)));
    const order = { neighbor: 0, backup: 1, failed: 2, route: 3 };
    const lines = [...shown].sort((a, b) => order[a.kind] - order[b.kind]).map(l => { const [a, b] = [place.get(l.from), place.get(l.to)]; return a && b && svg('line', { class: `link link-${l.kind} ${l.signal < -88 ? 'is-weak' : ''}`, x1: a[0], y1: a[1], x2: b[0], y2: b[1] }); });
    const nodes = map.nodes.map(n => {
      const [x, y] = place.get(n.address), d = device(`${network.name}/${n.address}`), choose = () => { chosen = chosen === n.address ? null : n.address; draw(); };
      const i = icon(n.isController ? 'router' : d ? iconOf(d) : 'cpu');
      for (const [k, v] of Object.entries({ x: x - 10, y: y - 10, width: 20, height: 20 })) i.setAttribute(k, v);
      const words = n.name.length > 20 ? `${n.name.slice(0, 19)}…` : n.name;
      return svg('g', { class: `node ${n.isController ? 'is-stick' : ''} ${n.isSleeping ? 'is-sleeping' : ''} ${n.isOnline ? '' : 'is-dead'} ${n.isOnline && n.signal < -88 ? 'is-weak' : ''} ${chosen === n.address ? 'is-chosen' : ''} ${d?.online && d.states.some(x => x.name === 'on' && x.value) ? 'is-lit' : ''}`, tabindex: 0, role: 'button', 'aria-label': `${n.name}${n.isOnline ? '' : ', does not answer'}`, onclick: choose, onkeydown: e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); choose(); } } },
        svg('circle', { cx: x, cy: y, r: n.isController ? 26 : 21 }), i, svg('text', { x, y: y + (n.isController ? 44 : 38) }, words));
    });
    picture.replaceChildren(svg('svg', { class: 'map', viewBox: `0 0 ${W} ${H}`, role: 'group', 'aria-label': `Map of ${network.name}` }, ...Array.from({ length: rings }, (_, k) => svg('ellipse', { class: 'ring', cx, cy, rx: W * 0.43 * ring(k + 1), ry: H * 0.43 * ring(k + 1) })), ...lines, ...nodes));
    score.replaceChildren(map.score === undefined ? '' : badge(`${map.score} of 100`, map.score >= 80 ? 'success' : map.score >= 60 ? 'warning' : 'danger'));
    drawSide();
    drawTable();
  }

  function drawSide() {
    const n = map.nodes.find(x => x.address === chosen);
    const about = n && !n.isController && (() => {
      const out = el('p.fs-sm.mb-0', { hidden: !tested.has(n.address) }, tested.get(n.address)), via = map.links.find(l => l.kind === 'route' && l.to === n.address)?.from, key = `${network.name}/${n.address}`;
      return card(n.name, [el('dl.row.gy-3.mb-0.fs-sm', [['Way', !n.isOnline ? 'Does not answer' : n.hops === 1 ? 'Straight to the stick' : `Over ${map.nodes.find(x => x.address === via)?.name ?? '?'}`], ['Signal', n.signal && `${n.signal} dBm`], ['Answers in', n.roundTripMs && `${n.roundTripMs} ms`], ['Passes on messages', n.isRepeater ? 'Yes' : 'No'], ['Last heard', ago(n.lastSeen)]].filter(r => r[1]).flatMap(([k, v]) => [el('dt.col-6.fg-2.fw-normal', k), el('dd.col-6.mb-0', v)])), out,
        el('div.d-flex.flex-wrap.gap-3', el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: async e => { const r = await act(() => post(`${at}/test/${n.address}`), e.currentTarget); if (r) { tested.set(n.address, `${r.received} of ${r.sent} messages arrived${r.averageMs ? ` in ${r.averageMs} ms` : ''}.`); drawSide(); } } }, 'Test it'),
          el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: () => fix([n.address]) }, 'Find a new way'), el('a.btn-text.theme-secondary.btn-sm', { href: `#/device/${pathOf(key)}` }, 'Open'))]);
    })();
    const themes = { problem: 'danger', warning: 'warning', info: 'info' };
    side.replaceChildren(...[about, card('What was found', map.findings.length ? el('div.vstack.gap-6', map.findings.map(f => el('div.vstack.gap-3', el('div.d-flex.align-items-start.gap-3', badge({ problem: 'Problem', warning: 'Weak spot', info: 'Good to know' }[f.severity], themes[f.severity])), el('p.fw-medium.mb-0', f.title), el('p.fs-sm.fg-2.mb-0', f.why), action(f)))) : el('p.fg-2.mb-0', 'Everything looks fine.'))].filter(Boolean));
  }
  function action(f) {
    const b = (text, onclick) => el('div', el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick }, text));
    if (f.action === 'repair') return b('Find new ways', () => fix(f.addresses));
    if (f.action === 'refresh') return b('Read the map again', again);
    if (f.action === 'checkPower' && f.addresses.length) return b('Find out why', () => start(network.name, f.addresses[0], 'check'));
    return f.action === 'addRepeater' ? el('p.fs-sm.mb-0', 'A plug or a lamp that is always on passes on messages.') : f.action === 'move' ? el('p.fs-sm.mb-0', 'Move it, or the stick, a little.') : null;
  }
  function drawTable() {
    const rows = map.nodes.filter(n => !n.isController);
    table.replaceChildren(el('section.card.overflow-hidden', el('div.card-header', el('h2.h6.mb-0', 'Devices')), el('div.table-card.border-0.rounded-0.mb-0', el('div.table-responsive', el('table.table.md:table-stacked.table-hover.align-middle.mb-0',
      el('thead', el('tr', ['Name', 'Address', 'Steps', 'Signal', 'Answers in', 'Last heard', 'Quality'].map((t, i) => el('th', { scope: 'col', class: [2, 3, 4, 6].includes(i) ? 'text-end' : '' }, t)))),
      el('tbody', rows.map(n => el('tr', el('th.fw-medium', { scope: 'row' }, el('a', { href: `#/device/${pathOf(`${network.name}/${n.address}`)}` }, n.name)), el('td.value', { 'data-cell': 'Address' }, n.address), el('td.value.text-end', { 'data-cell': 'Steps' }, n.hops ?? '–'), el('td.value.text-end', { 'data-cell': 'Signal' }, n.signal ? `${n.signal} dBm` : '–'), el('td.value.text-end', { 'data-cell': 'Answers in' }, n.roundTripMs ? `${n.roundTripMs} ms` : '–'), el('td', { 'data-cell': 'Last heard' }, ago(n.lastSeen)), el('td.text-end', { 'data-cell': 'Quality' }, n.isOnline ? badge(n.score ?? '–', n.score >= 80 ? 'success' : 'warning') : badge('No answer', 'danger'))))))))));
    const low = house.devices.filter(d => d.network === network.name && state(d, 'battery')).sort((a, b) => (state(a, 'battery').value ?? 101) - (state(b, 'battery').value ?? 101));
    batteries.replaceChildren(...(low.length ? [card('Batteries', el('div.vstack.gap-5', low.map(d => { const v = state(d, 'battery').value; return el('div.vstack.gap-2', el('div.d-flex.justify-content-between.gap-4', el('a', { href: `#/device/${pathOf(d.key)}` }, d.name), el('span.value.fg-2', show(state(d, 'battery')))), el('div.progress', { role: 'progressbar', 'aria-label': `Battery of ${d.name}`, 'aria-valuenow': v ?? 0, 'aria-valuemin': 0, 'aria-valuemax': 100, style: '--bs-progress-height: .5rem' }, el(`div.progress-bar.theme-${v < 15 ? 'danger' : v < 35 ? 'warning' : 'success'}`, { style: `width: ${v ?? 0}%` }))); })))] : []));
  }

  // ── Repair ────────────────────────────────────────────────────────────
  const idle = () => repair.replaceChildren(el('div.btn-toolbar', el('button.btn-outline.theme-secondary', { type: 'button', onclick: again }, icon('arrow-clockwise'), ' Read again'), el('button.btn-outline.theme-primary', { type: 'button', onclick: () => fix(null) }, icon('tools'), ' Repair')));
  const progress = p => repair.replaceChildren(el('div.d-flex.align-items-center.gap-4', el('div.vstack.gap-2', { style: 'min-width: 14rem' }, el('span.fs-sm', p.message), el('div.progress', { role: 'progressbar', 'aria-label': 'Repair', 'aria-valuenow': p.done, 'aria-valuemax': p.total }, el('div.progress-bar', { style: `width: ${p.total ? p.done / p.total * 100 : 0}%` }))), el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: () => act(() => api(`${at}/repair`, 'DELETE')) }, 'Stop')));
  async function again(e) { if (await act(() => post(`${at}/map/refresh`), e?.currentTarget)) { await read(); toast('Read again.'); } }
  async function fix(addresses) { if (await act(() => post(`${at}/repair`, { addresses }))) progress({ done: 0, total: 0, message: 'Starting…' }); }

  const key = (extra, text) => el('span.d-inline-flex.align-items-center.gap-3', el('span.key', { class: extra }), text), every = el('input.check', { type: 'checkbox', id: 'every', onchange: e => { all = e.target.checked; draw(); } });
  add(page, el('div.vstack.gap-7',
    el('header.d-flex.flex-wrap.align-items-center.justify-content-between.gap-5', el('div', !embedded && el('h1.mb-1', 'Mesh'), el('div.d-flex.flex-wrap.align-items-center.gap-3', score, el('span.fg-2', network.health))), repair),
    !embedded && house.networks.length > 1 && el('nav.nav.nav-pills', { 'aria-label': 'Networks' }, house.networks.map(n => el('a.nav-link', { href: `#/network/${encodeURIComponent(n.name)}`, class: n === network ? 'active' : '', 'aria-current': n === network ? 'page' : null }, `${n.name} · ${protocolLabel(n.protocol)}`))),
    el('div.row.g-7', el('div.lg:col-8', el('section.card', el('div.card-body', picture, el('div.d-flex.flex-wrap.align-items-center.gap-5.fs-sm.fg-2', key('', 'The way messages go'), key('key-weak', 'Weak'), key('key-failed', 'No answer'), key('key-none', 'Hear each other'), el('div.form-field', every, el('label', { for: 'every' }, 'Show all')))))), el('div.lg:col-4', side)),
    table, el('div.row', el('div.lg:col-6', batteries))));
  idle();
  read();
  const off = [on('repair', r => { if (r.network !== network.name) return; if (r.ended) { toast(r.message); read(); } else progress(r.progress); }), on('house', read)];
  return () => { stopped = true; off.forEach(f => f()); };
}
