import { h, versionTree, tickedVersions, supporting, check, icon, button, iconButton, get, api, dialog, confirm, field, select, date, size, plural, deviceName, community, block, toast, fileInput, files, download, pill } from './ui.js';
import { navigate, refresh, state } from './main.js';
import { versionPanel, saveVersion, askToDelete, requestNotes } from './versions.js';
import { firmwareTag, trustBadge, trustLabel } from './trust.js';

const access = { private: ['Private', 'Only you and administrators'], view: ['Shared, view only', 'Everyone with access to this server can open, copy and export it'], edit: ['Shared', 'Everyone with access to this server can change it'] };
const accessTag = p => h('span', { class: 'tag' + (p.access === 'private' ? '' : ' ok'), title: access[p.access][1] }, access[p.access][0]);
const form = (p = {}) => [field('Name', 'name', p.name, { required: true, maxLength: 200 }), h('div', { class: 'two' }, field('Project number', 'number', p.number), field('Customer', 'customer', p.customer)), h('div', { class: 'two' }, field('Site', 'site', p.site), field('Process / plant area', 'area', p.area)), field('PLC name / ID', 'plc', p.plc), field('Description', 'description', p.description, { rows: 3 })];
/** Nobody else sees a project in a demo, so there is nothing to choose. */
const accessField = value => !state.demo && select('Who can use it', 'access', Object.entries(access).map(([k, [, text]]) => [k, text]), value ?? 'private');

