// Shows any guide. It knows five kinds of steps and nothing else, so guides that are written later work here too.
import { act, add, api, badge, clock, device, dialog, el, emit, house, icon, newId, on, pathOf, post, protocolLabel, searchBox, toast, toggle } from './core.js';

let open = null;               // the dialog that is there now
const running = new Map();     // every guide that runs, also those started on another screen

export const guides = () => [...running.values()];

export async function start(network, address, guide, args) {
  const run = await act(() => post('guides', { network, address, guide, arguments: args }));
  if (run) showGuide(run);
}

export async function loadGuides() {
  for (const g of await api('guides')) running.set(g.id, g);
  emit('guides');
}

on('guide', g => {
  const known = running.get(g.id);
  if (known && newer(known, g)) return;
  if (g.step.kind === 'end') running.delete(g.id); else running.set(g.id, g);
  emit('guides');
  if (open?.id === g.id) open.draw(g);
});

const Words = { next: 'Next', answer: 'Continue', skip: 'Skip', retry: 'Try again', cancel: 'Stop' };
// Choices of the guide that are a list, e.g. ports, are cards up to eight.
const Marks = { show: 'chat-left-text', ask: 'pencil-square', end: 'check-circle' };
// It listens: the same sign as for a radio.
function waves() {
  const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  s.setAttribute('viewBox', '0 0 40 40');
  s.setAttribute('aria-hidden', 'true');
  for (const [d, wave] of [['M20 30h.01', false], ['M14 24a8.5 8.5 0 0 1 12 0', true], ['M9 18.5a15.5 15.5 0 0 1 22 0', true], ['M4 13a22.5 22.5 0 0 1 32 0', true]]) {
    const p = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    p.setAttribute('d', d);
    p.setAttribute('class', wave ? 'wave' : '');
    if (!wave) p.setAttribute('style', 'stroke: currentColor; stroke-width: 6; stroke-linecap: round');
    s.append(p);
  }
  return s;
}

// The page of a device shows its guides itself.
let host = null;
export function setHost(subject, element, onend) { host = element ? { subject, element, onend } : null; }

