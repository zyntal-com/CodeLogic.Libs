// Rules: when, if, then, else. The editor asks the server what there is, so every device, state and function offers the input that fits its type.
import { act, add, api, ask, badge, clock, crumbs, dialog, el, empty, flagWord, house, stateWord, icon, menu, newId, on, post, rocker, room, toast, toggle } from './core.js';

let words = [];                 // what every device can tell and do
const known = key => words.find(d => d.key === key);
const loadWords = async () => { words = await api('vocabulary'); };
const Days = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
const week = [1, 2, 3, 4, 5, 6, 0];
const nameOf = ref => known(ref?.key)?.name ?? ref?.name ?? 'a device';

// ── In words ────────────────────────────────────────────────────────────
const span = s => s >= 3600 && s % 3600 === 0 ? `${s / 3600} h` : s >= 60 && s % 60 === 0 ? `${s / 60} min` : `${s} s`;
const stateOf = x => known(x.device?.key)?.states.find(s => s.name === x.state && (s.endpoint ?? 0) === (x.endpoint ?? 0));
const say = (x, s = stateOf(x)) => {
  const label = `${(s?.label ?? x.state ?? '…')}${s?.output ? ` (${s.output})` : ''}`;
  const value = s?.kind === 'flag' ? stateWord(s, x.value, true) : s?.options?.find(o => o.value === x.value)?.label ?? `${x.value ?? '…'}${s?.unit ? ` ${s.unit}` : ''}`;
  return x.op === 'changes' ? `${label} changes` : `${label} ${{ is: 'is', isNot: 'is not', above: 'is above', below: 'is below' }[x.op] ?? 'is'} ${value}`;
};
// "Gate is locked", but "Sensor: Temperature is above 20 °C".
const about = x => { const s = stateOf(x); return s?.kind === 'flag' && !s.output && x.op !== 'changes' && ['on', 'locked', 'door', 'playing'].includes(s.name) ? `${nameOf(x.device)} is ${flagWord(s.name, x.value, true)}` : `${nameOf(x.device)}: ${say(x)}`; };
const sayDays = d => !d?.length ? 'every day' : d.length === 5 && [1, 2, 3, 4, 5].every(x => d.includes(x)) ? 'on weekdays' : d.length === 2 && d.includes(0) && d.includes(6) ? 'at the weekend' : `on ${week.filter(x => d.includes(x)).map(x => Days[x].slice(0, 3)).join(', ')}`;
const sayWhen = t => t.kind === 'time' ? `${t.at ?? '…'} ${sayDays(t.days)}` : t.kind === 'button' ? `${nameOf(t.device)}: ${known(t.device?.key)?.buttons?.find(b => b.number === t.button)?.label ?? 'any button'} ${t.action}${t.presses > 1 ? ` ${t.presses} times` : ''}${t.slot ? ` with slot ${t.slot}` : ''}`
  : t.kind === 'online' ? `${nameOf(t.device)} ${t.online ? 'answers again' : 'stops answering'}` : `${about(t)}${t.forSeconds ? ` for ${span(t.forSeconds)}` : ''}`;
const sayIf = c => ['all', 'any', 'none'].includes(c.kind) ? (c.kind === 'none' ? 'none of ' : '') + (c.items ?? []).map(i => ['all', 'any', 'none'].includes(i.kind) ? `(${sayIf(i)})` : sayIf(i)).join(c.kind === 'all' ? ' and ' : ' or ')
  : c.kind === 'time' ? `it is ${c.from ?? '…'} to ${c.to ?? '…'}` : c.kind === 'days' ? `it is ${sayDays(c.days).replace(/^on /, '')}` : c.kind === 'online' ? `${nameOf(c.device)} ${c.online ? 'answers' : 'does not answer'}` : about(c);
