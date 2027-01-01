import { h, fill, icon, button, iconButton, api, dialog, confirm, pill, plural, deviceName, vendorVersion, language, versionTree, tickedVersions, toast } from './ui.js';
import { refresh } from './main.js';
import { exportDialog } from './browse.js';

/**
 * Devices that someone collects while looking around, to export them together. Each has either the IDs of the chosen files, or null for
 * the current files, whichever those are at the time. It stays in this browser and holds only IDs, so the server decides what is shown.
 */
const MOST = 1000;
const load = () => { try { return new Map(JSON.parse(localStorage.getItem('basket') ?? '[]')); } catch { return new Map(); } };
function save(all) { if (all.size) localStorage.setItem('basket', JSON.stringify([...all])); else localStorage.removeItem('basket'); showCount(); }

/** Shows in the menu how many devices are in the basket. */
export function showCount() {
  const entry = document.querySelector('nav.side a[data-view=basket]'), n = load().size;
  if (!entry) return;
  fill(entry.querySelector('.label'), 'Basket', n > 0 && h('span', { class: 'count' }, n));
  entry.title = n ? `Export basket, ${plural(n, 'device')}` : 'Export basket';
  entry.setAttribute('aria-label', entry.title);
}
addEventListener('storage', e => { if (e.key === 'basket') showCount(); });

/** Adds the current files of these devices. One that is there already stays as it was. */
export function addDevices(ids) {
  const all = load(), fresh = ids.filter(id => !all.has(id));
  if (all.size + fresh.length > MOST) throw new Error(`The basket holds up to ${MOST} devices. Export these first, or use Export result for a whole search.`);
  fresh.forEach(id => all.set(id, null)); save(all);
  const before = ids.length - fresh.length;
  toast(!fresh.length ? (ids.length === 1 ? 'This device is already in the basket.' : 'These devices are already in the basket.') : `${plural(fresh.length, 'device')} added to the basket.${before ? ` ${before} ${before === 1 ? 'was' : 'were'} there already.` : ''}`);
}

/** Adds one version of a file. What the basket has of the device already stays in it. */
export function addVersion(id, lines, revisionId) {
  const all = load(), now = lines.map(l => l.currentId);
  const had = all.has(id) ? all.get(id) ?? now : [];
  if (had.includes(revisionId)) return toast('This version is already in the basket.');
  if (!all.has(id) && all.size >= MOST) throw new Error(`The basket holds up to ${MOST} devices. Export these first.`);
  all.set(id, [...had, revisionId]); save(all);
  toast(had.length ? `Added to the basket, which has ${had.length + 1} versions of this device now.` : 'This version was added to the basket.');
}

export async function basket() {
  const all = load();
  const devices = all.size ? await api('POST', '/export/basket', { deviceIds: [...all.keys()] }) : [];
  let gone = 0;
  const found = new Map(devices.map(x => [x.device.id, x]));
  for (const [id, chosen] of all) {
    const there = found.get(id)?.lines.flatMap(l => l.revisions.map(r => r.id));
    const left = chosen?.filter(r => there?.includes(r));
    if (!there || left?.length === 0) { all.delete(id); gone++; } else if (left && left.length < chosen.length) { all.set(id, left); gone++; }
  }
  if (gone) save(all);
  const shown = devices.filter(x => all.has(x.device.id));

  async function choose({ device, lines }) {
    const tree = versionTree(lines, all.get(device.id) ?? lines.map(l => l.currentId));
    const ids = await dialog({ title: 'Choose versions', action: 'Save', body: [h('p', null, deviceName(device)), tree], submit: async (_, form) => tickedVersions(form) });
    if (!ids) return;
    const now = lines.map(l => l.currentId);
    // The current files again, so later ones take their place as for a device that was just added.
    all.set(device.id, ids.length === now.length && now.every(r => ids.includes(r)) ? null : ids); save(all); refresh();
  }
  const versions = ({ device, lines }) => lines.flatMap(l => l.revisions.filter(r => all.get(device.id)?.includes(r.id) ?? r.id === l.currentId).map(r => h('div', { class: 'small' },
    [lines.length > 1 && [l.variant, language(l.language)].filter(Boolean).join(', '), r.origin !== 'modified' && vendorVersion(r.sourceVersion), r.origin === 'modified' && `${r.communityVersion ? 'Community v' + r.communityVersion : 'Edited'} from ${r.sourceVersion ?? 'an unknown version'}`].filter(Boolean).join(': '), r.id === l.currentId && [' ', h('span', { class: 'tag current' }, 'Current')])));
  const row = x => h('tr', null, h('td', { class: 'name' }, h('a', { class: 'device-name', href: '#/device/' + x.device.id }, deviceName(x.device)), h('span', { class: 'small muted' }, x.device.vendor ?? 'Unknown vendor')),
    h('td', { class: 'tight' }, pill(x.device.format)), h('td', { class: 'line' }, versions(x)),
    h('td', { class: 'tight' }, h('div', { class: 'row end keep' }, x.lines.flatMap(l => l.revisions).length > 1 && button('Versions', () => choose(x), { title: 'Choose which versions to export' }), iconButton(`Take ${deviceName(x.device)} out of the basket`, 'close', () => { all.delete(x.device.id); save(all); refresh(); }))));

  return h('div', { class: 'page' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Export basket'),
      shown.length > 0 && [button('Empty the basket', async () => { if (await confirm('Empty the basket?', 'The devices stay in the library.', 'Empty', false)) { save(new Map()); refresh(); } }),
        button('Export', () => exportDialog([...all.keys()], null, all.size, new Map(all)), { icon: 'download', kind: 'primary' })]),
    gone > 0 && h('div', { class: 'note' }, 'Something in the basket is not in the library any more, so it was taken out. Check what is left before you export.'),
    shown.length ? h('section', { class: 'panel' }, h('header', null, h('h2', null, plural(shown.length, 'device'))), h('table', { class: 'cardy' }, h('thead', null, h('tr', null, h('th', null, 'Device'), h('th', null, 'Format'), h('th', null, 'Versions'), h('th', null))), h('tbody', null, shown.map(row))))
      : h('div', { class: 'empty panel' }, h('p', null, 'Collect devices here while you look around, then export them together.'), h('p', null, 'Choose Add to basket in the Library, on the page of a device or beside one version of a file.'), h('a', { class: 'button', href: '#/browse' }, icon('browse'), 'Open the library')));
}