const newer = (a, b) => a.step.number > b.step.number || (a.step.number === b.step.number && a.step.revision > b.step.revision);
export function showGuide(run) {
  // The next step can be here before the answer to the request that started it.
  const known = running.get(run.id);
  if (known && newer(known, run)) run = known;
  if (open) open.close();
  const body = el('div.vstack.gap-6', { 'aria-live': 'polite' }), footer = el('div.btn-toolbar.justify-content-end.w-100');
  let timer = null, last = null, d;
  const over = () => { clearInterval(timer); if (open === me) open = null; emit('guides'); };
  if (host && host.subject === run.subject) {
    const at = host, frame = el('section.card.guide-here', { 'aria-label': run.label, tabindex: -1 }, el('div.card-body.gap-7', el('div.d-flex.align-items-center.justify-content-between.gap-4', el('h2.h6.fg-2.mb-0', run.label), badge('Step by step', 'primary')), body, footer));
    at.element.replaceChildren(frame);
    d = { close: () => { frame.remove(); over(); at.onend(); } };
    frame.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  } else d = dialog(run.label, body, footer, { isStatic: true, onclose: over });
  const me = open = { id: run.id, close: () => d.close(), draw };
  draw(run);

  function draw(g) {
    const s = g.step;
    if (last && last.number === s.number && last.revision >= s.revision) return;
    // Only the text or the progress of the same step: what is being typed stays.
    const same = last?.number === s.number && last.kind === s.kind && s.kind === 'ask';
    last = s;
    if (same) return;
    clearInterval(timer);
    const ended = s.kind === 'end', bad = s.problem || s.outcome === 'failed';
    const mark = el('div.guide-mark', { class: bad ? 'is-bad' : '' }, s.kind === 'work' ? el('span.spinner-border', { role: 'status' }, el('span.visually-hidden', 'Working')) : s.kind === 'wait' && !bad ? waves() : icon(bad ? 'exclamation-triangle' : s.outcome === 'cancelled' ? 'x-lg' : Marks[s.kind]));
    const values = {};
    // One question with a few answers: pressing one is enough.
    const direct = s.fields?.length === 1 && s.fields[0].name === 'choice' && s.fields[0].options?.length <= 12;
    const form = direct ? el('div.vstack.gap-4', { role: 'group', 'aria-label': s.text }, s.fields[0].options.map(o => el('button.choice', { type: 'button', onclick: () => { values.choice = o.value; reply('answer'); } }, o.label, icon('chevron-right')))) : el('form.vstack.gap-5', { id: newId(), novalidate: true, onsubmit: e => { e.preventDefault(); reply(s.actions.includes('answer') ? 'answer' : 'next'); } }, (s.fields ?? []).map(f => field(f, values, s.fields.length === 1)));
    const wrong = el('p.fg-danger.mb-0', { hidden: true, role: 'alert' });
    const left = el('p.fs-sm.fg-3.mb-0');
    body.replaceChildren(mark, el('p.guide-text.mb-0.lines', s.text));
    add(body, s.problem && el('div.alert.theme-danger.mb-0', { role: 'alert' }, s.problem),
      s.details?.length > 0 && el('div.vstack.gap-3.fg-2', s.details.length > 1 && s.kind === 'show' ? el('ul.mb-0.vstack.gap-3', s.details.map(t => el('li.lines', t))) : s.details.map(t => el('p.mb-0.lines', t))),
      s.fields?.length > 0 && form, wrong,
      s.progress !== undefined && el('div.progress', { role: 'progressbar', 'aria-valuenow': Math.round(s.progress * 100) }, el('div.progress-bar', { style: `width:${s.progress * 100}%` })), s.until && left);
    if (s.until) {
      const tick = () => { const n = Math.max(0, Math.round((new Date(s.until) - Date.now()) / 1000)); left.textContent = `Waiting for ${Math.floor(n / 60)}:${String(n % 60).padStart(2, '0')} more`; };
      tick();
      timer = setInterval(tick, 1000);
    }
    if (s.kind === 'wait') simulator(g, () => last === s && body.isConnected).then(x => { if (x && last === s) body.append(x); });
    footer.replaceChildren();
    if (ended) {
      add(footer, g.network && el('a.btn-outline.theme-secondary', { href: `#/settings/protocols/${g.protocol}`, onclick: () => d.close() }, 'See the controller'), g.device && host?.subject !== g.device && el('a.btn-outline.theme-secondary', { href: `#/device/${pathOf(g.device)}`, onclick: () => d.close() }, 'Open the device'), g.guide === 'add' && s.outcome === 'done' && el('button.btn-outline.theme-secondary', { type: 'button', onclick: () => { d.close(); emit('add'); } }, 'Add another one'),
        el('button.btn-solid.theme-primary', { type: 'button', onclick: () => d.close() }, 'Done'));
      return;
    }
    const main = ['answer', 'next', 'retry'].find(a => s.actions.includes(a) && !(direct && a === 'answer'));
    for (const a of ['cancel', 'skip', main]) if (a && s.actions.includes(a))
      footer.append(el('button', { type: 'button', class: `${a === main ? 'btn-solid theme-primary' : 'btn-text theme-secondary'} ${a === 'cancel' ? 'me-auto' : ''}`, onclick: () => reply(a) }, Words[a]));
    if (matchMedia('(hover: hover)').matches) (form.querySelector('input:not([type=radio]), select, .choice') ?? footer.querySelector('.btn-solid'))?.focus();

    async function reply(action) {
      try { await post(`guides/${g.id}/reply`, { step: s.number, action, values: action === 'answer' ? values : undefined }); }
      catch (e) {
        if (e.body?.error === 'deviceprotocols.step_over') return; // another screen was faster; the next step is on its way
        wrong.textContent = e.message;
        wrong.hidden = false;
      }
    }
  }
}

