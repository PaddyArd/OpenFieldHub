import { h, supporting, check, button, iconButton, get, api, dialog, confirm, field, select, date, plural, deviceName, community, block, toast, download } from './ui.js';
import { navigate, refresh, state, lookForRequests } from './main.js';
import { firmwareTag } from './trust.js';

/** Keeps the project as it is now, with a comment. */
export async function saveVersion({ project: p, version, isSaved }) {
  const [major, minor] = (version ?? '0.0').split('.').map(Number);
  const r = await dialog({
    title: 'Save a version', action: 'Save version',
    body: [version ? select('Number', 'major', [['', 'Minor update'], ['1', 'Major update']], isSaved ? '1' : '')
      : h('p', null, 'This is the first version, so it gets the number 1.0.'),
    field('Comment', 'comment', '', { rows: 3, maxLength: 1000, placeholder: 'For example what was changed, or what this version is for' }),
    version && h('p', { class: 'muted small' }, `The latest version is ${version}. A minor update makes it ${major}.${minor + 1}, a major one ${major + 1}.0, or the next free number.${isSaved ? ' Nothing has changed since then, so only a major update can be saved.' : ''}`)],
    submit: v => api('POST', `/projects/${p.id}/versions`, { major: !!v.major, comment: v.comment }),
  });
  if (r) { toast(`Version ${r.number} was saved.`); refresh(); }
}

const changes = (list, most = 3) => [list.slice(0, most).map(c => h('div', null, c)), list.length > most && h('div', { class: 'muted' }, `and ${list.length - most} more`)];

export function versionPanel(detail, versions) {
  const { project: p, canEdit, isSaved } = detail, admin = state.user.isAdmin, url = v => `/projects/${p.id}/versions/${v.id}`;
  const show = async v => { const d = await get(url(v)); return dialog({ title: `${p.name}, version ${v.number}`, big: true, body: [
    v.comment && h('p', { class: 'pre' }, v.comment),
    block([['Name', d.project.name], ['Project number', d.project.number, 'mono'], ['Customer', d.project.customer], ['Site', d.project.site], ['Process / plant area', d.project.area], ['PLC name / ID', d.project.plc], ['Saved', [date(v.createdAt), v.createdBy].filter(Boolean).join(', '), 'wide'], d.project.description && ['Description', h('span', { class: 'pre' }, d.project.description), 'wide']], 'three'),
    v.changes.length > 0 && h('div', { class: 'note' }, h('strong', null, 'Changed since the version before'), changes(v.changes, 50)),
    h('div', { class: 'list panel' }, d.files.length ? h('table', null, h('thead', null, h('tr', null, ['Vendor', 'Device', 'File', 'Revision', 'Installed firmware', 'Note'].map(t => h('th', null, t)))), h('tbody', null, d.files.map(f => h('tr', null, h('td', null, f.device?.vendor ?? h('span', { class: 'muted' }, 'Made for this project')), h('td', null, f.device && deviceName(f.device)), h('td', { class: 'mono' }, f.item.fileName), h('td', { class: 'small' }, [f.revision?.vendorRevision, community(f.revision)].filter(Boolean).join(', ')), h('td', null, firmwareTag(f)), h('td', { class: 'small pre' }, f.item.note))))) : h('div', { class: 'empty' }, 'This version has no files.'))] }); };
  const restore = async v => {
    const done = await dialog({ title: `Restore version ${v.number}?`, action: 'Restore', body: [h('p', null, `The details and files of the project become those of version ${v.number}. Who can use it stays the same, and no version is lost.`),
      !isSaved && check('Save the project as it is now as a version first', 'saveFirst', { checked: true })], submit: x => api('POST', url(v) + '/restore', { saveFirst: !!x.saveFirst }).then(() => true) });
    if (done) { toast(`Version ${v.number} was restored.`); refresh(); }
  };
  const save = async v => { const extras = await get(`/projects/${p.id}/supporting`); return dialog({ title: `Export version ${v.number}`, action: 'Export', body: [select('Folders', 'flat', [['', 'One folder per vendor and device'], ['1', 'All files in one folder, for import into an engineering tool']], ''), supporting(extras)], submit: x => download(url(v) + '/export', { flat: !!x.flat, pictures: !!x.pictures, documents: !!x.documents }) }); };
  const remove = async v => { if (await confirm(`Delete version ${v.number}?`, 'It goes to the recycle bin, and is removed for good after the time that is set there. The project itself stays as it is.', 'Delete')) { await api('DELETE', url(v)); refresh(); } };
  const row = v => h('tr', null, h('td', { class: 'tight mono' }, v.number), h('td', { class: 'pre' }, v.comment), h('td', { class: 'small hide-s' }, changes(v.changes)), h('td', { class: 'muted small' }, date(v.createdAt), v.createdBy && ', ' + v.createdBy), h('td', { class: 'tight muted small hide-s' }, plural(v.fileCount, 'file')),
    h('td', { class: 'tight' }, button('View', () => show(v), { kind: 'plain' }), canEdit && button('Restore', () => restore(v), { kind: 'plain' }), v.fileCount > 0 && iconButton(`Export version ${v.number}`, 'download', () => save(v)), admin && iconButton(`Delete version ${v.number}`, 'trash', () => remove(v))));
  return h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Versions'), canEdit && button('Save version', () => saveVersion(detail), { icon: 'add' })),
    versions.length ? h('div', { class: 'list' }, h('table', null, h('thead', null, h('tr', null, h('th', { class: 'tight' }, 'Version'), h('th', null, 'Comment'), h('th', { class: 'hide-s' }, 'Changes'), h('th', null, 'Saved'), h('th', { class: 'hide-s' }, 'Files'), h('th'))), h('tbody', null, versions.map(row))))
      : h('div', { class: 'empty' }, 'No version has been saved yet. A version keeps the project as it is at that moment, so that you can go back to it or export it later.'));
}

