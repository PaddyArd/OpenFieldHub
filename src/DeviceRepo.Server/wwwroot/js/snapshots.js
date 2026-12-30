import { h, get, date, size, plural } from './ui.js';

/** Whether something is wrong that an administrator has to look at. */
export const needsCare = s => s.on && (s.late || !!s.warning);

/** How the nightly snapshots are going, for administrators. They are made and restored on the server computer, not here. */
export async function snapshots() {
  const s = await get('/snapshots');
  const row = (k, v) => h('tr', null, h('td', { class: 'muted' }, k), h('td', null, v));
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Backups')),
    h('p', { class: 'muted' }, 'Snapshots of the library that the server computer makes every night while people keep working.'),
    !s.on ? h('div', { class: 'note warning' }, 'Nightly snapshots are not turned on. The server guide describes how, under "Back up and restore".') : [
      s.late && h('div', { class: 'note error', role: 'alert' }, s.lastGood ? `The last good snapshot is from ${date(s.lastGood)}. ` : 'No snapshot has been made yet. ', s.error ?? 'Nothing says why. Check on the server computer that the container "snapshots" runs.'),
      !s.late && s.error && h('div', { class: 'note warning' }, `The last try on ${date(s.lastTry)} failed. ${s.error} It is tried again every hour.`),
      s.warning && h('div', { class: 'note warning' }, s.warning),
      s.sameDisk && h('div', { class: 'note warning' }, 'The snapshots are on the same disk as the library, so they are lost with it. Set SNAPSHOT_FOLDER on the server to a folder on another disk.'),
      s.lastGood && h('section', { class: 'panel list' }, h('table', null, h('tbody', null, row('Last snapshot', date(s.lastGood)), row('Holds', `${plural(s.files, 'file')}, ${size(s.bytes)}`), row('Kept', `${plural(s.count, 'snapshot')}, the oldest from ${date(s.oldest)}`)))),
      h('p', { class: 'muted' }, 'To go back to a snapshot, follow the server guide under "Restore a snapshot". For something that was deleted in the last weeks, look in the ', h('a', { href: '#/recycled' }, 'Recycle bin'), ' first.')]);
}
