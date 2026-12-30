import { h, fill, icon, button, get, api, dialog, field, date, plural, toast } from './ui.js';
import { refresh, state } from './main.js';

const kinds = { device: 'Device', revision: 'Revision', picture: 'Picture', document: 'Manual or document', project: 'Project', version: 'Project version', file: 'Device file' };
const left = until => { const days = Math.ceil((new Date(until) - Date.now()) / 864e5); return days > 1 ? `${days} days` : days === 1 ? 'Less than a day' : 'Soon'; };

/** What was deleted: one's own deletions, and for administrators everything. */
export async function recycled() {
  const { days, items } = await get('/recycled');
  const admin = state.user.isAdmin;
  const change = async () => { if (await dialog({ title: 'How long can deleted files be restored?', body: [field('Days, from 1 to 3650', 'days', days, { type: 'number', min: 1, max: 3650, required: true }), h('p', { class: 'muted small' }, 'This also counts for what is in the recycle bin now. After a shorter time, older things in it are removed for good within a day.')], submit: v => api('PATCH', '/settings', { recycleDays: Number(v.days) }) })) refresh(); };
  const restore = async i => { await api('POST', `/recycled/${i.id}/restore`); toast(`${i.name} was restored.`); refresh(); };
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Recycle bin'), admin && button('Change the time', change, { icon: 'edit' })),
    h('p', { class: 'muted' }, `${admin ? 'Everything that was deleted, by anyone.' : 'What you deleted. An administrator can also restore what others deleted.'} After ${plural(days, 'day')} it is removed for good.`),
    h('section', { class: 'panel list' }, !items.length ? h('div', { class: 'empty' }, 'The recycle bin is empty.')
      : h('table', null, h('thead', null, h('tr', null, ['Name', 'Type', 'Device', admin && 'Deleted by', 'Deleted', 'Time left', ''].filter(t => t !== false).map(t => h('th', null, t)))), h('tbody', null, items.map(i => h('tr', null, h('td', null, i.name), h('td', { class: 'tight' }, kinds[i.kind]),
        h('td', { class: 'muted' }, i.kind !== 'device' && i.device), admin && h('td', null, i.deletedBy ?? h('span', { class: 'muted' }, i.kind === 'version' ? 'The server, over the limit' : 'Not known')), h('td', { class: 'muted small' }, date(i.deletedAt)), h('td', { class: 'muted small' }, left(i.until)), h('td', { class: 'tight' }, button('Restore', () => restore(i)))))))));
}

const PAGE = 100;
/** Who added, deleted and restored what, and what administrators changed. */
export async function audit() {
  const body = h('tbody'), more = h('div');
  let last = null;
  // The files of a batch open below its entry.
  const list = async (e, line, name) => {
    if (line.nextSibling?.classList.contains('files')) { line.nextSibling.remove(); name.setAttribute('aria-expanded', 'false'); return; }
    name.disabled = true;
    try {
      const files = await get(`/audit/${e.number}/files`);
      line.after(h('tr', { class: 'files' }, h('td', { colSpan: 6 }, h('ul', null, files.map(f => h('li', null, h('a', { href: '#/device/' + f.deviceId }, h('span', { class: 'mono' }, f.name)), h('span', { class: 'muted' }, ` ${f.device}`), f.restored && h('span', { class: 'tag ok' }, 'Restored')))))));
      name.setAttribute('aria-expanded', 'true');
    } catch (x) { toast(x.message, true); }
    name.disabled = false;
  };
  const name = e => { if (e.files < 2) return e.name; const b = button(e.name, () => list(e, b.closest('tr'), b), { kind: 'plain' }); b.setAttribute('aria-expanded', 'false'); return b; };
  const row = e => h('tr', null, h('td', { class: 'tight muted small' }, date(e.at)), h('td', null, e.user ?? h('span', { class: 'muted' }, 'The server')), h('td', { class: 'tight' }, h('span', { class: 'tag ' + ({ deleted: 'warn', removed: 'bad', restored: 'ok', added: 'ok' }[e.action] ?? '') }, e.action === 'removed' ? 'Removed for good' : e.action[0].toUpperCase() + e.action.slice(1))),
    h('td', { class: 'tight' }, kinds[e.kind]), h('td', null, name(e)), h('td', { class: 'muted small' }, e.via));
  const load = async () => {
    const list = await get(`/audit?limit=${PAGE}${last ? '&before=' + last : ''}`);
    body.append(...list.map(row)); last = list.at(-1)?.number ?? last; fill(more, list.length === PAGE && h('div', { class: 'empty' }, button('Show older entries', load)));
  };
  await load();
  return h('div', { class: 'page' }, h('div', { class: 'head' }, h('h1', null, 'Audit trail')), h('p', { class: 'muted' }, 'New device files and public projects, everything that was deleted, restored or removed for good, saved versions of shared projects, requests to delete a project, where files come from and what they fit, and changes to users and settings. Files that were added together have one entry.'),
    h('section', { class: 'panel list' }, body.children.length ? h('table', null, h('thead', null, h('tr', null, ['Time', 'Who', 'What', 'Type', 'Name', 'From'].map(t => h('th', null, t)))), body) : h('div', { class: 'empty' }, 'Nothing has been recorded yet.'), more));
}