// One field, by its type.
export function field(f, values, alone = false) {
  const id = newId();
  values[f.name] = f.default;
  const help = f.description && el('small.form-text', f.description);
  if (f.kind === 'flag') return el('div.form-field', toggle(f.label, f.default, v => { values[f.name] = v; }, { id }), el('label', { for: id }, f.label), help);
  if (f.options?.length && f.options.length <= (f.name === 'choice' ? 12 : 5) && !f.optional) {
    const own = alone && f.name === 'choice';
    return el('fieldset.form-group.vstack.gap-3', el('legend.form-label', { class: own ? 'visually-hidden' : '' }, f.label), f.options.map(o => {
      const i = newId();
      return el('div.form-field.form-field-card', el('input.radio', { type: 'radio', name: id, id: i, checked: o.value === f.default, onchange: () => { values[f.name] = o.value; } }), el('label', { for: i }, o.label));
    }), help);
  }
  if (f.long) {
    // Read here in the browser; a secret is not shown.
    const text = el('textarea.form-control.font-monospace', { id, rows: 5, spellcheck: false, autocomplete: 'off', class: f.secret ? 'is-secret' : '', placeholder: 'Paste it here', oninput: e => { values[f.name] = e.target.value; } });
    const file = newId();
    return el('div.vstack.gap-5', el('div.form-field', el('label.form-label', { for: file }, 'Choose a file'), el('input.form-control', { type: 'file', id: file, onchange: async e => {
      const chosen = e.target.files[0];
      if (!chosen) return;
      if (chosen.size > 1e6) { toast('This file is too big to be the right one.', 'danger'); return; }
      text.value = values[f.name] = await chosen.text();
    } })), el('div.form-field', el('label.form-label', { for: id }, 'or paste the text'), text, help));
  }
  const input = f.options?.length
    ? el('select.form-control', { id, onchange: e => { values[f.name] = e.target.value === '' ? undefined : Number(e.target.value); } }, (f.optional || f.default === undefined) && el('option', { value: '' }, f.optional ? '–' : 'Choose…'), f.options.map(o => el('option', { value: o.value, selected: o.value === f.default }, o.label)))
    : el('input.form-control', { id, type: f.kind === 'number' ? 'number' : f.secret ? 'password' : 'text', value: f.default ?? '', min: f.min, max: f.max, step: 'any', autocomplete: 'off', required: !f.optional, oninput: e => { values[f.name] = f.kind === 'number' ? (e.target.value === '' ? undefined : Number(e.target.value)) : e.target.value; } });
  const label = f.min !== undefined && f.max !== undefined && !f.options?.length ? `${f.label} (${f.min} to ${f.max})` : f.label;
  return el('div.form-field', el('label.form-label', { for: id }, label), f.unit ? el('div.input-group', input, el('span.input-group-text', f.unit)) : input, help);
}

// Without a real house someone has to press the buttons.
async function simulator(g, waits) {
  if (!g.subject || !house.simulated) return null;
  const [network, address] = [g.subject.split('/')[0], g.subject.split('/')[1]];
  let events = [];
  // The step is shown a moment before the network listens for a button.
  for (let i = 0; i < 20 && !events.length && waits(); i++) {
    if (i) await new Promise(r => setTimeout(r, 250));
    events = await api(address ? `simulate/${pathOf(g.subject)}/events` : `simulate/${encodeURIComponent(network)}`).catch(() => []);
  }
  if (!events.length) return null;
  const product = g.product ?? picked.get(network);
  const send = e => act(() => post(address ? `simulate/${pathOf(g.subject)}/events/${encodeURIComponent(e.id)}` : `simulate/${encodeURIComponent(network)}/${encodeURIComponent(e.id)}${e.id === 'join' && product ? `?product=${encodeURIComponent(product)}` : ''}`));
  const wanted = g.guide === 'remove' ? events.filter(e => e.id !== 'join') : address || network === 'home' ? events : events.filter(e => e.id === 'join');
  return el('div.card.card-subtle', el('div.card-body.gap-4', el('p.fs-sm.fg-2.mb-0', 'This house is simulated. Do it here:'), el('div.d-flex.flex-wrap.gap-3', wanted.map(e => el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: () => send(e) }, e.label)))));
}
const picked = new Map();