// ---------------------------------------------------------------- requests to delete a shared project

export async function askToDelete(p) {
  const done = await dialog({ title: 'Ask to delete this project', action: 'Send request', body: [h('p', null, `${p.name} ${p.access === 'private' ? 'was' : 'is'} shared with others, so an administrator decides. You will see the answer under Projects.`), field('Reason', 'reason', '', { rows: 3, maxLength: 1000 })], submit: v => api('POST', `/projects/${p.id}/deletion-request`, v).then(() => true) });
  if (done) { toast('The administrators were asked.'); refresh(); }
}

async function decide(r, remove) {
  const done = await dialog({ title: remove ? 'Delete this project?' : 'Keep this project?', action: remove ? 'Delete project' : 'Refuse request', danger: remove,
    body: [h('p', null, remove ? `${r.project} will be gone for everyone. It can be restored from the recycle bin.` : `${r.project} stays, and ${r.user} is told.`), field(`Answer to ${r.user}`, 'answer', '', { rows: 2, maxLength: 1000 })],
    submit: v => api('POST', `/deletion-requests/${r.id}/decide`, { delete: remove, answer: v.answer }).then(() => true) });
  if (!done) return;
  lookForRequests(); toast(remove ? `${r.project} was deleted.` : 'The request was refused.');
  if (remove && location.hash.startsWith('#/project/')) navigate('projects'); else refresh();
}

/** What others want from an administrator, and what became of one's own requests. */
export const requestNotes = (list, here = false) => list.map(r => {
  const mine = r.user === state.user.userName, open = r.state === 'open';
  const name = here || r.state === 'deleted' ? r.project : h('a', { href: '#/project/' + r.projectId }, r.project);
  const dismiss = async () => { await api('DELETE', '/deletion-requests/' + r.id); refresh(); };
  return h('div', { class: 'note row ' + (open ? 'warning' : '') }, h('div', { class: 'grow' }, h('div', null, open ? [mine ? 'You' : r.user, ' asked to delete ', name, mine ? '. An administrator has not decided yet.' : '.'] : [name, r.state === 'deleted' ? ' was deleted, as you asked.' : ' stays. Your request was refused', r.state === 'refused' && r.decidedBy && ` by ${r.decidedBy}`, r.state === 'refused' && '.']),
    (open ? r.reason : r.answer) && h('div', { class: 'pre' }, open ? r.reason : r.answer), h('div', { class: 'muted small' }, date(open ? r.at : r.decidedAt))),
  open && state.user.isAdmin && [button('Refuse', () => decide(r, false)), button('Delete project', () => decide(r, true), { icon: 'trash', kind: 'danger' })],
  mine && button(open ? 'Take back' : 'OK', dismiss));
});

export async function requests() {
  const list = (await get('/deletion-requests')).filter(r => r.state === 'open');
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', null, 'Requests')), h('p', { class: 'muted' }, 'Only administrators delete projects that are or were shared. Everyone else asks here, also the owner.'),
    list.length ? requestNotes(list) : h('section', { class: 'panel' }, h('div', { class: 'empty' }, 'Nobody is waiting for a decision.')));
}
