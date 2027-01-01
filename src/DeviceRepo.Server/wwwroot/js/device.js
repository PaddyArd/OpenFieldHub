import { h, fill, icon, button, iconButton, get, api, dialog, confirm, field, select, language, date, size, plural, deviceName, community, communityChoice, vendorVersion, block, toast, fileInput, files, dropZone, check, download, pill } from './ui.js';
import { navigate, refresh, state } from './main.js';
import { addDevices, addVersion } from './basket.js';
import { addToProject } from './projects.js';
import { exportDialog } from './browse.js';
import { markdown } from './reader.js';
import { editNotes } from './notes.js';
import { trustBadge, trustDetails, setTrust, setCompatibility } from './trust.js';
import { rating } from './submissions.js';

const origin = r => r.origin === 'modified' && h('span', { class: 'tag' }, r.communityVersion ? 'Community v' + r.communityVersion : 'Edited');

export async function device(params, id) {
  const detail = await get('/devices/' + id);
  const { device: d, lines, pictures, documents, notes, trust, ratings } = detail;
  const { edits, adds, projects } = state;
  // A link is a document with an address in place of a file.
  const links = documents.filter(a => a.url), stored = documents.filter(a => !a.url);
  const zone = (el, take) => adds ? dropZone(el, take) : el;
  if (params.has('view')) return fileView(d, lines, params);
  const formats = (await get('/facets')).formats;
  const compareFrom = new Set();
  const compareButton = button('Compare selected', () => { const [a, b] = lines.flatMap(l => l.revisions).filter(r => compareFrom.has(r.id)).sort((x, y) => x.createdAt.localeCompare(y.createdAt)); navigate(`compare?left=${a.id}&right=${b.id}`); }, { icon: 'compare', hidden: true });

  const line = l => h('section', { class: 'panel' },
    h('header', null, h('h2', null, l.variant || 'File'), h('span', { class: 'tag' }, language(l.language)), l.conflict && h('span', { class: 'tag bad' }, 'Conflict'), h('span', { class: 'muted small' }, plural(l.revisions.length, 'revision')), h('div', { class: 'grow' }),
      adds && uploadRevision(l)),
    l.conflict && edits && h('div', { class: 'note error' }, 'Two people changed the same version at the same time. Compare the versions, then choose the one to keep. The other stays in the history.'),
    versions(l).map(({ source, files, edits: variants }) => h('div', { class: 'ver' }, h('div', { class: 'row' }, h('h3', null, vendorVersion(source)), !files.length && h('span', { class: 'muted small' }, 'The vendor\'s file is not in the library')),
      files.map(r => entry(l, r)), variants.length > 0 && h('div', { class: 'variants' }, h('h4', null, 'Community variants'), variants.map(r => entry(l, r))))));

  const entry = (l, r) => h('div', { class: 'rev' + (r.id === l.currentId ? ' cur' : '') }, h('span', { class: 'dot' }),
      h('div', null, h('div', { class: 'row' }, h('label', { class: 'check' }, h('input', { type: 'checkbox', 'aria-label': 'Select for comparison', onchange: e => { e.target.checked ? compareFrom.add(r.id) : compareFrom.delete(r.id); compareButton.hidden = compareFrom.size !== 2; } }), h('span', { class: 'mono' }, r.fileName)),
        r.id === l.currentId && !(l.conflict && l.headIds.includes(r.id)) && h('span', { class: 'tag current' }, 'Current'), l.conflict && l.headIds.includes(r.id) && h('span', { class: 'tag bad' }, 'Choose'), origin(r), trustBadge(trust[r.id].state)),
        h('div', { class: 'small muted' }, [r.vendorRevision && 'Revision ' + r.vendorRevision, r.fileDate, size(r.size), date(r.createdAt), r.author].filter(Boolean).join(' · ')), r.notes && h('div', { class: 'pre' }, r.notes), r.warning && h('div', { class: 'small muted' }, r.warning), trustDetails(trust[r.id]), rating(r, ratings[r.id])),
      h('div', { class: 'acts' }, edits && l.conflict && l.headIds.includes(r.id) && button('Keep this one', async () => { await api('POST', `/revisions/${r.id}/resolve`, {}); refresh(); }, { kind: 'primary' }),
        r.isText && button('View', () => navigate(`device/${id}?view=${r.id}`), { kind: 'plain' }), edits && r.isText && button('Edit', () => navigate(`device/${id}?view=${r.id}&edit=1`), { kind: 'plain' }),
        edits && button('Source', async () => { if (await setTrust({ revisionIds: [r.id] }, trust[r.id].state, trust[r.id].note)) refresh(); }, { kind: 'plain', title: 'Say where this file comes from' }), edits && button('Fits', async () => { if (await setCompatibility(r, trust[r.id])) refresh(); }, { kind: 'plain', title: 'Enter the bus revision and firmware that this file is for' }),
        button('Download', () => downloadRevision(r, detail), { kind: 'plain' }), button('Add to basket', () => addVersion(id, lines, r.id), { kind: 'plain', title: 'Collect this version, to export it together with others' }), projects && button('Add to project', () => addToProject({ revisionIds: [r.id] }), { kind: 'plain' }),
        edits && r.origin === 'modified' && !l.endIds.includes(r.id) && !l.conflict && button('Restore', async () => { await api('POST', `/revisions/${r.id}/restore`); toast('Restored as the latest variant of its version.'); refresh(); }, { kind: 'plain' }),
        edits && iconButton('Delete this revision', 'trash', async () => { if (await confirm('Delete this revision?', `${r.fileName} from ${date(r.createdAt)} will leave the history. You can restore it from the recycle bin.`, 'Delete')) { await api('DELETE', '/revisions/' + r.id); refresh(); } })));

  function uploadRevision(l) {
    const input = fileInput(false, async ([file]) => {
      const number = communityChoice(l);
      if (number) number.hidden = true;
      const done = await dialog({ title: 'Add a revision', action: 'Add', body: [h('p', { class: 'mono' }, file.name), field('What changed?', 'notes', '', { rows: 3, required: true }), h('label', { class: 'check' }, h('input', { type: 'checkbox', name: 'modified', onchange: e => { if (number) number.hidden = !e.target.checked; } }), 'This file was changed by us, not released by the vendor'), number],
        submit: async v => { const [r] = await api('POST', '/import', files('files', [file], { deviceId: id, variant: l.variant, notes: v.notes, modified: v.modified ? 'true' : '', major: v.major })); if (r.status === 'Failed' || r.status === 'Duplicate') throw new Error(r.message); return r; } });
      if (done) refresh();
    });
    return h('span', null, input, button('Add revision', () => input.click(), { icon: 'upload' }));
  }

  const addPicture = async list => { await api('POST', `/devices/${id}/pictures`, files('files', list)); refresh(); };
  const pictureInput = fileInput(true, list => addPicture(list).catch(e => toast(e.message, true)), '.bmp,.dib,.png,.jpg,.jpeg,.gif,.webp,.ico');
  const addDocuments = async list => { await api('POST', `/devices/${id}/documents`, files('files', list)); refresh(); };
  const documentInput = fileInput(true, async list => {
    if (list.length > 1) return addDocuments(list).catch(e => toast(e.message, true));
    if (await dialog({ title: 'Add a document', action: 'Add', body: [h('p', { class: 'mono' }, list[0].name), field('Title, for example "User manual, English"', 'title')], submit: v => api('POST', `/devices/${id}/documents`, files('files', list, v)) })) refresh();
  });
  const documentRow = a => h('div', { class: 'docrow' }, icon(a.url ? 'link' : 'document'), h('div', { class: 'grow' },
    a.url ? h('a', { href: a.url, target: '_blank', rel: 'noopener noreferrer' }, a.caption ?? a.url) : h('a', { href: '#/read/' + a.id }, a.caption ?? a.fileName),
    h('div', { class: 'small muted' }, a.url ? 'Link to ' + new URL(a.url).host : [a.caption && a.fileName, size(a.size)].filter(Boolean).join(' · '))),
    a.sha256 && h('a', { class: 'button icon plain', href: `api/attachments/${a.id}/file`, title: 'Download ' + a.fileName, 'aria-label': 'Download ' + a.fileName }, icon('download')),
    edits && iconButton('Remove ' + (a.caption ?? a.url ?? a.fileName), 'close', async () => { if (await confirm(a.url ? 'Remove this link?' : 'Remove this document?', `${a.caption ?? a.url ?? a.fileName} will leave this device, here and on every synced computer. You can restore it from the recycle bin.`, 'Remove')) { await api('DELETE', '/attachments/' + a.id); refresh(); } }));
  const addLink = async () => { if (await dialog({ title: 'Add a link', action: 'Add', body: [field('Web address', 'url', '', { type: 'url', placeholder: 'https://', required: true }), field('Title, for example "Vendor page" or "User manual, English"', 'caption')], submit: v => api('POST', `/devices/${id}/documents/link`, v) })) refresh(); };
  const current = lines[0]?.revisions.find(r => r.id === lines[0].currentId);
  const props = Object.entries(current?.properties ?? {});

  return h('div', { class: 'page' },
    h('div', { class: 'head' }, h('a', { class: 'button plain icon', href: '#/browse', 'aria-label': 'Back', title: 'Back to all devices', onclick: e => { if (history.length > 1) { e.preventDefault(); history.back(); } } }, icon('back')), h('h1', { class: 'grow' }, deviceName(d)), d.deleted && h('span', { class: 'tag bad' }, 'Deleted'), compareButton,
      projects && button('Add to project', () => addToProject({ deviceIds: [id] }), { icon: 'project' }), button('Add to basket', () => addDevices([id]), { icon: 'basket', title: 'Collect devices, and export them together' }), button('Export', () => exportDialog([id]), { icon: 'download' }), edits && button('Edit details', () => edit(d), { icon: 'edit' }),
      edits && (d.deleted ? button('Put back', async () => { await api('POST', `/devices/${id}/restore`); refresh(); }) : iconButton('Delete this device', 'trash', async () => { if (await confirm('Delete this device?', `${deviceName(d)} and its history will leave the library here and on every synced computer. You can restore it from the recycle bin.`, 'Delete')) { await api('DELETE', '/devices/' + id); navigate('browse'); } }))),
    block([['Vendor', d.vendor], ['Vendor number', d.vendorId, 'mono'], ['Ident number', d.ident, 'mono'], ['Format', h('span', { title: formats.find(f => f.code === d.format)?.description }, pill(d.format))], ['Device type', d.category], ['Network', d.network], ['Added', `${date(d.createdAt)}${d.createdBy ? ', ' + d.createdBy : ''}`], ['Changed', `${date(d.updatedAt)}${d.updatedBy ? ', ' + d.updatedBy : ''}`]], 'four'),
    h('div', { class: 'dev' }, h('div', { class: 'col' }, lines.map(line),
      edits && h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Notes'), button(d.notes ? 'Edit notes' : 'Write notes', async () => { if (await editNotes(d)) refresh(); }, { icon: 'edit' })),
        notes.length ? h('article', { class: 'doc notes' }, markdown(notes)) : h('p', { class: 'muted small pad' }, 'No notes yet.'))),
      h('div', { class: 'col' },
        zone(h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Pictures'), adds && [pictureInput, iconButton('Add a picture', 'image', () => pictureInput.click()), iconButton('Link a picture on the web', 'link', async () => { if (await dialog({ title: 'Link a picture', action: 'Link', body: [field('Web address', 'url', '', { type: 'url', placeholder: 'https://', required: true }), field('Caption', 'caption')], submit: v => api('POST', `/devices/${id}/pictures/link`, v) })) refresh(); })]),
          h('div', { class: 'pad' }, h('div', { class: 'pics' }, pictures.map(p => h('div', { class: 'pic', title: p.caption ?? p.fileName }, h('a', { href: p.sha256 ? 'api/blobs/' + p.sha256 : p.url, target: '_blank', rel: 'noopener' }, h('img', { src: p.sha256 ? 'api/blobs/' + p.sha256 : p.url, alt: p.caption ?? p.fileName, referrerPolicy: 'no-referrer' })), edits && iconButton('Remove this picture', 'close', async () => { await api('DELETE', '/attachments/' + p.id); toast('The picture is in the recycle bin.'); refresh(); }, '')))),
            !pictures.length && h('p', { class: 'muted small' }, adds ? 'Drop a picture here.' : 'There are no pictures.', current?.imageNames.length > 0 && ` The file refers to ${current.imageNames.join(', ')}.`))), list => addPicture(list).catch(e => toast(e.message, true))),
        zone(h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Manuals and documents'), adds && [documentInput, iconButton('Add a document', 'add', () => documentInput.click())]),
          stored.length ? h('div', null, stored.map(documentRow)) : h('p', { class: 'muted small pad' }, adds ? 'Drop a manual or another supporting file here.' : 'There are no manuals.')), list => addDocuments(list).catch(e => toast(e.message, true))),
        h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Links'), adds && iconButton('Add a link', 'add', addLink)),
          links.length ? h('div', null, links.map(documentRow)) : h('p', { class: 'muted small pad' }, adds ? 'Add the vendor\'s page, a manual on the web or a download.' : 'There are no links.')),
        props.length > 0 && h('section', { class: 'panel' }, h('header', null, h('h2', null, 'From the file')), h('div', { class: 'pad' }, h('dl', { class: 'props' }, props.map(([k, v]) => [h('dt', null, k), h('dd', null, v)])))))));
}

