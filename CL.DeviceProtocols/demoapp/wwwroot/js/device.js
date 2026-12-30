// One device, as a guide: the one thing worth doing next, what people want to do in plain words, and everything else folded away.
import { act, add, ago, api, ask, askText, badge, crumbs, device, dialog, el, empty, house, icon, iconOf, newId, on, pathOf, post, protocolLabel, rocker, room, show, state, toast, upload } from './core.js';
import { controls } from './home.js';
import { guides as runningGuides, setHost, showGuide, start } from './guide.js';
import { kindBadge, mainState, powerBadge, statusBadge, statusOf } from './kinds.js';
import { isRunning, progress } from './sync.js';

export function devicePage(page, key, query) {
  let d = null, stopped = false, filter = '', first = query.get('guide');
  const at = pathOf(key), root = el('div.vstack.gap-8'), stage = el('div'), live = el('div.vstack.gap-5');
  add(page, root);
  const guide = (name, args) => start(d.network, d.address, name, args);
  const whole = (name, args) => start(d.network, null, name, args);

  async function read() {
    try {
      const [now, rules] = await Promise.all([api(`devices/${at}`), api('rules')]);
      d = now;
      used = JSON.stringify(rules.map(r => r.rule)).includes(JSON.stringify(key));
    }
    catch {
      if (!stopped) root.replaceChildren(crumbs(['Devices', '#/devices'], [key]), empty('This device is not there', 'It was removed, or its network is not connected.', el('a.btn-outline.theme-secondary', { href: '#/devices' }, 'All devices')));
      return;
    }
    if (stopped) return;
    // While a guide runs in the page only what is around it changes.
    if (stage.querySelector('.guide-here')) { now(); return; }
    draw();
    if (first) { const g = first; first = null; history.replaceState(null, '', `#/device/${at}`); guide(g); return; }
    // One that was started before the page was loaded again, or on another screen.
    const mine = runningGuides().find(g => g.subject === key);
    if (mine) showGuide(mine);
  }
  setHost(key, stage, () => { if (!stopped) read(); });

  const better = () => d.settings.filter(s => s.recommended !== undefined && s.value !== s.recommended);
  const named = () => d.name !== d.product;
  const ruleLink = () => `#/rule/new?${d.buttons ? 'button' : 'device'}=${encodeURIComponent(d.key)}`;
  let used = false; // is there a rule with it

  const expandedGroups = new Set();

  function draw() {
    const folds = Object.fromEntries([...root.querySelectorAll('details.fold')].map(f => [f.dataset.name, f.open]));
    const fold = (name, title, ...content) => el('details.fold', { 'data-name': name, open: folds[name] }, el('summary', title), el('div.vstack.gap-6.pt-3.pb-7', content));
    next();
    root.replaceChildren(
      crumbs(['Devices', '#/devices'], ...(room(d.object) ? [[room(d.object).name, '#/']] : []), [d.name]),
      el('header.vstack.gap-4', el('h1.mb-0.text-break', d.name), el('div.d-flex.flex-wrap.align-items-center.gap-3', d.ready && kindBadge(d), statusBadge(d), (d.ready || d.power) && powerBadge(d), badge(protocolLabel(d.protocol)), d.product !== d.name && el('span.fg-2', d.product))),
      el('div.row.g-8', el('div.lg:col-7.vstack.gap-8', stage, wants()), el('div.lg:col-5.order-first.lg:order-last.vstack.gap-7', el('section.card', { 'aria-label': 'Now' }, el('div.card-body.gap-5', live)), d.simulated && simulator())),
      el('div', d.settings.length > 0 && fold('settings', `All settings (${d.settings.length})`, settings()), groups().length > 0 && fold('controls', 'Controls', controlled()), d.slots && fold('slots', 'Tags and codes', slots()), fold('about', 'About this product', about()), house.networks.find(n => n.name === d.network)?.hasMap && fold('link', 'Connection', link())));
    now();
  }

  // ── The one thing worth doing next ────────────────────────────────────
  function next() {
    const battery = state(d, 'battery'), n = better().length;
    const say = (title, text, button, onclick, more) => el('section.card', el('div.card-body.gap-5', el('p.guide-text.mb-0', title), text && el('p.fg-2.mb-0', text), button && el('div.d-flex.flex-wrap.gap-3', el('button.btn-solid.theme-primary.btn-lg', { type: 'button', onclick }, button), more)));
    // Done or not, and where to go for those that are open.
    const steps = [d.ready ? ['Answers', d.online, () => guide('check')] : ['Known', false, () => guide('read')], ['Has a name', named(), () => guide('setup')], ['In a room', !!d.object, move], ['Settings fit', d.ready && !n, () => { const f = root.querySelector('[data-name=settings]'); f.open = true; f.scrollIntoView({ behavior: 'smooth' }); }], ['Does something by itself', used, () => { location.hash = ruleLink(); }]];
    const here = steps.findIndex(x => !x[1]);
    const list = el('div.stepper-overflow', el('ol.stepper.stepper-horizontal.w-100', steps.map(([t, done, go], k) => el('li.stepper-item', { class: done ? 'active' : '', 'aria-current': k === here ? 'step' : null }, done ? el('span', t, el('span.visually-hidden', ' (done)')) : el('button.step-open', { type: 'button', onclick: go }, t)))));
    if (isRunning(d)) {
      const asleep = d.reading.state === 'waitingToWake';
      const card = say(asleep ? 'It sleeps. I read it as soon as it wakes up.' : d.ready ? 'I am reading it again.' : 'I am finding out what it is.', asleep ? d.instructions?.wakeUp ?? 'Press its button once to wake it now. Otherwise see its manual.' : 'It tells what it can do and how it is set. This takes a moment.');
      card.querySelector('.card-body').append(progress(d));
      stage.replaceChildren(card);
      return;
    }
    const card = !d.ready && d.online ? say(d.reading.state === 'failed' ? 'I could not read it.' : 'I do not know yet what this is.', d.reading.problem ?? 'It was never read. I ask it which product it is, what it can do and how it is set.', 'Read it now', () => guide('read'))
      : !d.online ? say('It does not answer.', `It was last heard ${ago(d.lastSeen)}. Let us find out why, one step at a time.`, 'Find out why', () => guide('check'), el('button.btn-outline.theme-secondary.btn-lg', { type: 'button', onclick: () => whole('replace', { device: d.address }) }, 'Replace it'))
      : statusOf(d).name === 'battery' ? say(`Its battery is at ${show(battery)}.`, 'Change it soon. Afterwards, check whether it is back.', 'I changed the battery', () => guide('check'))
      : !named() || !d.object ? say('Let us set it up.', 'A name, a room, a few questions, and then we try it out. It takes a minute.', 'Start', () => guide('setup'))
      : n ? say(n === 1 ? 'One setting would work better with another value.' : `${n} settings would work better with other values.`, better().slice(0, 2).map(s => s.recommendedReason).join(' '), n === 1 ? 'Use the better value' : 'Use the better values', async e => { const r = await act(() => post(`devices/${at}/recommended`), e.currentTarget); if (r) { if (!r.queued) toast(r.message); read(); } })
      : !used ? say(d.buttons ? 'Now choose what its buttons do.' : 'It is ready. Let it do something by itself.', 'A rule takes three choices: when, if, and then what.', 'Make a rule', () => { location.hash = ruleLink(); })
      : say('Everything is set up.', 'Nothing left to do here.');
    card.querySelector('.card-body').prepend(list);
    stage.replaceChildren(card);
  }

  // ── What do you want to do? ───────────────────────────────────────────
  function wants() {
    const does = name => d.functions.some(f => f.name === name), all = [];
    const want = (text, i, onclick) => all.push(el('button.want', { type: 'button', onclick }, icon(i), el('span.want-text', text), icon('chevron-right')));
    if (does('setTemperature')) want('Make it warmer or colder', 'thermometer-half', () => guide('setTemperature'));
    if (does('setLevel')) want('Set how bright it is', 'brightness-high', () => guide('setLevel'));
    if (d.slots) want('Add a tag or a code', 'plus-lg', () => guide('learn'));
    if (groups().length) want('Let it control another device directly', 'diagram-3', link1);
    if (d.ready) all.push(el('a.want', { href: ruleLink() }, icon('signpost-split'), el('span.want-text', d.buttons ? 'Choose what its buttons do' : 'Let it start something by itself'), icon('chevron-right')));
    want(named() && d.object ? 'Go through the setup again' : 'Set it up', 'magic', () => guide('setup'));
    want(d.ready ? 'Read it again: what it is, what it can do, how it is set' : 'Read it: find out what it is', 'arrow-repeat', () => guide('read'));
    want('Give it another name', 'pencil', rename);
    want(d.object ? 'Move it to another room' : 'Put it in a room', 'house-door', move);
    want('Something is wrong with it', 'search', () => guide('check'));
    if (d.capabilities.includes('identify')) want('Show me which one it is', 'lightbulb', () => act(() => post(`devices/${at}/run`, { function: 'identify' })));
    if (d.capabilities.includes('firmwareUpdate')) want('Update its firmware', 'arrow-repeat', update);
    if (d.online) want('Remove it', 'trash', () => whole('remove'));
    else { want('Put a new one in its place', 'arrow-left-right', () => whole('replace', { device: d.address })); want('Remove it, without its button', 'trash', forget); }
    const known = new Set(['setup', 'read', 'check', 'learn', 'setTemperature', 'setLevel', 'turnOn', 'turnOff']), others = d.guides.filter(g => !known.has(g.name));
    return el('section.vstack.gap-4', el('h2.h4.mb-0', 'What do you want to do?'), el('div', all), others.length > 0 && el('details.fold', { 'data-name': 'others' }, el('summary', 'More it can do'), el('div', others.map(g => el('button.want', { type: 'button', onclick: () => guide(g.name) }, icon('play'), el('span.want-text', g.label), icon('chevron-right'))))));
  }

  function now() {
    const main = mainState(d), outputs = d.states.filter(s => s.name === 'on' && s.endpoint).length > 1, single = d.capabilities.includes('switch') && !outputs && state(d, 'on');
    live.replaceChildren(el('div.d-flex.align-items-center.justify-content-between.gap-5', el('p.plate-big.mb-0', { style: 'font-size: 2.75rem' }, !d.ready ? 'Not known yet' : main === '–' ? (d.online ? 'Ready' : 'No answer') : main), d.online && single ? rocker('On', single.value, v => act(() => post(`devices/${at}/run`, { function: v ? 'turnOn' : 'turnOff' }))) : icon(iconOf(d), 'icon-lg')), ...controls(d, true).filter(Boolean));
    if (d.states.some(s => s !== single && s.name !== 'batteryLow')) live.append(el('table.table.table-sm.align-middle.mb-0', el('thead.visually-hidden', el('tr', ['What', 'Value', 'When'].map(t => el('th', { scope: 'col' }, t)))), el('tbody', d.states.filter(s => s.name !== 'batteryLow' && !(s === single)).map(s =>
      el('tr', el('th.fw-normal.fg-2', { scope: 'row' }, s.label, s.endpoint ? ` (${d.endpoints[s.endpoint] ?? s.endpoint})` : ''), el('td.value.fw-semibold.text-end', s.name === 'color' && s.value ? `#${s.value}` : show(s)), el('td.fg-3.fs-sm.text-end', s.updatedAt ? ago(s.updatedAt) : ''))))));
  }

  // ── Settings ──────────────────────────────────────────────────────────
  function settings() {
    const list = el('div.vstack.gap-6');
    const row = s => {
      const id = newId(), note = el('small.form-text');
      const set = async value => {
        note.textContent = 'Setting it…';
        const r = await act(() => post(`devices/${at}/setting`, { name: s.name, value }));
        note.textContent = r ? (r.queued ? 'It gets this when it wakes up.' : 'Saved.') : 'Not saved.';
        if (r && !r.queued) s.value = value;
        return !!r;
      };
      const current = s.value ?? '';
      let input;
      if (s.readOnly) input = el('p.mb-0.value', { id }, s.options?.find(o => o.value === s.value)?.label ?? `${current} ${s.unit ?? ''}`);
      else if (s.onlyOptions) input = el('select.form-control', { id, onchange: e => set(Number(e.target.value)) }, s.value === undefined && el('option', { value: '' }, 'Not known yet'), s.options.map(o => el('option', { value: o.value, selected: o.value === s.value }, o.label)));
      else {
        const box = el('input.form-control', { id, type: s.min === undefined && typeof s.value !== 'number' ? 'text' : 'number', value: current, min: s.min, max: s.max, onchange: e => { if (e.target.value !== '') set(e.target.type === 'number' ? Number(e.target.value) : e.target.value); } });
        input = s.unit ? el('div.input-group', box, el('span.input-group-text', s.unit)) : box;
      }
      const hints = !s.onlyOptions && s.options?.length ? s.options.map(o => `${o.value} = ${o.label}`).join(', ') : s.min !== undefined && !s.onlyOptions ? `${s.min} to ${s.max}` : '';
      return el('div.grid.gap-3', el('div.g-col-12.md:g-col-7', el('label.fw-medium', { for: id }, s.label), s.destructive && [' ', badge('Careful', 'danger')], s.description && el('p.fs-sm.fg-2.mb-0', s.description)),
        el('div.form-field.g-col-12.md:g-col-5', input, hints && el('small.form-text', hints), note,
          s.recommended !== undefined && s.value !== s.recommended && el('div.d-flex.flex-wrap.align-items-center.gap-3', el('small.form-text.flex-fill', `Better: ${s.options?.find(o => o.value === s.recommended)?.label ?? s.recommended}. ${s.recommendedReason}`), el('button.btn-outline.theme-primary.btn-sm', { type: 'button', onclick: async e => { const b = e.currentTarget; if (await set(s.recommended)) b.parentElement.remove(); } }, 'Use it'))));
    };
    const fill = () => {
      const words = filter.toLowerCase().split(/\s+/).filter(Boolean);
      const groups = [...Map.groupBy(d.settings, s => s.group.key).values()];
      groups.sort((a, b) => a[0].group.order - b[0].group.order);
      const sections = [];
      for (const settings of groups) {
        const { key, label } = settings[0].group;
        const found = settings.filter(s => words.every(w => (label + ' ' + s.label + ' ' + (s.description ?? '')).toLowerCase().includes(w)));
        if (!found.length) continue;
        const section = el('details.fold', { open: groups.length === 1 || words.length > 0 || expandedGroups.has(key) },
          el('summary', label + ' (' + found.length + ')'), el('div.vstack.gap-6.pt-3.pb-7', found.map(row)));
        section.ontoggle = () => {
          if (filter.trim() || !section.isConnected) return;
          if (section.open) expandedGroups.add(key);
          else expandedGroups.delete(key);
        };
        sections.push(section);
      }
      list.replaceChildren(...sections);
      if (!sections.length) list.append(el('p.fg-2.mb-0', d.settings.length ? 'No setting has these words.' : 'It has no settings.'));
    };
    fill();
    return [d.settings.length > 0 && el('div.form-field', { style: 'max-width: 20rem' }, el('label.form-label', { for: 'find-setting' }, 'Find a setting'), el('input.form-control', { type: 'search', id: 'find-setting', value: filter, oninput: e => { filter = e.target.value; fill(); } })), list];
  }

  // ── Controls: who follows it, without the computer ────────────────────
  // The group that reports to the controller is the network's own, and left as it is.
  const groups = () => (d.links ?? []).flatMap(l => l.groups.filter(g => !g.lifeline).map(g => ({ ...g, endpoint: l.endpoint, key: `${l.endpoint}/${g.id}`, name: l.endpoint ? `${g.label} (${d.endpoints[l.endpoint] ?? l.endpoint})` : g.label })));
  function controlled() {
    const row = (g, t) => el('li.d-flex.align-items-center.justify-content-between.gap-3', el('span', t.key ? el('a', { href: `#/device/${pathOf(t.key)}` }, t.name) : t.name, t.endpoint !== undefined && ` (part ${t.endpoint})`),
      el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', 'aria-label': `Stop controlling ${t.name}`, onclick: async e => { if (await act(() => post(`devices/${at}/unlink`, { endpoint: g.endpoint, group: g.id, address: t.address, targetEndpoint: t.endpoint }), e.currentTarget)) read(); } }, 'Stop'));
    return [el('p.fg-2.mb-0', 'What is listed here follows this device by radio, also when this computer is off.'),
      ...groups().map(g => el('div.vstack.gap-3', el('h3.h6.mb-0', g.name), g.targets.length ? el('ul.list-unstyled.vstack.gap-3.mb-0', { style: 'max-width: 30rem' }, g.targets.map(t => row(g, t))) : el('p.fs-sm.fg-3.mb-0', 'Nothing yet.'))),
      el('div', el('button.btn-outline.theme-primary', { type: 'button', onclick: link1 }, 'Add a device'))];
  }
  // Two questions: what should follow, and which one.
  function link1() {
    const all = groups(), what = newId(), who = newId(), why = el('div');
    const group = el('select.form-control', { id: what, onchange: () => fill() }, all.map(g => el('option', { value: g.key }, g.max ? `${g.name} (${g.targets.length} of ${g.max})` : g.name)));
    const target = el('select.form-control', { id: who });
    const save = el('button.btn-solid.theme-primary', { type: 'button', onclick: async () => {
      const g = all.find(x => x.key === group.value);
      if (await act(() => post(`devices/${at}/link`, { endpoint: g.endpoint, group: g.id, target: target.value }), save)) { x.close(); read(); }
    } }, 'Connect them');
    async function fill() {
      const g = all.find(x => x.key === group.value), full = g.max && g.targets.length >= g.max;
      const list = await act(() => api(`devices/${at}/links/${g.endpoint}/${g.id}`)) ?? [];
      const can = list.filter(t => !t.refused && !g.targets.some(o => o.key === t.key));
      target.replaceChildren(...can.map(t => el('option', { value: t.key }, t.name)));
      save.disabled = target.disabled = full || !can.length;
      const no = list.filter(t => t.refused);
      why.replaceChildren(...(full ? [el('p.fg-2.mb-0', 'This group is full. Remove one first.')] : no.length ? [el('details.fs-sm.fg-2', el('summary', no.length === 1 ? 'Why is one device missing?' : `Why are ${no.length} devices missing?`), el('ul.mb-0.mt-2', no.map(t => el('li', `${t.name}: ${t.refused}`))))] : []));
    }
    const x = dialog('Control another device', el('div.vstack.gap-5',
      el('p.mb-0', `The other device follows ${d.name} by itself, without a rule. It keeps working when this computer is off.`),
      el('div.form-field', el('label.form-label', { for: what }, 'What should happen'), group),
      el('div.form-field', el('label.form-label', { for: who }, 'With which device'), target), why,
      d.sleeps && el('p.fg-2.mb-0', `${d.name} sleeps. It learns this when it wakes up next: press its button to wake it now.`)),
    [el('button.btn-outline.theme-secondary', { type: 'button', 'data-bs-dismiss': 'dialog' }, 'Cancel'), save]);
    fill();
  }
  function update() {
    const id = newId(), input = el('input.form-control', { type: 'file', id });
    const x = dialog('Update its firmware', el('div.vstack.gap-5',
      el('p.mb-0', 'Only take a file that the manufacturer made for exactly this product and region. A wrong one can leave it unusable.'),
      el('div.form-field', el('label.form-label', { for: id }, 'Firmware file'), input, el('small.form-text', `It runs ${d.firmware ?? 'an unknown version'} now.`))),
    [el('button.btn-outline.theme-secondary', { type: 'button', 'data-bs-dismiss': 'dialog' }, 'Cancel'), el('button.btn-solid.theme-danger', { type: 'button', onclick: async e => {
      const file = input.files[0];
      if (file && await act(() => upload(`devices/${at}/firmware?file=${encodeURIComponent(file.name)}`, file), e.currentTarget)) x.close();
    } }, 'Update')]);
  }

  // ── The side ──────────────────────────────────────────────────────────
  const slots = () => [el('div.d-flex.flex-wrap.gap-3', d.slots.map(s => el('span.badge', { class: s.used ? 'theme-primary' : 'badge-subtle theme-secondary', title: s.used ? 'In use' : 'Free' }, s.number))), el('p.fg-2.mb-0', `${d.slots.filter(s => s.used).length} of ${d.slots.length} are in use.`)];
  const about = () => {
    const rows = [['Description', d.description], ['Manufacturer', d.homepage ? el('a', { href: d.homepage, target: '_blank', rel: 'noopener noreferrer' }, d.manufacturer) : d.manufacturer], ['Also sold as', d.alsoSoldAs?.join(', ')], ['Manual', d.manual && el('a', { href: d.manual, target: '_blank', rel: 'noopener noreferrer' }, 'Open')],
      ['Runs on', { battery: 'Battery', mains: 'Mains', either: 'Mains or battery' }[d.power]], ['Firmware', d.firmware], ['Address', d.key], ['Last heard', ago(d.lastSeen)],
      ['Class', { generated: 'From a database, not tested', written: 'Written by hand', tested: 'Tested with a real one', unknown: 'None: it works by what it can do' }[d.status]], ['Data from', d.sourceUrl ? el('a', { href: d.sourceUrl, target: '_blank', rel: 'noopener noreferrer' }, 'zwave-js') : null]].filter(r => r[1]);
    const how = d.instructions && Object.entries({ add: 'Adding it', remove: 'Removing it', wakeUp: 'Waking it', reset: 'Resetting it' }).filter(([k]) => d.instructions[k]);
    return [el('dl.row.gy-3.mb-0', { style: 'max-width: 46rem' }, rows.flatMap(([k, v]) => [el('dt.col-5.sm:col-4.fg-2.fw-normal', k), el('dd.col-7.sm:col-8.mb-0.text-break', v)])),
      how?.length > 0 && el('div.vstack.gap-5', { style: 'max-width: 46rem' }, how.map(([k, t]) => el('div', el('h3.h6.mb-1', t), el('p.mb-0.lines', d.instructions[k])))),
      d.notes?.length > 0 && el('ul.fg-2.mb-0.vstack.gap-3', d.notes.map(n => el('li', n)))];
  };
  const link = () => {
    const out = el('p.fs-sm.fg-2.mb-0', 'Sends it five messages, and tells how many arrive.');
    return [out, el('div.d-flex.gap-3', el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: async e => {
      out.textContent = 'Testing…';
      const r = await act(() => post(`networks/${encodeURIComponent(d.network)}/test/${encodeURIComponent(d.address)}`), e.currentTarget);
      out.textContent = r ? `${r.received} of ${r.sent} arrived${r.averageMs ? `, in ${r.averageMs} ms` : ''}${r.signal ? `, at ${r.signal} dBm` : ''}.` : 'It could not be tested.';
    } }, 'Test it'), el('a.btn-text.theme-secondary.btn-sm', { href: `#/network/${encodeURIComponent(d.network)}` }, 'Open the map'))];
  };
  function simulator() {
    const buttons = el('div.d-flex.flex-wrap.gap-3');
    const fill = async () => buttons.replaceChildren(...(await api(`simulate/${at}/events`)).map(e => el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: async () => { await act(() => post(`simulate/${at}/events/${encodeURIComponent(e.id)}`)); fill(); } }, e.label)));
    fill();
    return el('section.card.card-subtle', el('div.card-body', el('h2.h6.mb-0', 'Simulate'), el('p.fs-sm.fg-2.mb-0', 'What you would do to a real one.'), buttons));
  }

  // ── Changing it ───────────────────────────────────────────────────────
  async function rename() { const name = await askText('Rename', 'Name', d.name, `Leave it empty for "${d.product}".`); if (name !== null) act(() => post(`devices/${at}/name`, { name: name || null })); }
  async function move() {
    const id = newId();
    const pick = el('select.form-control', { id }, el('option', { value: '' }, 'Nowhere'), house.objects.map(o => el('option', { value: o.id, selected: o.id === d.object }, o.path.replaceAll('/', ' › '))));
    const x = dialog('Move to a room', el('div.form-field', el('label.form-label', { for: id }, 'Room'), pick), [el('button.btn-outline.theme-secondary', { type: 'button', 'data-bs-dismiss': 'dialog' }, 'Cancel'), el('button.btn-solid.theme-primary', { type: 'button', onclick: () => { act(() => post(`devices/${at}/place`, { object: pick.value ? Number(pick.value) : null })); x.close(); } }, 'Move')]);
  }
  async function forget() { if (await ask(`Remove ${d.name}?`, 'It does not answer, so it cannot be told. When it comes back, reset it before you add it again.', 'Remove', 'danger') && await act(() => post(`devices/${at}/forget`))) location.hash = '#/devices'; }

  read();
  const off = [on('house', read), on('tile', k => {
    if (k !== key || !d || live.querySelector('[data-busy]')) return;
    const before = d.reading.state, wasReady = d.ready, product = d.product;
    if (!device(key)) return;
    if (device(key).ready !== wasReady || device(key).product !== product || (before !== device(key).reading.state && !isRunning(device(key)))) { read(); return; }
    if (!stage.querySelector('.guide-here') && (isRunning(device(key)) || before !== device(key).reading.state)) { Object.assign(d, device(key)); next(); }
    Object.assign(d, device(key));
    now();
  })];
  return () => { stopped = true; setHost(null); off.forEach(f => f()); };
}