// ── Adding a device: which network, and which product when people know it ──
export async function addDevice() {
  if (!house.networks.length) { start(null, null, 'addNetwork'); return; }
  let network = house.networks.find(n => n.connected) ?? house.networks[0], product = null, ask = 0;
  const results = el('div.list-group'), chosen = el('div'), count = el('small.form-text'), search = newId();
  const box = searchBox({ id: search, placeholder: 'Manufacturer, model or kind', oninput: () => find() }), input = box.querySelector('input');
  const begin = el('button.btn-solid.theme-primary', { type: 'button', onclick: () => { d.close(); if (product) picked.set(network.name, product.id); else picked.delete(network.name); start(network.name, null, 'add', { product: product?.id ?? '' }); } }, 'I do not know which one');

  async function find() {
    const mine = ++ask, q = input.value.trim();
    if (!q) return before();
    const r = await api(`catalog?q=${encodeURIComponent(q)}&protocol=${network.protocol}`);
    if (mine !== ask) return;
    count.textContent = r.total ? `${r.total} of ${r.all} known products${r.total > r.items.length ? `; the first ${r.items.length} are shown` : ''}` : 'Not in the catalogue. That is fine: it is set up by what it can do.';
    results.replaceChildren(...r.items.map(item));
  }
  // Products that are in the house already come first: people often have several of a kind.
  function before() {
    const have = [...new Map(house.devices.filter(x => x.protocol === network.protocol && x.id).map(x => [x.id, x])).values()];
    count.textContent = have.length ? 'These you have already:' : 'It knows thousands of products.';
    results.replaceChildren(...have.map(x => item({ id: x.id, name: x.product })));
  }
  const item = p => el('button.list-group-item.list-group-item-action', { type: 'button', onclick: () => choose(p) }, el('span.d-block', p.name), p.description && el('span.fs-sm.fg-3', p.description));
  async function choose(p) {
    product = await api(`catalog/${p.id}`);
    begin.textContent = 'Add this one';
    chosen.replaceChildren(el('div.card.card-subtle', el('div.card-body.gap-4', el('div.d-flex.justify-content-between.align-items-start.gap-3', el('div', el('strong', product.name), el('p.fg-2.mb-0', product.description)), el('button.btn-close', { type: 'button', 'aria-label': 'Choose another one', onclick: clear })),
      product.instructions?.add && el('p.mb-0.lines', product.instructions.add), (product.manual || product.homepage) && el('div.d-flex.flex-wrap.gap-5.fs-sm', product.manual && el('a', { href: product.manual, target: '_blank', rel: 'noopener noreferrer' }, 'Manual'), product.homepage && el('a', { href: product.homepage, target: '_blank', rel: 'noopener noreferrer' }, product.manufacturer)))));
    results.hidden = true;
    count.hidden = true;
  }
  function clear() { product = null; begin.textContent = 'I do not know which one'; chosen.replaceChildren(); results.hidden = count.hidden = false; }

  const networks = house.networks.length > 1 && el('fieldset.form-group.vstack.gap-3', el('legend.form-label', 'What does it speak?'), el('div.grid.gap-3', house.networks.map(n => {
    const id = newId();
    return el('div.form-field.form-field-card.g-col-12.sm:g-col-6', el('input.radio', { type: 'radio', name: 'network', id, checked: n === network, disabled: !n.connected, onchange: () => { network = n; clear(); find(); } }),
      el('div.form-field-content', el('label', { for: id }, protocolLabel(n.protocol)), el('small.form-text', n.connected ? n.name : 'Not connected')));
  })));
  const missing = house.protocols.filter(p => !p.available);
  const d = dialog('Add a device', el('div.vstack.gap-6', networks, missing.length > 0 && el('p.fs-sm.fg-3.mb-0', `${missing.map(p => p.label).join(', ')} comes later.`),
    el('div.form-field', el('label.form-label', { for: search }, 'Which product is it?'), box, count), chosen, results), [el('button.btn-text.theme-secondary', { type: 'button', 'data-bs-dismiss': 'dialog' }, 'Cancel'), begin]);
  before();
  input.focus();
}