const functionsOf = s => s.device ? known(s.device.key)?.functions ?? [] : shared(s);
const sayStep = s => {
  if (s.kind === 'wait') return `wait ${span(s.seconds ?? 0)}`;
  if (s.kind === 'notify') return `tell "${plain(s.text)}"`;
  if (s.kind === 'stop') return 'stop';
  if (s.kind === 'if') return `if ${(s.if && sayIf(s.if)) || '…'} (${saySteps(s.then ?? []) || 'nothing'}${s.else?.length ? `, else ${saySteps(s.else)}` : ''})`;
  const f = functionsOf(s).find(x => x.name === s.function), values = (f?.arguments ?? []).map(a => a.options?.find(o => o.value === s.arguments?.[a.name])?.label ?? (s.arguments?.[a.name] !== undefined ? `${s.arguments[a.name]}${a.unit ? ` ${a.unit}` : ''}` : null)).filter(Boolean);
  return `${s.everything ? 'everything' : s.object ? `all in ${room(s.object)?.name ?? 'a room'}` : nameOf(s.device)}: ${(f?.label ?? s.function ?? '…').toLowerCase()}${values.length ? ` ${values.join(', ')}` : ''}`;
};
// {House/4.temperature} as people read it.
const plain = text => (text ?? '').replace(/\{([^{}]+)\.(\w+)\}/g, (all, key, name) => { const d = known(key), x = d?.states.find(y => y.name === name); return x ? `[${x.label.toLowerCase()} of ${d.name}]` : all; });
const saySteps = steps => steps.map(sayStep).join(', then ');

// What all devices of a room can do together: each function once.
function shared(s) {
  const inside = s.everything ? null : new Set(house.objects.filter(o => { for (let x = o; x; x = room(x.parent)) if (x.id === s.object) return true; return false; }).map(o => o.id));
  const all = new Map();
  for (const d of words) if (!inside || inside.has(d.object)) for (const f of d.functions) if (!all.has(f.name) && !['learn', 'store', 'clear', 'read', 'refresh'].includes(f.name)) all.set(f.name, { ...f, arguments: f.arguments.filter(a => a.name !== 'endpoint') });
  return [...all.values()];
}

// ── The list ────────────────────────────────────────────────────────────
const Status = { running: ['Runs now', 'info'], done: ['Worked', 'success'], failed: ['Failed', 'danger'], stopped: ['Stopped', 'secondary'] };

export function rulesPage(page) {
  const list = el('div.vstack.gap-5');
  add(page, el('div.vstack.gap-7', el('header.d-flex.flex-wrap.align-items-center.justify-content-between.gap-5', el('div', el('h1.mb-1', 'Rules'), el('p.fg-2.mb-0', 'When something happens, the house does the rest.')), el('a.btn-solid.theme-primary', { href: '#/rule/new' }, icon('plus-lg'), ' New rule')), list));
  let stopped = false;
  async function read() {
    const [rules] = await Promise.all([api('rules'), words.length ? null : loadWords()]);
    if (stopped) return;
    list.replaceChildren(...(rules.length ? [el('div', rules.map(({ rule: r, problems, last }) => el('article.rule', { class: r.enabled === false ? 'is-off' : '' },
      rocker(`${r.name} is on`, r.enabled !== false, v => act(() => post(`rules/${r.id}/enabled/${v}`)).then(read), true),
      el('div.vstack.gap-3.min-w-0.rule-text', el('h2.h5.mb-0', el('a.link-plain', { href: `#/rule/${r.id}` }, r.name)),
        el('p.mb-0.fg-1', el('b', 'When '), r.when.map(sayWhen).join(', or ') || 'you run it', r.if && [el('b', ' if '), sayIf(r.if)], el('b', ' then '), saySteps(r.then) || 'nothing', r.if && r.else.length > 0 && [el('b', ' else '), saySteps(r.else)], '.'),
        (problems.length > 0 || last) && el('div.d-flex.flex-wrap.align-items-center.gap-3.fs-sm', problems.map(p => badge(p.message, 'warning')), last && [badge(...Status[last.status]), el('span.fg-3', `${clock(last.at)}, ${last.reason}`)])),
      menu(icon('three-dots'), [
        { label: 'Change', icon: 'pencil', onclick: () => { location.hash = `#/rule/${r.id}`; } }, { label: 'Run it now', icon: 'play', onclick: () => act(() => post('rules/run', r)) },
        { label: 'Copy', icon: 'copy', onclick: async () => { const x = await act(() => post('rules', { ...r, id: '', name: `${r.name} (copy)`, enabled: false })); if (x) location.hash = `#/rule/${x.id}`; } }, null,
        { label: 'Remove', icon: 'trash', danger: true, onclick: async () => { if (await ask(`Remove "${r.name}"?`, 'This cannot be undone.', 'Remove', 'danger') && await act(() => api(`rules/${r.id}`, 'DELETE'))) read(); } }], { class: 'btn-text theme-secondary btn-icon btn-sm', 'aria-label': `More about ${r.name}` }))))] : []));
    if (!rules.length) list.append(empty('No rules yet', 'Start with one that turns on a light when someone walks by.', el('a.btn-solid.theme-primary', { href: '#/rule/new' }, 'New rule')));
  }
  read();
  const off = [on('run', r => { if (r.status !== 'running' || !r.steps.length) read(); }), on('rules', read), on('house', async () => { await loadWords(); read(); })];
  return () => { stopped = true; off.forEach(f => f()); };
}

