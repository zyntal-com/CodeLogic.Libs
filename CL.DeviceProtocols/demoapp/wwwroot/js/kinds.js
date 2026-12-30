// What kind of device it is, and how it is doing: the same words, badges and order on every page, for every protocol.
import { badge, el, icon, iconOf, show, state } from './core.js';

const has = (d, ...c) => c.some(x => d.capabilities.includes(x));
export const Kinds = [
  { name: 'light', label: 'Light', theme: 'warning', icon: 'lightbulb', is: d => has(d, 'dimmer', 'colorLight') || (has(d, 'switch') && d.category === 'lighting') },
  { name: 'keypad', label: 'Keypad', theme: 'accent', icon: 'grid-3x3-gap', is: d => has(d, 'codeSlots') },
  { name: 'lock', label: 'Lock', theme: 'accent', icon: 'lock', is: d => has(d, 'lock') },
  { name: 'climate', label: 'Climate', theme: 'danger', icon: 'thermometer-half', is: d => has(d, 'thermostat') },
  { name: 'cover', label: 'Blind', theme: 'steel', icon: 'window', is: d => has(d, 'cover') },
  { name: 'siren', label: 'Siren', theme: 'danger', icon: 'volume-up', is: d => has(d, 'siren') },
  { name: 'plug', label: 'Switch', theme: 'success', icon: 'plug', is: d => has(d, 'switch') },
  { name: 'sensor', label: 'Sensor', theme: 'info', icon: 'activity', is: d => has(d, 'detector', 'sensor') },
  { name: 'remote', label: 'Button', theme: 'secondary', icon: 'hand-index-thumb', is: d => has(d, 'buttons') },
  { name: 'unknown', label: 'Not known yet', theme: 'warning', icon: 'question-lg', is: d => !d.ready },
  { name: 'other', label: 'Other', theme: 'secondary', icon: 'cpu', is: () => true },
];
export const kindOf = d => Kinds.find(k => k.is(d));
export const kindBadge = d => { const k = kindOf(d); return el(`span.badge.badge-subtle.theme-${k.theme}.d-inline-flex.align-items-center.gap-2`, icon(k.icon), k.label); };

// The worst first: that is also the order when sorting by status.
export const Statuses = [
  { name: 'lost', label: 'No answer', theme: 'danger', is: d => !d.online },
  { name: 'battery', label: 'Battery low', theme: 'warning', is: d => state(d, 'batteryLow')?.value === true },
  { name: 'reading', label: 'Being read', theme: 'info', is: d => ['reading', 'queued'].includes(d.reading?.state) },
  { name: 'waiting', label: 'Read when it wakes', theme: 'info', is: d => d.reading?.state === 'waitingToWake' },
  { name: 'unread', label: 'Never read', theme: 'warning', is: d => !d.ready },
  { name: 'asleep', label: 'Asleep', theme: 'secondary', is: d => d.sleeps },
  { name: 'fine', label: 'Works', theme: 'success', is: () => true },
];
export const statusOf = d => Statuses.find(s => s.is(d));
export const statusBadge = d => { const s = statusOf(d); return badge(d.reading?.state === 'reading' ? `Reading ${Math.round(d.reading.progress * 100)} %` : s.label, s.theme); };

// What feeds it. One on a battery may listen all the time, or sleep.
export const Powers = [
  { name: 'mains', label: 'Mains', theme: 'success', icon: 'plug', is: d => d.power === 'mains' || d.power === 'either' },
  { name: 'battery', label: 'Battery', theme: 'warning', icon: 'battery-half', is: d => d.power === 'battery' },
  { name: 'unknown', label: 'Power not known', theme: 'secondary', icon: 'question-lg', is: () => true },
];
export const powerOf = d => Powers.find(p => p.is(d));
export function powerBadge(d) {
  const p = powerOf(d), level = state(d, 'battery')?.value, low = state(d, 'batteryLow')?.value === true;
  if (p.name !== 'battery') return el(`span.badge.badge-subtle.theme-${p.name === 'mains' ? 'secondary' : p.theme}.d-inline-flex.align-items-center.gap-2`, icon(p.icon), p.label);
  return el(`span.badge.badge-subtle.theme-${low ? 'danger' : level === undefined || level === null ? 'secondary' : 'success'}.d-inline-flex.align-items-center.gap-2`, { title: d.sleeps ? 'On a battery. It sleeps most of the time.' : 'On a battery. It listens all the time.' },
    icon(level === undefined || level === null ? 'battery' : level < 15 ? 'battery' : level < 70 ? 'battery-half' : 'battery-full'), level === undefined || level === null ? 'Battery' : `Battery ${Math.round(level)} %`);
}

// The one thing that a device says about itself.
export function mainState(d) {
  if (!d.online) return '–';
  const outputs = d.states.filter(s => s.name === 'on' && s.endpoint);
  if (outputs.length > 1) return `${outputs.filter(s => s.value).length} of ${outputs.length} on`;
  const s = ['locked', 'level', 'on', 'position', 'temperature', 'door', 'motion', 'water', 'smoke'].map(n => state(d, n)).find(x => x && x.value !== null && x.value !== undefined);
  if (!s) { const t = state(d, 'targetTemperature'); return t && t.value !== null ? `Set to ${show(t)}` : '–'; }
  if (s.name === 'level') return s.value ? show(s) : 'Off';
  if (s.name === 'on') return s.value ? 'On' : 'Off';
  if (s.name === 'locked') return s.value ? 'Locked' : 'Unlocked';
  if (s.name === 'position') return s.value === 100 ? 'Open' : s.value === 0 ? 'Closed' : `${s.value} % open`;
  return show(s);
}
export { iconOf };
