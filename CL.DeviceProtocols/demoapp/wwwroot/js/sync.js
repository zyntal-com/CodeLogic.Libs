// Reading devices: which are read now, how far they are, and which wait until they wake up. The same for every protocol.
import { act, add, badge, el, house, icon, menu, on, pathOf, post, toast } from './core.js';
import { kindBadge, powerBadge } from './kinds.js';

const running = d => ['queued', 'waitingToWake', 'reading'].includes(d.reading?.state);
export const isRunning = running;
export const neverRead = d => !d.ready && !running(d);
export const readAgain = devices => act(() => post('read', { devices: devices.map(d => d.key) }));

export function progress(d) {
  const r = d.reading, percent = Math.round(r.progress * 100);
  return el('div.vstack.gap-2', el('div.d-flex.justify-content-between.gap-4.fs-sm', el('span', r.state === 'queued' ? 'In line' : r.state === 'waitingToWake' ? 'Waits until it wakes up' : `Reading: ${r.step ?? '…'}`), r.state === 'reading' && el('span.value', `${percent} %`)),
    el('div.progress', { role: 'progressbar', 'aria-label': `Reading ${d.name}`, 'aria-valuenow': percent, 'aria-valuemin': 0, 'aria-valuemax': 100, style: '--bs-progress-height: .4rem' }, el('div.progress-bar', { style: `width: ${r.state === 'reading' ? Math.max(3, percent) : 0}%` })));
}

// The button with what to read. "of" gives the devices it is about.
export function readMenu(of) {
  const all = of(), fresh = all.filter(neverRead), mains = all.filter(d => d.power !== 'battery'), battery = all.filter(d => d.power === 'battery');
  const go = async (list, text) => { if (await readAgain(list)) toast(text, 'info'); };
  return menu([icon('arrow-repeat'), ' Read again'], [
    fresh.length > 0 && { label: `Those that were never read (${fresh.length})`, icon: 'question-lg', onclick: () => go(fresh, 'They are read now.') },
    { label: `All (${all.length})`, icon: 'arrow-repeat', disabled: !all.length, onclick: () => go(all, 'They are read one after the other. Those that sleep follow when they wake up.') },
    { label: `Those on the mains (${mains.length})`, icon: 'plug', disabled: !mains.length, onclick: () => go(mains, 'They are read one after the other.') },
    { label: `Those on a battery (${battery.length})`, icon: 'battery-half', disabled: !battery.length, onclick: () => go(battery, 'Those that sleep are read when they wake up. Press the button of each to go faster.') },
  ].filter(Boolean));
}

// What happens now. It is empty when nothing is read, and stays for a moment with what came out.
export function syncPanel(of) {
  const box = el('div', { 'aria-live': 'off' }), seen = new Set();
  let since = 0;
  function draw() {
    const mine = of(), now = mine.filter(running);
    if (now.length && !seen.size) since = Date.now();
    for (const d of now) seen.add(d.key);
    if (!seen.size) { box.replaceChildren(); return; }
    const all = mine.filter(d => seen.has(d.key)), done = all.filter(d => !running(d)), failed = done.filter(d => d.reading.state === 'failed'), asleep = now.filter(d => d.reading.state === 'waitingToWake');
    const part = all.reduce((s, d) => s + (running(d) ? d.reading.progress : 1), 0) / all.length, busy = now.length > asleep.length;
    const row = d => el('li.sync-row', el('div.min-w-0', el('a.link-plain.fw-semibold', { href: `#/device/${pathOf(d.key)}` }, d.name), el('div.d-flex.flex-wrap.gap-3.mt-1', d.ready || d.id ? kindBadge(d) : badge('Not known yet', 'warning'), powerBadge(d))),
      running(d) ? progress(d) : d.reading.state === 'failed' ? el('p.fs-sm.fg-danger.mb-0', d.reading.problem) : el('p.fs-sm.fg-2.mb-0', icon('check-lg', 'yes'), d.product === d.name ? ' Read' : ` It is a ${d.product}`));
    const order = { reading: 0, queued: 1, failed: 2, read: 3, notRead: 4 };
    const awake = all.filter(d => !asleep.includes(d)).sort((a, b) => order[a.reading.state] - order[b.reading.state]);
    box.replaceChildren(el('section.card', { 'aria-label': 'Reading devices' }, el('div.card-body.gap-6',
      el('div.d-flex.flex-wrap.align-items-center.justify-content-between.gap-4', el('p.guide-text.mb-0', busy ? `Reading your devices: ${done.length} of ${all.length} done` : asleep.length ? `${done.length} of ${all.length} done. ${asleep.length === 1 ? 'One sleeps' : `${asleep.length} sleep`}.` : failed.length ? `Done, but ${failed.length === 1 ? 'one' : failed.length} did not answer.` : 'All of them are read.'),
        !now.length && el('button.btn-outline.theme-secondary.btn-sm', { type: 'button', onclick: () => { seen.clear(); draw(); } }, 'Close')),
      el('div.progress', { role: 'progressbar', 'aria-label': 'All together', 'aria-valuenow': Math.round(part * 100), 'aria-valuemin': 0, 'aria-valuemax': 100 }, el('div.progress-bar', { style: `width: ${part * 100}%` })),
      awake.length > 0 && el('ul.list-unstyled.mb-0', awake.map(row)),
      asleep.length > 0 && el('div.vstack.gap-3', el('h3.h6.mb-0.d-flex.align-items-center.gap-3', icon('battery-half'), 'On a battery, asleep'),
        el('p.fs-sm.fg-2.mb-0', 'They work on as before, and are read when they wake up by themselves. That can take hours. Press the button of a device to do it now.'), el('ul.list-unstyled.mb-0', asleep.map(row))))));
  }
  draw();
  const off = [on('tile', key => { if (seen.has(key) || of().some(d => d.key === key && running(d))) draw(); }), on('house', draw)];
  return { element: box, stop: () => off.forEach(f => f()) };
}
