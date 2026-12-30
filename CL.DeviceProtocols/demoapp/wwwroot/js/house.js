// The house as it is now: a cutaway drawing, made from the rooms that people entered. What glows here glows there.
import { device, house, icon, state } from './core.js';

const make = (tag, props, ...children) => { const e = document.createElementNS('http://www.w3.org/2000/svg', tag); for (const [k, v] of Object.entries(props ?? {})) if (typeof v === 'function') e.addEventListener(k.slice(2), v); else if (v !== null && v !== undefined && v !== false) e.setAttribute(k, v); e.append(...children.flat().filter(c => c !== null && c !== undefined && c !== false)); return e; };
const W = 168, H = 104; // one room

// How bright a room is, what it is like in there, and who is in it.
function look(ids) {
  const mine = house.devices.filter(d => ids.includes(d.object) && d.online), find = name => mine.map(d => state(d, name)).find(s => s && s.value !== null);
  const light = Math.max(0, ...mine.filter(d => !['energy'].includes(d.category)).flatMap(d => state(d, 'level') ? [(state(d, 'level').value ?? 0) / 100] : d.states.filter(s => s.name === 'on').map(s => s.value ? 1 : 0)));
  const cover = mine.find(d => d.capabilities.includes('cover')), color = mine.find(d => state(d, 'color') && state(d, 'on')?.value);
  return { light, color: color ? `#${state(color, 'color').value}` : null, degrees: find('temperature')?.value, someone: mine.some(d => state(d, 'motion')?.value), shut: cover ? 1 - (state(cover, 'position')?.value ?? 100) / 100 : null, open: mine.some(d => state(d, 'door')?.value || state(d, 'locked')?.value === false),
    lost: house.devices.some(d => ids.includes(d.object) && !d.online), count: house.devices.filter(d => ids.includes(d.object)).length };
}
const person = (x, y) => make('g', { class: 'someone' }, make('circle', { cx: x, cy: y - 27, r: 5 }), make('path', { d: `M${x - 6} ${y}v-13q0-7 6-7t6 7v13z` }));
const words = (name, l) => `${name}: ${l.light > 0 ? 'lights on' : 'dark'}${l.degrees !== undefined ? `, ${Math.round(l.degrees)} degrees` : ''}${l.someone ? ', someone is there' : ''}${l.open ? ', open' : ''}${l.lost ? ', a device does not answer' : ''}`;
const degrees = (l, x, y) => l.degrees !== undefined && make('text', { class: 'degrees', x, y }, `${Math.round(l.degrees)}°`);

function cell(o, ids, x, y, w, go, id) {
  const l = look(ids), lit = l.light > 0, mid = x + w * 0.4, wx = x + w - 58;
  return make('g', { class: `room ${lit ? 'is-lit' : ''}`, tabindex: 0, role: 'link', 'aria-label': words(o.name, l), onclick: () => go(o.id), onkeydown: e => { if (e.key === 'Enter') go(o.id); } },
    make('defs', null, make('radialGradient', { id, gradientUnits: 'userSpaceOnUse', cx: mid, cy: y + 34, r: w * 0.72 }, make('stop', { offset: 0, 'stop-color': l.color ?? '#ffc75a', 'stop-opacity': 0.95 }), make('stop', { offset: 1, 'stop-color': l.color ?? '#ffb02e', 'stop-opacity': 0.18 }))),
    make('rect', { class: 'glow', x, y, width: w, height: H, fill: `url(#${id})`, style: `opacity:${lit ? 0.45 + l.light * 0.55 : 0}` }), make('rect', { class: 'air', x, y, width: w, height: H }),
    make('path', { class: 'line', d: `M${mid} ${y}v18` }), make('path', { class: 'shade', d: `M${mid - 11} ${y + 30}l6-12h10l6 12z` }),
    l.open ? make('g', null, make('path', { class: 'line', d: `M${wx + 8} ${y + H}V${y + 44}h26V${y + H}` }), make('path', { class: 'line', d: `M${wx + 8} ${y + 44}l-13 8v${H - 46}l13-6` }))
      : make('g', null, make('rect', { class: 'pane', x: wx, y: y + 22, width: 40, height: 34 }), make('path', { class: 'line', d: `M${wx + 20} ${y + 22}v34M${wx} ${y + 39}h40` }), l.shut !== null && make('rect', { class: 'slats', x: wx - 2, y: y + 20, width: 44, height: Math.max(3, 38 * l.shut) })),
    l.someone && person(x + 24, y + H - 1), make('text', { x: x + 10, y: l.someone ? y + 16 : y + H - 11 }, o.name), degrees(l, x + w - 10, y + H - 10), l.lost && make('circle', { class: 'is-lost', cx: x + w - 10, cy: y + 11, r: 4.5 }));
}