export async function projects(params) {
  const [list, asked] = await Promise.all([get('/projects'), get('/deletion-requests')]);
  const input = fileInput(false, async ([file]) => { try { const p = await api('POST', '/projects/import', files('file', [file])); toast(`${p.name} was imported.`); navigate('project/' + p.id); } catch (e) { toast(e.message, true); } }, '.zip');
  const plc = fileInput(false, async ([file]) => { try { toast(`Reading ${file.name}`); const p = await fromPlc(file); if (p) navigate('project/' + p.id); } catch (e) { toast(e.message, true); } });
  const grid = h('div', { class: 'cards' });
  const show = text => { grid.replaceChildren(...list.filter(x => [x.project.name, x.project.number, x.project.customer, x.project.site, x.project.area, x.project.plc, x.project.description, x.project.owner].join(' ').toLowerCase().includes(text.toLowerCase())).map(card)); };
  show('');
  return h('div', { class: 'page' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Projects'), h('div', { class: 'search' }, icon('search'), h('input', { type: 'search', placeholder: 'Search projects', 'aria-label': 'Search projects', oninput: e => show(e.target.value) })), !state.demo && [input, plc, button('Import package', () => input.click(), { icon: 'upload' }), button('From PLC file', () => plc.click(), { icon: 'project', title: 'Finds the devices in a Logix, TIA Portal, SIMATIC Manager, Mitsubishi or Omron file, and their device files in the library' })], button('New project', async () => { const p = await create(); if (p) navigate('project/' + p.id); }, { icon: 'add', kind: 'primary' })),
    requestNotes(asked),
    list.length ? grid : h('div', { class: 'empty panel' }, h('p', null, 'A project keeps the exact device files used on a job, so you can open or export the same set later.'), h('p', null, 'Create one here, or select devices in the Library and add them to a project.')));
}
const card = ({ project: p, fileCount, newerCount, choiceCount, version }) => h('a', { class: 'card', href: '#/project/' + p.id }, h('div', { class: 'row' }, h('h2', { class: 'grow' }, p.name), accessTag(p)), h('div', { class: 'muted small' }, [p.number, p.customer, p.site, p.area].filter(Boolean).join(' · ') || ' '), h('div', { class: 'row small' }, h('span', null, plural(fileCount, 'file')), version && h('span', { class: 'tag' }, 'Version ' + version), newerCount > 0 && h('span', { class: 'tag warn' }, plural(newerCount, 'newer revision')), choiceCount > 0 && h('span', { class: 'tag bad' }, plural(choiceCount, 'file') + ' to choose')), h('div', { class: 'muted small' }, `${p.owner ?? 'No owner'}, changed ${date(p.updatedAt)}`));
const create = () => dialog({ title: 'New project', action: 'Create', body: [...form(), accessField()], submit: v => api('POST', '/projects', v) });

/** Shows the devices in a PLC project, and makes a project from the files that are ticked or chosen. */
async function fromPlc(file) {
  const { kind, name, plc, description, matches, notes } = await api('POST', '/projects/from-plc/read', files('file', [file]));
  const pick = ({ title, options, suggested }, i) => options.length === 1 ? check(options[0].label, 'm' + i, { value: 0, checked: suggested === 0 })
    : options.length > 1 && h('select', { name: 'm' + i, 'aria-label': 'File for ' + title }, h('option', { value: '' }, suggested == null ? 'Choose a file…' : 'None'), options.map((o, n) => h('option', { value: n, selected: n === suggested }, o.label)));
  const row = (m, i) => h('tr', null, h('td', null, h('strong', null, m.title), h('div', { class: 'muted small' }, m.details)),
    h('td', { class: 'small', title: m.uses.join('\n') }, m.uses.slice(0, 4).join(', '), m.uses.length > 4 && ` and ${m.uses.length - 4} more`),
    h('td', null, pick(m, i), m.problem && h('div', { class: 'small muted' }, m.problem)));
  return dialog({
    title: 'New project from ' + file.name, action: 'Create project', big: true,
    body: [h('p', { class: 'muted small' }, `${kind}: ${plural(matches.reduce((n, m) => n + m.uses.length, 0), 'device')} of ${plural(matches.length, 'type')}. The PLC file itself is not kept.`), notes.map(n => h('p', { class: 'muted small' }, n)),
      h('div', { class: 'list panel' }, h('table', null, h('thead', null, h('tr', null, h('th', null, 'Device type'), h('th', null, 'Used by'), h('th', null, 'Device file'))), h('tbody', null, matches.map(row)))), form({ name, plc, description }), accessField()],
    submit: ({ name, number, customer, site, area, plc, description, access, ...picked }) => api('POST', '/projects/from-plc', {
      project: { name, number, customer, site, area, plc, description, access },
      choices: matches.flatMap(({ options, uses }, i) => picked['m' + i] ? [{ ...options[picked['m' + i]], note: uses.join(', ') }] : []),
    }),
  });
}

/** Adds devices or exact revisions to a project that the user picks. */
export async function addToProject(what) {
  const list = (await get('/projects')).filter(p => p.canEdit);
  const order = l => l.language === 'default' ? 0 : l.language === 'en' ? 1 : 2;
  // Like the server, one file of each variant: the one without a language, or else the English one.
  const lines = what.deviceIds?.length !== 1 ? [] : (await get('/devices/' + what.deviceIds[0])).lines;
  const tree = versionTree(lines, Object.values(Object.groupBy(lines, l => l.variant.toLowerCase())).map(g => g.sort((a, b) => order(a) - order(b))[0].currentId));
  let id = list[0]?.project.id;
  if (!list.length && !tree) id = (await create())?.id;
  else {
    const v = await dialog({ title: 'Add to project', action: 'Add', body: [select('Project', 'id', [...list.map(({ project: p }) => [p.id, [p.name, p.number].filter(Boolean).join(', ')]), ['new', 'New project…']], id ?? 'new'), tree, what.deviceIds && h('p', { class: 'muted small' }, tree ? 'The files stay the same until you update them in the project.' : 'The latest vendor version of each device is added, and stays the same until you update it in the project. To choose another version, open the device.')],
      submit: async (x, form) => { if (tree) what = { revisionIds: tickedVersions(form) }; return x.id; } });
    if (!v) return;
    id = v === 'new' ? (await create())?.id : v;
  }
  if (!id) return;
  const { added } = await api('POST', `/projects/${id}/add`, what);
  toast(added ? `${plural(added, 'file')} added to the project.` : 'These files are already in the project.');
}

/** Asks for the firmware in the device, and shows what it is compared with. */
async function installed(id, f) {
  const { stated, typed } = f.trust.firmware;
  if (await dialog({ title: 'Installed firmware', body: [h('p', { class: 'mono' }, f.item.fileName), field('Firmware in the device, for example V2.1', 'installed', f.item.installed, { maxLength: 200 }),
    h('p', { class: 'muted small' }, typed ? `Typed in for this file: ${typed}.` : stated ? `The file states ${stated}.` : 'Nothing says yet which firmware this file is for.', ' To enter a range, open the device and choose Fits.')],
    submit: v => api('POST', `/projects/${id}/items/${f.item.id}/firmware`, v) })) refresh();
}

export async function project(params, id) {
  const [detail, versions] = await Promise.all([get('/projects/' + id), get(`/projects/${id}/versions`)]);
  const { project: p, files: items, canEdit, isOwner, mayDelete, version, isSaved, request } = detail;
  const doubtful = ['broken', 'unverified', 'draft'].map(s => [s, items.filter(f => f.trust?.state === s).length]).filter(([, n]) => n);
  const misfits = items.filter(f => f.firmware?.state === 'out').length;
  const newer = items.filter(f => f.newer), edited = newer.filter(f => f.revision?.origin === 'modified').length, picked = new Set();
  const remove = button('Remove', async () => { await api('POST', `/projects/${id}/remove`, { itemIds: [...picked] }); refresh(); }, { icon: 'trash', kind: 'danger', disabled: true });
  const input = fileInput(true, async list => { try { await api('POST', `/projects/${id}/files`, files('files', list)); refresh(); } catch (e) { toast(e.message, true); } });
  const groups = Object.values(Object.groupBy(items.filter(f => f.choiceGroup), f => f.choiceGroup));
  const row = f => h('tr', null, canEdit && h('td', { class: 'tight' }, h('input', { type: 'checkbox', 'aria-label': 'Select ' + f.item.fileName, onchange: e => { e.target.checked ? picked.add(f.item.id) : picked.delete(f.item.id); remove.disabled = !picked.size; } })),
    h('td', { class: 'name' }, f.device ? [h('a', { class: 'device-name', href: '#/device/' + f.device.id }, deviceName(f.device)), h('span', { class: 'small muted' }, f.device.vendor)] : h('span', { class: 'muted' }, 'Made for this project')), h('td', { class: 'tight' }, f.device && pill(f.device.format)), h('td', { class: 'line' }, h('a', { class: 'mono pre', href: `api/projects/${id}/items/${f.item.id}/file`, title: 'Download' }, f.item.fileName)),
    h('td', { class: 'small' }, f.revision ? [f.revision.vendorRevision, community(f.revision), date(f.revision.createdAt)].filter(Boolean).join(', ') : size(f.item.size), ' ', f.revision?.origin === 'modified' && h('span', { class: 'tag' }, 'Edited')), h('td', { class: 'tight' }, f.trust && trustBadge(f.trust.state)),
    h('td', null, f.device && h('div', { class: 'row nowrap' }, firmwareTag(f), canEdit && iconButton(f.item.installed ? 'Change the installed firmware' : 'Enter the installed firmware', 'edit', () => installed(id, f)))),
    h('td', { class: 'hide-s' }, h('div', { class: 'row' }, h('span', { class: 'pre' }, f.item.note), canEdit && iconButton(f.item.note ? 'Edit note' : 'Add a note', 'edit', async () => { if (await dialog({ title: 'Note', body: field('For example the station or cabinet', 'notes', f.item.note, { rows: 2 }), submit: v => api('POST', `/projects/${id}/items/${f.item.id}/note`, v) })) refresh(); }))),
    h('td', { class: 'tight' }, f.newer && [h('a', { class: 'small', href: `#/compare?left=${f.item.revisionId}&right=${f.newer.id}` }, 'What changed'), ' ', canEdit && button('Update', async () => { await api('POST', `/projects/${id}/update`, { itemIds: [f.item.id] }); refresh(); })]));

  return h('div', { class: 'page' },
    h('div', { class: 'head' }, h('a', { class: 'button plain icon', href: '#/projects', 'aria-label': 'Back', title: 'Back to projects' }, icon('back')), h('h1', null, p.name), accessTag(p), version && h('span', { class: 'tag' + (isSaved ? ' ok' : ' warn'), title: isSaved ? 'Nothing has changed since this version was saved' : 'The project has changed since this version was saved' }, `Version ${version}${isSaved ? '' : ', changed since'}`), h('div', { class: 'grow' }),
      canEdit && button('Save version', () => saveVersion(detail), { icon: 'document' }),
      isOwner && !state.demo && button('Share', async () => { if (await dialog({ title: 'Share this project', body: [accessField(p.access), h('p', { class: 'muted small' }, 'Once a project was shared, only an administrator can delete it. For someone without access to this server, export the project and send them the package.')], submit: v => api('PATCH', '/projects/' + id, v) })) refresh(); }, { icon: 'share' }),
      canEdit && button('Edit', async () => { if (await dialog({ title: 'Edit project', body: form(p), submit: v => api('PATCH', '/projects/' + id, v) })) refresh(); }, { icon: 'edit' }), button('Copy', async () => { const c = await dialog({ title: 'Copy this project', action: 'Copy', body: field('Name of the copy', 'name', p.name + ' (copy)', { required: true }), submit: v => api('POST', `/projects/${id}/copy`, v) }); if (c) navigate('project/' + c.id); }, { icon: 'copy' }),
      button('Export', async () => { const extras = await get(`/projects/${id}/supporting`); return dialog({ title: 'Export this project', action: 'Export', body: [select('Folders', 'flat', [['', 'One folder per vendor and device'], ['1', 'All files in one folder, for import into an engineering tool']], ''), supporting(extras), h('p', { class: 'muted small' }, 'The zip can be opened by anyone, and another OpenFieldHub can import it as a project.')], submit: v => download(`/projects/${id}/export`, { flat: !!v.flat, pictures: !!v.pictures, documents: !!v.documents }) }); }, { icon: 'download', kind: 'primary', disabled: !items.length }),
      mayDelete && iconButton('Delete this project', 'trash', async () => { if (await confirm('Delete this project?', `${p.name} will be gone${p.access === 'private' ? '' : ' for everyone it is shared with'}. The device files stay in the library. You can restore the project from the recycle bin.`, 'Delete')) { await api('DELETE', '/projects/' + id); navigate('projects'); } }),
      !mayDelete && !request && button('Ask to delete', () => askToDelete(p), { icon: 'trash' })),
    request && requestNotes([request], true),
    block([['Project number', p.number, 'mono'], ['Customer', p.customer], ['Site', p.site], ['Process / plant area', p.area], ['PLC name / ID', p.plc], ['Owner', p.owner], ['Changed', `${date(p.updatedAt)}${p.updatedBy ? ', ' + p.updatedBy : ''}`, 'wide'], p.description && ['Description', h('span', { class: 'pre' }, p.description), 'wide']], 'three'),
    groups.map(g => h('div', { class: 'note error col' }, h('strong', null, `${deviceName(g[0].device)}: two people moved this file to different revisions. Which one belongs in the project?`), g.map(f => h('div', { class: 'row' }, h('span', { class: 'mono' }, f.item.fileName), h('span', { class: 'grow small' }, [f.revision?.notes, f.revision && date(f.revision.createdAt), 'chosen by ' + (f.item.addedBy ?? 'unknown')].filter(Boolean).join(' · ')), canEdit && button('Keep this one', async () => { await api('POST', `/projects/${id}/items/${f.item.id}/choose`); refresh(); }))), h('div', { class: 'row' }, h('a', { href: `#/compare?left=${g[0].item.revisionId}&right=${g[1].item.revisionId}` }, 'Compare them'), canEdit && button('Keep both', async () => { await api('POST', `/projects/${id}/items/${g[0].item.id}/choose?keepAll=true`); refresh(); }, { kind: 'plain' })))),
    doubtful.length > 0 && h('div', { class: 'note ' + (doubtful[0][0] === 'broken' ? 'error' : 'warning') }, `Check these files before you use them on a machine: ${doubtful.map(([s, n]) => `${n} ${trustLabel(s)}`).join(', ')}.`),
    misfits > 0 && h('div', { class: 'note error' }, `The installed firmware of ${plural(misfits, 'device')} is outside the range that the file is for. Use another revision of the file, or check the firmware.`),
    newer.length > 0 && h('div', { class: 'note warning row' }, h('span', { class: 'grow' }, `The library has newer revisions of ${plural(newer.length, 'file')}. The project keeps its own until you update.${edited && canEdit ? ` Update all leaves out ${plural(edited, 'community variant')}. Look at What changed and update those one by one.` : ''}`), canEdit && newer.length > edited && button('Update all', async () => { await api('POST', `/projects/${id}/update`, {}); refresh(); }, { icon: 'update' })),
    h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, plural(items.length, 'file')), canEdit && [remove, !state.demo && [input, button('Add a project file', () => input.click(), { icon: 'upload', title: 'A file only this project needs, such as a combined link GSD. It does not go into the library.' })], h('a', { class: 'button', href: '#/browse' }, icon('add'), 'Add from library')]),
      items.length ? h('div', { class: 'list' }, h('table', { class: 'cardy' }, h('thead', null, h('tr', null, canEdit && h('th', { class: 'tight' }), h('th', null, 'Device'), h('th', null, 'Format'), h('th', null, 'File'), h('th', null, 'Revision'), h('th', null, 'Source'), h('th', null, 'Installed firmware'), h('th', { class: 'hide-s' }, 'Note'), h('th'))), h('tbody', null, items.map(row)))) : h('div', { class: 'empty' }, 'Select devices in the Library, then choose Add to project.')),
    versionPanel(detail, versions));
}