/** Saves a device file, and offers the pictures and documents that go with it. */
export async function downloadRevision(r, { pictures, documents }) {
  const extras = [...documents, ...pictures.filter(p => p.sha256)];
  const plain = () => h('a', { href: `api/revisions/${r.id}/file`, download: r.fileName }).click();
  if (!extras.length) return plain();
  await dialog({ title: 'Download', action: 'Download', body: [h('p', { class: 'mono' }, r.fileName), h('fieldset', { class: 'col' }, h('legend', { class: 'muted small' }, 'Also download, together in one zip'), extras.map(a => check([a.caption ?? a.fileName, h('span', { class: 'muted small' }, a.sha256 ? ' ' + size(a.size) : ' web link')], a.id)))],
    submit: async v => { const attachmentIds = Object.keys(v); if (attachmentIds.length) await download(`/revisions/${r.id}/export`, { attachmentIds }); else plain(); } });
}

const edit = async d => { if (await dialog({ title: 'Edit details', body: [h('p', { class: 'muted small' }, 'These details describe the entry in the library. The device file itself does not change.'), h('div', { class: 'two' }, field('Vendor', 'vendor', d.vendor), field('Model', 'model', d.model), field('Ident number', 'ident', d.ident), field('Network', 'network', d.network), field('Device type', 'category', d.category))], submit: v => api('PATCH', '/devices/' + d.id, v) })) refresh(); };