export function drawHouse(go) {
  const inside = o => house.objects.filter(x => x.parent === o.id), all = o => [o, ...inside(o).flatMap(all)], used = o => { const ids = all(o).map(x => x.id); return house.devices.some(d => ids.includes(d.object)); }, tops = house.objects.filter(o => !o.parent && used(o)), leaves = o => inside(o).length ? inside(o).flatMap(leaves) : [o];
  if (!tops.length) return null;
  const parts = [], ground = 330;
  let x = 24, n = 0;
  for (const top of tops) {
    const rooms = leaves(top).slice(0, 12);
    if (rooms.length === 1 && rooms[0] === top) {
      // Without rooms it is outside: a tree, a lamp at the path, a gate.
      const l = look([top.id]), lit = l.light > 0, id = `g${++n}`;
      parts.push(make('g', { class: `room ${lit ? 'is-lit' : ''}`, tabindex: 0, role: 'link', 'aria-label': words(top.name, l), onclick: () => go(top.id), onkeydown: e => { if (e.key === 'Enter') go(top.id); } },
        make('rect', { x, y: ground - 170, width: 210, height: 170, fill: 'transparent' }),
        make('defs', null, make('radialGradient', { id, gradientUnits: 'userSpaceOnUse', cx: x + 132, cy: ground - 74, r: 88 }, make('stop', { offset: 0, 'stop-color': l.color ?? '#ffc75a', 'stop-opacity': 0.95 }), make('stop', { offset: 1, 'stop-color': l.color ?? '#ffb02e', 'stop-opacity': 0 }))),
        make('path', { class: 'glow', d: `M${x + 40} ${ground}a90 90 0 1 1 184 0z`, fill: `url(#${id})`, style: `opacity:${lit ? 0.4 + l.light * 0.6 : 0}` }),
        make('path', { class: 'line', d: `M${x + 42} ${ground}v-56` }), make('path', { class: 'leaf', d: `M${x + 42} ${ground - 150}c26 0 36 24 30 44c14 14 4 44-30 44s-44-30-30-44c-6-20 4-44 30-44z` }),
        make('path', { class: 'line', d: `M${x + 132} ${ground}v-66` }), make('path', { class: 'shade', d: `M${x + 120} ${ground - 66}h24l-5-14h-14z` }),
        make('path', { class: 'line', d: l.open ? `M${x + 176} ${ground}v-36M${x + 214} ${ground}v-36M${x + 176} ${ground - 32}l16 7v24` : `M${x + 176} ${ground}v-36M${x + 214} ${ground}v-36M${x + 176} ${ground - 30}h38M${x + 176} ${ground - 8}h38M${x + 188} ${ground - 30}v22M${x + 201} ${ground - 30}v22` }),
        l.someone && person(x + 92, ground - 1), make('text', { x: x + 86, y: ground + 20 }, top.name), l.degrees !== undefined && make('text', { class: 'degrees', x: x + 214, y: ground + 20 }, `${Math.round(l.degrees)}°`), l.lost && make('circle', { class: 'is-lost', cx: x + 76, cy: ground + 15.5, r: 4.5 })));
      x += 240;
      continue;
    }
    const across = rooms.length <= 2 ? rooms.length : rooms.length <= 6 ? 2 : 3, rows = Math.ceil(rooms.length / across), width = across * W, y0 = ground - rows * H;
    const last = rooms.length % across || across;
    parts.push(make('path', { class: 'roof', d: `M${x - 16} ${y0}L${x + width / 2} ${y0 - 62}L${x + width + 16} ${y0}z` }), make('path', { class: 'roof', d: `M${x + width * 0.74} ${y0 - 33}v-28h17v41` }), make('rect', { class: 'wall', x, y: y0, width, height: rows * H }));
    rooms.forEach((r, i) => {
      // The row that is not full is on top, with wider rooms.
      const first = i < last, row = first ? 0 : Math.floor((i - last) / across) + 1, col = first ? i : (i - last) % across, w = first ? width / last : W;
      parts.push(cell(r, all(r).map(o => o.id), x + col * w, y0 + row * H, w, go, `g${++n}`));
    });
    x += width + 52;
  }
  const height = Math.max(...tops.map(t => { const c = leaves(t).length, across = c <= 2 ? c : c <= 6 ? 2 : 3; return c > 1 ? Math.ceil(c / across) * H + 74 : 180; }));
  return make('svg', { class: 'drawing', viewBox: `0 ${ground - height} ${x} ${height + 30}`, role: 'group', 'aria-label': 'The house as it is now' }, make('path', { class: 'ground', d: `M4 ${ground}H${x - 6}` }), ...parts);
}