// ── The editor ──────────────────────────────────────────────────────────
export async function rulePage(page, id, query) {
  const root = el('div.vstack.gap-7');
  add(page, root);
  await loadWords();
  let rule;
  if (id === 'new') {
    rule = { id: '', name: '', enabled: true, restarts: true, when: [], if: null, then: [], else: [] };
    const button = query.get('button');
    const other = query.get('device');
    if (other && known(other)) rule.when.push({ kind: 'state', device: ref(other), op: 'is' });
    if (button && known(button)) rule.when.push({ kind: 'button', device: ref(button), button: known(button).buttons?.[0]?.number ?? null, action: 'pressed', presses: 1 });
  } else {
    rule = (await api('rules')).find(r => r.rule.id === id)?.rule;
    if (!rule) { root.append(crumbs(['Rules', '#/rules'], ['Not there']), empty('This rule is not there', 'It was removed.', el('a.btn-outline.theme-secondary', { href: '#/rules' }, 'All rules'))); return () => {}; }
  }
  let problems = [], tried = false, before = JSON.stringify(rule), check = null, runs = [];
  const dirty = () => JSON.stringify(rule) !== before;
  function ref(key) { const d = known(key); return d ? { key, name: d.name, product: d.product } : { key }; }

  // Everything is drawn again after a change of the structure; typing in a field only changes the rule.
  const changed = () => { draw(); validate(); };
  let asked = 0;
  async function validate() {
    const mine = ++asked;
    const p = await post('rules/validate', rule).catch(() => null);
    if (!p || mine !== asked) return;
    problems = p;
    for (const e of root.querySelectorAll('[data-at]')) mark(e);
    save.disabled = false;
  }
  function mark(e) {
    const mine = problems.filter(p => p.where === e.dataset.at && (tried || !p.isError));
    e.classList.toggle('has-error', mine.some(p => p.isError));
    e.querySelector(':scope > .problem')?.remove();
    if (mine.length) e.append(el('small.problem.w-100', { class: mine.some(p => p.isError) ? 'fg-danger' : 'fg-warning' }, mine.map(p => p.message).join(' ')));
  }

  // ── Fields by type ────────────────────────────────────────────────────
  const pick = (label, options, value, onchange, extra = '') => el('select.form-control', { 'aria-label': label, class: extra, onchange: e => onchange(e.target.value) },
    !options.some(o => String(o[0]) === String(value)) && el('option', { value: '', selected: true, disabled: true }, 'Choose…'), options.map(o => o[2] ? el('optgroup', { label: o[1] }, o[2].map(i => el('option', { value: i[0], selected: String(i[0]) === String(value) }, i[1]))) : el('option', { value: o[0], selected: String(o[0]) === String(value) }, o[1])));

  function devices(value, fits, onchange, more = []) {
    const groups = [...house.objects.map(o => [`g${o.id}`, o.path.replaceAll('/', ' › '), words.filter(d => d.object === o.id && fits(d)).map(d => [d.key, d.name])]), ['g', 'Not in a room', words.filter(d => !d.object && fits(d)).map(d => [d.key, d.name])]].filter(g => g[2].length);
    const gone = value?.key && !known(value.key);
    const s = el('select.form-control.is-device', { 'aria-label': 'Device', onchange: e => onchange(e.target.value) }, !value && !more.some(m => m[2]) && el('option', { value: '', selected: true, disabled: true }, 'Choose a device…'), gone && el('option', { value: value.key, selected: true }, `${value.name ?? value.key} (gone)`),
      more.length > 0 && el('optgroup', { label: 'Several at once' }, more.map(m => el('option', { value: m[0], selected: m[2] }, m[1]))), groups.map(g => el('optgroup', { label: g[1] }, g[2].map(i => el('option', { value: i[0], selected: i[0] === value?.key }, i[1])))));
    return s;
  }
  const number = (label, value, oninput, { unit, min, max } = {}) => {
    const input = el('input.form-control.is-number', { type: 'number', step: 'any', value: value ?? '', min, max, 'aria-label': label, oninput: e => { oninput(e.target.value === '' ? null : Number(e.target.value)); validate(); } });
    return unit ? el('div.input-group', input, el('span.input-group-text', unit)) : input;
  };
  // A state, how it is compared, and a value of its type.
  function comparison(x, isTrigger) {
    const d = known(x.device?.key), s = stateOf(x);
    if (!d) return x.device ? [el('span.fg-2', say(x))] : [];
    const ops = !s ? [] : s.kind === 'flag' ? [['is', 'is']] : s.kind === 'number' && !s.options ? [['above', 'is above'], ['below', 'is below'], ['is', 'is exactly']] : [['is', 'is'], ['isNot', 'is not']];
    if (isTrigger && s) ops.push(['changes', 'changes']);
    const value = !s || x.op === 'changes' ? null
      : s.kind === 'flag' ? pick('Value', [['true', yes(s)], ['false', no(s)]], x.value, v => { x.value = v === 'true'; changed(); })
      : s.options ? pick('Value', s.options.map(o => [o.value, o.label]), x.value, v => { x.value = Number(v); changed(); })
      : s.kind === 'number' ? number('Value', x.value, v => { x.value = v; }, { unit: s.unit })
      : el('input.form-control', { value: x.value ?? '', 'aria-label': 'Value', oninput: e => { x.value = e.target.value; validate(); } });
    return [pick('State', d.states.map(s => [`${s.name}|${s.endpoint ?? 0}`, `${s.label}${s.output ? ` (${s.output})` : ''}`]), x.state ? `${x.state}|${x.endpoint ?? 0}` : '', v => {
      const [name, ep] = v.split('|');
      Object.assign(x, { state: name, endpoint: Number(ep) });
      const now = stateOf(x);
      // The value starts as something of the right type.
      Object.assign(x, now.kind === 'flag' ? { op: 'is', value: true } : now.options ? { op: 'is', value: now.options[0].value } : now.kind === 'number' ? { op: 'above', value: null } : { op: 'is', value: '' });
      changed();
    }), s && pick('Compare', ops, x.op, v => { x.op = v; changed(); }), value];
  }
  const yes = s => stateWord(s, true, true), no = s => stateWord(s, false, true);
  const time = (label, value, set) => el('input.form-control', { type: 'time', value: value ?? '', 'aria-label': label, class: 'is-time', oninput: e => { set(e.target.value); validate(); } });
  const days = x => el('div.btn-group.flex-wrap', { role: 'group', 'aria-label': 'Days' }, week.map(n => {
    const b = el('label.btn-check.btn-outline.theme-secondary.btn-sm', el('input', { type: 'checkbox', checked: x.days?.includes(n), onchange: e => { x.days = e.target.checked ? [...(x.days ?? []), n] : x.days.filter(d => d !== n); validate(); } }), Days[n].slice(0, 3));
    return b;
  }));
  function duration(x, name, label) {
    const s = x[name] ?? 0, unit = s && s % 3600 === 0 ? 3600 : s && s % 60 === 0 ? 60 : 1;
    let per = unit;
    const n = el('input.form-control.is-number', { type: 'number', min: 0, step: 'any', value: s ? s / unit : '', placeholder: '0', 'aria-label': label, oninput: e => { x[name] = e.target.value === '' ? null : Number(e.target.value) * per; validate(); } });
    return [n, pick('Unit', [[1, 'seconds'], [60, 'minutes'], [3600, 'hours']], unit, v => { per = Number(v); if (n.value !== '') x[name] = Number(n.value) * per; validate(); })];
  }
  const tools = (list, i, what) => el('div.part-tools', list.length > 1 && [
    el('button.btn-text.theme-secondary.btn-icon.btn-sm', { type: 'button', disabled: i === 0, 'aria-label': `Move ${what} up`, onclick: () => { list.splice(i - 1, 0, ...list.splice(i, 1)); changed(); } }, icon('arrow-up')),
    el('button.btn-text.theme-secondary.btn-icon.btn-sm', { type: 'button', disabled: i === list.length - 1, 'aria-label': `Move ${what} down`, onclick: () => { list.splice(i + 1, 0, ...list.splice(i, 1)); changed(); } }, icon('arrow-down'))],
    el('button.btn-text.theme-secondary.btn-icon.btn-sm', { type: 'button', 'aria-label': `Remove ${what}`, onclick: () => { list.splice(i, 1); changed(); } }, icon('x-lg')));
  const plus = (label, items) => el('div', menu([icon('plus-lg'), ` ${label}`], items, { class: 'btn-outline theme-secondary btn-sm' }));

  // ── When ──────────────────────────────────────────────────────────────
  const trigger = (t, i) => el('div.part', { 'data-at': `when[${i}]` },
    i > 0 && el('span.fw-semibold', 'or'),
    t.kind === 'time' ? [icon('clock', 'fg-3'), 'at', time('Time', t.at, v => { t.at = v; }), days(t)]
      : t.kind === 'button' ? [icon('hand-index-thumb', 'fg-3'), devices(t.device, d => d.buttons, k => { t.device = ref(k); t.button = known(k).buttons[0]?.number; t.slot = null; changed(); }), t.device && known(t.device.key) && [
        pick('Button', [['', 'any button'], ...known(t.device.key).buttons.map(b => [b.number, b.label])], t.button ?? '', v => { t.button = v === '' ? null : Number(v); changed(); }),
        known(t.device.key).slots ? null : pick('What', [['1', 'pressed once'], ['2', 'pressed twice'], ['3', 'pressed three times'], ['held', 'held down'], ['released', 'let go']], t.action === 'pressed' ? t.presses : t.action, v => { Object.assign(t, /\d/.test(v) ? { action: 'pressed', presses: Number(v) } : { action: v, presses: 1 }); changed(); }),
        known(t.device.key).slots && pick('Tag or code', [['', 'with any tag or code'], ...known(t.device.key).slots.map(n => [n, `with slot ${n}`])], t.slot ?? '', v => { t.slot = v === '' ? null : Number(v); changed(); })]]
      : t.kind === 'online' ? [icon('wifi', 'fg-3'), devices(t.device, () => true, k => { t.device = ref(k); changed(); }), pick('What', [['false', 'stops answering'], ['true', 'answers again']], t.online, v => { t.online = v === 'true'; changed(); })]
      : [icon('activity', 'fg-3'), devices(t.device, d => d.states.length, k => { t.device = ref(k); if (!stateOf(t)) Object.assign(t, { state: null, value: null }); changed(); }), comparison(t, true),
        t.state && t.op !== 'changes' && el('span.d-inline-flex.align-items-center.gap-3', 'for', duration(t, 'forSeconds', 'For how long'))],
    tools(rule.when, i, 'this start'));

  // ── If ────────────────────────────────────────────────────────────────
  const conditions = list => [
    { label: 'A device is …', icon: 'activity', onclick: () => { list.push({ kind: 'state', op: 'is' }); changed(); } }, { label: 'It is between …', icon: 'clock', onclick: () => { list.push({ kind: 'time', from: '18:00', to: '23:00' }); changed(); } },
    { label: 'It is a certain day', icon: 'calendar-week', onclick: () => { list.push({ kind: 'days', days: [] }); changed(); } }, { label: 'A device answers', icon: 'wifi', onclick: () => { list.push({ kind: 'online', online: true }); changed(); } }, null,
    { label: 'A group', icon: 'collection', onclick: () => { list.push({ kind: 'any', items: [] }); changed(); } }];
  function group(c, at, tool, result) {
    return el('div.vstack.gap-4', { 'data-at': at },
      el('div.d-flex.flex-wrap.align-items-center.gap-3', pick('How many', [['all', 'All of these are so'], ['any', 'Any of these is so'], ['none', 'None of these is so']], c.kind, v => { c.kind = v; changed(); }, 'w-auto'), verdict(result), tool),
      el('div.nested.vstack.gap-4', c.items.map((x, i) => {
        const where = `${at}.items[${i}]`, mine = result?.items?.[i];
        if (['all', 'any', 'none'].includes(x.kind)) return group(x, where, tools(c.items, i, 'this group'), mine);
        return el('div.part', { 'data-at': where },
          x.kind === 'time' ? [icon('clock', 'fg-3'), 'it is', time('From', x.from, v => { x.from = v; }), 'to', time('To', x.to, v => { x.to = v; })] : x.kind === 'days' ? [icon('calendar-week', 'fg-3'), 'it is', days(x)]
            : x.kind === 'online' ? [icon('wifi', 'fg-3'), devices(x.device, () => true, k => { x.device = ref(k); changed(); }), pick('What', [['true', 'answers'], ['false', 'does not answer']], x.online, v => { x.online = v === 'true'; changed(); })]
            : [icon('activity', 'fg-3'), devices(x.device, d => d.states.length, k => { x.device = ref(k); if (!stateOf(x)) Object.assign(x, { state: null, value: null }); changed(); }), comparison(x, false)],
          tools(c.items, i, 'this condition'), mine && el('small.w-100', { class: mine.result ? 'yes' : 'no' }, icon(mine.result ? 'check-lg' : 'x-lg'), ` ${mine.text}`));
      }), plus('Add a condition', conditions(c.items))));
  }
  const verdict = r => r && el('span.d-inline-flex.align-items-center.gap-2.fw-medium.fs-sm', { class: r.result ? 'yes' : 'no' }, icon(r.result ? 'check-circle' : 'x-circle'), r.result ? 'So now' : 'Not so now');
  const asGroup = c => !c ? null : ['all', 'any', 'none'].includes(c.kind) ? c : { kind: 'all', items: [c] };

  // ── Then and else ─────────────────────────────────────────────────────
  const steps = (list, at, depth) => [list.map((s, i) => step(s, i, list, `${at}[${i}]`, depth)), plus(list.length ? 'Add a step' : 'Do something', [
    { label: 'A device or room does …', icon: 'play', onclick: () => { list.push({ kind: 'run', arguments: {} }); changed(); } }, { label: 'Wait', icon: 'hourglass-split', onclick: () => { list.push({ kind: 'wait', seconds: 60 }); changed(); } },
    { label: 'Tell me', icon: 'bell', onclick: () => { list.push({ kind: 'notify', text: '' }); changed(); } }, depth < 4 && { label: 'If … then … else', icon: 'signpost-split', onclick: () => { list.push({ kind: 'if', if: { kind: 'all', items: [] }, then: [], else: [] }); changed(); } },
    { label: 'Stop the rule', icon: 'stop', onclick: () => { list.push({ kind: 'stop' }); changed(); } }].filter(Boolean))];

  function step(s, i, list, at, depth) {
    if (s.kind === 'if') {
      s.if = asGroup(s.if) ?? { kind: 'all', items: [] };
      s.then ??= [];
      s.else ??= [];
      return el('div.inner.vstack.gap-5', { 'data-at': at }, el('div.d-flex.align-items-center', el('h3.word', 'If'), tools(list, i, 'this question')), group(s.if, `${at}.if`),
        el('div.vstack.gap-4', { 'data-at': `${at}.then` }, el('h3.word', 'Then'), el('div.nested.vstack.gap-4', steps(s.then, `${at}.then`, depth + 1))), el('div.vstack.gap-4', el('h3.word', 'Else'), el('div.nested.vstack.gap-4', steps(s.else, `${at}.else`, depth + 1))));
    }
    if (s.kind === 'wait') return el('div.part', { 'data-at': at }, icon('hourglass-split', 'fg-3'), 'Wait', duration(s, 'seconds', 'How long'), tools(list, i, 'this step'));
    if (s.kind === 'stop') return el('div.part', { 'data-at': at }, icon('stop', 'fg-3'), 'Stop the rule here', tools(list, i, 'this step'));
    if (s.kind === 'notify') {
      const input = el('input.form-control.is-text', { value: s.text ?? '', placeholder: 'What to tell', 'aria-label': 'What to tell', maxLength: 300, oninput: e => { s.text = e.target.value; validate(); } });
      const values = words.flatMap(d => d.states.filter(x => !x.endpoint).map(x => [`{${d.key}.${x.name}}`, `${d.name}: ${x.label}`]));
      return el('div.part', { 'data-at': at }, icon('bell', 'fg-3'), 'Tell', input, el('select.form-control', { 'aria-label': 'Put in a value', style: 'max-width: 11rem', onchange: e => { s.text = `${input.value}${input.value && !input.value.endsWith(' ') ? ' ' : ''}${e.target.value}`; changed(); } }, el('option', { value: '' }, 'Put in a value…'), values.map(v => el('option', { value: v[0] }, v[1]))), tools(list, i, 'this step'));
    }
    const f = functionsOf(s).find(x => x.name === s.function);
    const target = devices(s.device, d => d.functions.length, v => {
      const was = s.function;
      delete s.device; delete s.object; s.everything = false;
      if (v === '*') s.everything = true; else if (v.startsWith('o:')) s.object = Number(v.slice(2)); else s.device = ref(v);
      if (!functionsOf(s).some(x => x.name === was)) Object.assign(s, { function: null, arguments: {} });
      changed();
    }, [['*', 'Everything', !!s.everything], ...house.objects.map(o => [`o:${o.id}`, `All in ${o.path.replaceAll('/', ' › ')}`, s.object === o.id])]);
    return el('div.part', { 'data-at': at }, icon('play', 'fg-3'), target, (s.device || s.object || s.everything) && pick('What to do', functionsOf(s).map(x => [x.name, x.label]), s.function, v => {
      s.function = v;
      s.arguments = {};
      for (const a of functionsOf(s).find(x => x.name === v).arguments) if (a.default !== undefined) s.arguments[a.name] = a.default;
      changed();
    }), f?.arguments.map(a => argument(a, s)), tools(list, i, 'this step'));
  }
  // The input that fits the type of an argument.
  function argument(a, s) {
    const set = v => { if (v === null || v === undefined || v === '') delete s.arguments[a.name]; else s.arguments[a.name] = v; };
    if (a.options) return pick(a.label, [...(a.optional ? [['', a.name === 'endpoint' ? 'first output' : 'usual']] : []), ...a.options.map(o => [o.value, o.label])], s.arguments[a.name] ?? (a.optional ? '' : undefined), v => { set(v === '' ? null : Number(v)); changed(); });
    if (a.kind === 'flag') return el('span.d-inline-flex.align-items-center.gap-3', toggle(a.label, s.arguments[a.name], v => { set(v); validate(); }), a.label);
    if (a.kind === 'number') return number(a.label, s.arguments[a.name], set, a);
    if (a.name === 'color') { if (!s.arguments.color) s.arguments.color = 'ffb347'; return el('input.swatch', { type: 'color', value: `#${String(s.arguments.color).replace('#', '')}`, 'aria-label': a.label, oninput: e => set(e.target.value.slice(1)) }); }
    return el('input.form-control', { value: s.arguments[a.name] ?? '', placeholder: a.label, 'aria-label': a.label, oninput: e => { set(e.target.value); validate(); } });
  }

  // ── The page ──────────────────────────────────────────────────────────
  const save = el('button.btn-solid.theme-primary', { type: 'button', onclick: async () => {
    tried = true;
    try {
      const r = await post('rules', rule);
      rule.id = r.id;
      before = JSON.stringify(rule);
      toast('Saved.');
      if (id === 'new') { history.replaceState(null, '', `#/rule/${r.id}`); id = r.id; draw(); }
    } catch (e) {
      problems = e.body?.problems ?? problems;
      for (const x of root.querySelectorAll('[data-at]')) mark(x);
      toast(e.message, 'danger');
      root.querySelector('.has-error')?.scrollIntoView({ block: 'center', behavior: 'smooth' });
    }
  } }, 'Save');
  const history_ = el('div.vstack.gap-4');

  function draw() {
    rule.if = asGroup(rule.if);
    const scroll = window.scrollY, active = root.contains(document.activeElement) ? [...root.querySelectorAll('input, select, button')].indexOf(document.activeElement) : -1;
    const name = newId(), mode = newId();
    const block = (word, at, hint, extra, ...content) => el('section.stage', { 'aria-label': word, class: extra, 'data-at': at }, el('div.vstack.gap-4', el('div.d-flex.flex-wrap.align-items-baseline.gap-4', el('h2.word', word), el('span.fg-3', hint)), content));
    root.replaceChildren(crumbs(['Rules', '#/rules'], [rule.name || 'New rule']),
      el('header.d-flex.flex-wrap.align-items-end.justify-content-between.gap-5',
        el('div.form-field.flex-fill', { style: 'max-width: 32rem', 'data-at': 'name' }, el('label.form-label', { for: name }, 'Name of the rule'), el('input.form-control.form-control-lg', { id: name, value: rule.name, maxLength: 100, placeholder: 'Light in the hall', autocomplete: 'off', oninput: e => { rule.name = e.target.value; validate(); } })),
        el('div.btn-toolbar', menu([icon('play'), ' Try it'], [
          { label: 'Ask the question, then do it', icon: 'signpost-split', onclick: () => run() }, { label: 'Do "then"', icon: 'check-lg', onclick: () => run('then') }, { label: 'Do "else"', icon: 'x-lg', onclick: () => run('else') }]), save)),
      el('div.wire',
        block('When', null, rule.when.length ? 'Any of these starts it.' : 'Without one it only runs by hand.', 'is-start', rule.when.map(trigger), plus('Add a start', [
          { label: 'A device changes', icon: 'activity', onclick: () => { rule.when.push({ kind: 'state', op: 'is' }); changed(); } }, { label: 'A button is pressed', icon: 'hand-index-thumb', onclick: () => { rule.when.push({ kind: 'button', action: 'pressed', presses: 1 }); changed(); } },
          { label: 'At a time', icon: 'clock', onclick: () => { rule.when.push({ kind: 'time', at: '07:00', days: [] }); changed(); } }, { label: 'A device stops answering', icon: 'wifi', onclick: () => { rule.when.push({ kind: 'online', online: false }); changed(); } }])),
        block('If', null, rule.if ? 'Asked at the moment it starts.' : 'Leave it out to always go on.', '', rule.if ? [group(rule.if, 'if', el('button.btn-text.theme-secondary.btn-sm.ms-auto', { type: 'button', onclick: () => { rule.if = null; check = null; changed(); } }, 'Leave it out'), check),
          rule.if.items.length > 0 && el('div', el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: async () => { check = await act(() => post('rules/check', rule.if)); draw(); } }, icon('question-lg'), ' Is it so now?'))] : plus('Add a condition', (() => { const items = []; return conditions({ push: x => { rule.if = { kind: 'all', items: [x] }; } }); })())),
        el('div.fork', { class: rule.if ? 'has-two' : '' }, block('Then', 'then', rule.if ? 'When it is so.' : 'One after the other.', rule.if ? '' : 'is-last', steps(rule.then, 'then', 0)),
          rule.if && block('Else', 'else', 'When it is not so.', 'is-last', steps(rule.else, 'else', 0))),
        !rule.if && rule.else.length > 0 && el('div.alert.theme-warning.mb-0', 'It has an "else", but no "if": that part never runs.')),
      el('div.row.g-7', el('div.lg:col-6',
        el('section.card.h-100', el('div.card-body.gap-5', el('h2.h5.mb-0', 'In words'), el('p.mb-0.fg-2', `When ${rule.when.map(sayWhen).join(', or ') || 'you run it'}${rule.if?.items.length ? `, if ${sayIf(rule.if)}` : ''}: ${saySteps(rule.then) || '…'}.${rule.else.length && rule.if ? ` Else: ${saySteps(rule.else)}.` : ''}`),
          el('div.form-field', el('label.form-label', { for: mode }, 'When it starts again while it runs'), el('select.form-control', { id: mode, onchange: e => { rule.restarts = e.target.value === 'true'; validate(); } }, el('option', { value: 'true', selected: rule.restarts !== false }, 'Begin again from the top'), el('option', { value: 'false', selected: rule.restarts === false }, 'Let it finish first')))))),
        el('div.lg:col-6', el('section.card.h-100', el('div.card-body.gap-5', el('h2.h5.mb-0', 'What it did'), history_)))));
    for (const e of root.querySelectorAll('[data-at]')) mark(e);
    window.scrollTo({ top: scroll });
    if (active >= 0) [...root.querySelectorAll('input, select, button')][active]?.focus({ preventScroll: true });
    drawRuns();
  }
  async function run(branch) { tried = true; const r = await act(() => post(`rules/run${branch ? `?branch=${branch}` : ''}`, rule)); if (r) { runs = [r, ...runs]; drawRuns(); } else validate(); }
  function drawRuns() {
    history_.replaceChildren(...(runs.length ? runs.slice(0, 5).map(r => el('div.vstack.gap-2', el('div.d-flex.flex-wrap.align-items-center.gap-3', badge(...Status[r.status]), el('span.fs-sm.fg-2', `${clock(r.at)} · ${r.reason}`)), el('ul.list-unstyled.fs-sm.mb-0.vstack.gap-1', r.steps.map(s => el('li.d-flex.gap-3', icon(s.ok ? 'check-lg' : 'x-lg', s.ok ? 'yes' : 'no'), el('span.min-w-0.text-break', s.text, !s.ok && s.message && ` – ${s.message}`)))))) : [el('p.fs-sm.fg-2.mb-0', 'Nothing yet. Try it, or make happen what starts it.')]));
  }
  runs = (await api('rules/history')).filter(r => r.ruleId === rule.id && rule.id);
  draw();
  validate();
  const off = [on('run', r => { if (r.ruleId !== rule.id) return; const i = runs.findIndex(x => x.at === r.at); if (i < 0) runs.unshift(r); else runs[i] = r; drawRuns(); }), on('house', async () => { await loadWords(); })];
  const leave = e => { if (dirty()) e.preventDefault(); };
  addEventListener('beforeunload', leave);
  const stop = () => { off.forEach(f => f()); removeEventListener('beforeunload', leave); };
  stop.mayLeave = async () => !dirty() || ask('Leave without saving?', 'What you changed in this rule is lost.', 'Leave', 'danger');
  return stop;
}