function highlight(line, xml) {
  if (xml) return line.split(/(<!--.*?-->|<\/?[\w:.-]+|"[^"]*")/).map((p, i) => i % 2 ? h('span', { class: p.startsWith('<!--') ? 'c-com' : p[0] === '"' ? 'c-str' : 'c-key' }, p) : p);
  const m = /^((?:[^";]|"[^"]*"?)*)(;.*|\$.*)?$/.exec(line) ?? [null, line, ''];
  const key = /^(\s*(?:\[[^\]]*\]|[#\w.()]+))(.*)$/.exec(m[1]);
  const strings = text => text.split(/("[^"]*"?)/).map((p, i) => i % 2 ? h('span', { class: 'c-str' }, p) : p);
  return [key ? [h('span', { class: 'c-key' }, key[1]), strings(key[2])] : strings(m[1]), m[2] && h('span', { class: 'c-com' }, m[2])];
}

/** The server sorts the revisions of a line by the vendor's version, each with the vendor's own file first. */
function versions(line) {
  const found = new Map();
  for (const r of line.revisions) {
    if (!found.has(r.sourceVersion)) found.set(r.sourceVersion, { source: r.sourceVersion, files: [], edits: [] });
    found.get(r.sourceVersion)[r.origin === 'modified' ? 'edits' : 'files'].push(r);
  }
  return [...found.values()];
}

async function fileView(d, lines, params) {
  const { revision: r, text } = await get(`/revisions/${params.get('view')}/text`);
  const line = lines.find(l => l.revisions.some(x => x.id === r.id));
  const back = `device/${d.id}`;
  const head = (...actions) => h('div', { class: 'head' }, h('a', { class: 'button plain icon', href: '#/' + back, 'aria-label': 'Back', title: 'Back to the device' }, icon('back')), h('h1', { class: 'mono' }, r.fileName), h('span', { class: 'muted grow' }, `${deviceName(d)}, ${date(r.createdAt)}`), ...actions);
  if (params.has('edit') && state.edits) {
    const editor = h('textarea', { class: 'editor', spellcheck: false, 'aria-label': 'File contents' }); editor.value = text;
    const first = editor.value;
    const notes = field('What did you change?', 'notes', '', { required: true });
    const number = communityChoice(line, r.sourceVersion);
    // The latest edits of the same version, if this is another one. In a conflict, none of them comes after the others.
    const latest = !line || line.conflict || line.endIds.includes(r.id) ? [] : line.revisions.filter(x => x.sourceVersion === r.sourceVersion && line.endIds.includes(x.id));
    const leave = e => { if (editor.value !== first) e.preventDefault(); };
    addEventListener('beforeunload', leave); addEventListener('hashchange', () => removeEventListener('beforeunload', leave), { once: true });
    editor.addEventListener('keydown', e => { if (e.key === 'Tab' && !e.shiftKey && !e.ctrlKey) { e.preventDefault(); editor.setRangeText('\t', editor.selectionStart, editor.selectionEnd, 'end'); } });
    return h('div', { class: 'page' }, head(button('Cancel', async () => { if (editor.value === first || await confirm('Leave without saving?', 'Your changes to this file will be lost.', 'Leave')) navigate(back); }),
      button('Save as new revision', async () => {
        const saved = await api('POST', `/revisions/${r.id}/edit`, { text: editor.value, notes: notes.querySelector('input').value, major: number?.querySelector('select').value === 'true', seen: latest.map(x => x.id) });
        if (saved.warning && saved.warning !== r.warning) toast('Saved, but check the file. ' + saved.warning, true); else toast(`Saved as community v${saved.communityVersion} from ${saved.communityBase}.`);
        navigate(back);
      }, { kind: 'primary' })),
      latest.length > 0 && h('div', { class: 'note warning' }, `${community(latest[0])} is the latest variant of this version. What you save comes after it, but has its changes only if this file has them.`), notes, number, editor);
  }
  const xml = text.trimStart().startsWith('<'), all = text.split('\n');
  if (all.at(-1) === '') all.pop();
  const shown = all.slice(0, 20000);
  const ol = h('ol', null, shown.map(l => h('li', null, highlight(l, xml))));
  const count = h('span', { class: 'muted small' });
  let hits = [], at = -1;
  const find = h('input', { type: 'search', placeholder: 'Find in file', 'aria-label': 'Find in file', oninput: () => { const q = find.value.toLowerCase(); hits = q ? [...ol.children].filter((li, i) => shown[i].toLowerCase().includes(q)) : []; ol.querySelectorAll('.hit').forEach(x => x.classList.remove('hit')); hits.forEach(x => x.classList.add('hit')); at = -1; count.textContent = q ? plural(hits.length, 'line') : ''; step(1); }, onkeydown: e => { if (e.key === 'Enter') step(e.shiftKey ? -1 : 1); } });
  const step = by => { if (!hits.length) return; at = (at + by + hits.length) % hits.length; hits[at].scrollIntoView({ block: 'center' }); };
  return h('div', { class: 'page' }, head(h('div', { class: 'search' }, icon('search'), find), count, h('a', { class: 'button', href: `api/revisions/${r.id}/file` }, icon('download'), 'Download'), state.edits && button('Edit', () => navigate(`${back}?view=${r.id}&edit=1`), { icon: 'edit' })),
    all.length > shown.length && h('div', { class: 'note warning' }, `Only the first ${shown.length.toLocaleString()} of ${all.length.toLocaleString()} lines are shown. Download the file to see the rest.`), h('div', { class: 'panel code', tabIndex: 0 }, ol));
}

export async function compare(params) {
  const side = { left: params.get('left'), right: params.get('right') };
  const ignore = !params.has('exact');
  const go = () => navigate('compare?' + new URLSearchParams(Object.entries({ ...side, ...(ignore ? {} : { exact: 1 }) }).filter(([, v]) => v)));
  const data = side.left && side.right ? await get(`/compare?left=${side.left}&right=${side.right}&ignoreWhitespace=${ignore}`) : null;
  const chosen = { left: data?.left ?? (side.left && (await get(`/revisions/${side.left}/text`)).revision), right: data?.right ?? (side.right && (await get(`/revisions/${side.right}/text`)).revision) };
  const picker = key => h('div', { class: 'panel pad row' }, h('div', { class: 'grow' }, chosen[key] ? [h('div', { class: 'mono' }, chosen[key].fileName), h('div', { class: 'small muted' }, [chosen[key].model, community(chosen[key]), date(chosen[key].createdAt), chosen[key].author].filter(Boolean).join(' · '))] : h('span', { class: 'muted' }, key === 'left' ? 'First file' : 'Second file')),
    button(chosen[key] ? 'Change' : 'Choose a file', async () => { const r = await pickRevision(); if (r) { side[key] = r; go(); } }));
  let content = h('div', { class: 'empty' }, 'Choose two files to see what differs between them.');
  if (data) {
    const { result: x } = data;
    const cell = (s, c) => [h('td', { class: `no ${c} ${s.change}` }, s.number), h('td', { class: c + ' ' + s.change }, s.parts.map(p => p.changed && s.change === 'Changed' ? h('mark', null, p.text) : p.text))];
    const body = h('tbody');
    // Long runs of equal lines are folded away.
    for (let i = 0; i < x.rows.length;) {
      let end = i; while (end < x.rows.length && x.rows[end].left.change === 'Same') end++;
      const draw = (a, b) => x.rows.slice(a, b).map(r => h('tr', null, cell(r.left, 'l'), cell(r.right, 'r')));
      if (end - i > 12) {
        const [a, b] = [i ? i + 3 : 0, end < x.rows.length ? end - 3 : end];
        const fold = h('tr', null, h('td', { class: 'skip', colSpan: 4 }, h('button', { class: 'plain', onclick: () => fold.replaceWith(...draw(a, b)) }, `Show ${b - a} equal lines`)));
        body.append(...draw(i, a), fold, ...draw(b, end));
      } else body.append(...draw(i, end));
      i = end;
      while (i < x.rows.length && x.rows[i].left.change !== 'Same') { body.append(...draw(i, i + 1)); i++; }
    }
    content = [h('div', { class: 'row' }, x.identical ? h('span', { class: 'tag ok' }, 'The files are the same') : [h('span', { class: 'tag ok' }, plural(x.added, 'line') + ' added'), h('span', { class: 'tag bad' }, plural(x.removed, 'line') + ' removed'), h('span', { class: 'tag warn' }, plural(x.changed, 'line') + ' changed')], h('div', { class: 'grow' }),
      h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: ignore, onchange: () => navigate(`compare?left=${side.left}&right=${side.right}${ignore ? '&exact=1' : ''}`) }), 'Ignore spacing'), button('Swap sides', () => { [side.left, side.right] = [side.right, side.left]; go(); }, { icon: 'swap' })), x.note && h('div', { class: 'note info' }, x.note),
      x.values.length > 0 && h('section', { class: 'panel' }, h('header', null, h('h2', null, 'Changed values')), h('div', { class: 'list' }, h('table', null, h('thead', null, h('tr', null, h('th', null, 'Value'), h('th', null, 'First file'), h('th', null, 'Second file'))), h('tbody', null, x.values.map(v => h('tr', null, h('td', { class: 'muted' }, v.name), h('td', { class: 'mono' }, v.left ?? '–'), h('td', { class: 'mono' }, v.right ?? '–'))))))),
      x.rows.length > 0 && !x.identical && h('div', { class: 'panel diff' }, h('table', null, h('colgroup', null, h('col', { class: 'no' }), h('col'), h('col', { class: 'no' }), h('col')), body))];
  }
  return h('div', { class: 'page' }, h('div', { class: 'head' }, h('h1', null, 'Compare')), h('div', { class: 'two' }, picker('left'), picker('right')), content);
}

/** Lets someone search for a device and pick one of its files. */
async function pickRevision() {
  let chosen = null, timer;
  const list = h('div', { class: 'col' });
  const show = async text => {
    const { items } = await get('/devices?limit=30&text=' + encodeURIComponent(text));
    fill(list, items.map(d => { const box = h('details', { ontoggle: async () => { if (!box.open || box.loaded) return; box.loaded = true; const data = await get('/devices/' + d.id);
      box.append(...data.lines.flatMap(l => l.revisions.filter(r => r.isText).map(r => h('label', { class: 'check', style: '' }, h('input', { type: 'radio', name: 'revision', value: r.id, onchange: () => { chosen = r.id; } }), h('span', { class: 'mono' }, r.fileName), h('span', { class: 'small muted' }, `${[language(l.language), community(r), date(r.createdAt)].filter(Boolean).join(', ')}${r.id === l.currentId ? ', current' : ''}`))))); } }, h('summary', null, `${d.vendor ?? 'Unknown'} ${deviceName(d)} `, pill(d.format))); return box; }), !items.length && h('p', { class: 'muted' }, 'Nothing matches this search.'));
  };
  await show('');
  return dialog({ title: 'Choose a file', big: true, action: 'Choose', body: [h('div', { class: 'search' }, icon('search'), h('input', { type: 'search', placeholder: 'Search', 'aria-label': 'Search', oninput: e => { clearTimeout(timer); timer = setTimeout(() => show(e.target.value), 200); } })), list], submit: async () => { if (!chosen) throw new Error('Open a device and choose one of its files.'); return chosen; } });
}
