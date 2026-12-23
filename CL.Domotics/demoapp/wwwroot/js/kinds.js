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
  { name: 'other', label: 'Other', theme: 'secondary', icon: 'cpu', is: () => true },
];
export const kindOf = d => Kinds.find(k => k.is(d));
export const kindBadge = d => { const k = kindOf(d); return el(`span.badge.badge-subtle.theme-${k.theme}.d-inline-flex.align-items-center.gap-2`, icon(k.icon), k.label); };

// The worst first: that is also the order when sorting by status.
export const Statuses = [
  { name: 'lost', label: 'No answer', theme: 'danger', is: d => !d.online },
  { name: 'battery', label: 'Battery low', theme: 'warning', is: d => state(d, 'batteryLow')?.value === true },
  { name: 'reading', label: 'Being read', theme: 'info', is: d => !d.ready },
  { name: 'asleep', label: 'Asleep', theme: 'secondary', is: d => d.sleeps },
  { name: 'fine', label: 'Works', theme: 'success', is: () => true },
];
export const statusOf = d => Statuses.find(s => s.is(d));
export const statusBadge = d => { const s = statusOf(d); return badge(s.label, s.theme); };

// The one thing that a device says about itself.
export function mainState(d) {
  if (!d.online) return '–';
  const outputs = d.states.filter(s => s.name === 'on' && s.endpoint);
  if (outputs.length > 1) return `${outputs.filter(s => s.value).length} of ${outputs.length} on`;
  const s = ['locked', 'level', 'on', 'position', 'temperature', 'door', 'motion', 'water', 'smoke'].map(n => state(d, n)).find(x => x && x.value !== null && x.value !== undefined);
  if (!s) return '–';
  if (s.name === 'level') return s.value ? show(s) : 'Off';
  if (s.name === 'on') return s.value ? 'On' : 'Off';
  if (s.name === 'locked') return s.value ? 'Locked' : 'Unlocked';
  if (s.name === 'position') return s.value === 100 ? 'Open' : s.value === 0 ? 'Closed' : `${s.value} % open`;
  return show(s);
}
export { iconOf };
