import { versionTree, tickedVersions, check, h, fill, supporting, icon, button, iconButton, get, download, dialog, select, language, date, plural, deviceName, community, block, toast, confirm, api, pill, formatIcon } from './ui.js';
import { navigate, state } from './main.js';
import { addDevices } from './basket.js';
import { addToProject } from './projects.js';
import { downloadRevision } from './device.js';
import { trustBadge, trustBadges, trustLabel, setTrust } from './trust.js';

const groups = [['format', 'File type', 'formats'], ['vendor', 'Vendor', 'vendors'], ['category', 'Device type', 'categories'], ['network', 'Network', 'networks'], ['language', 'Language', 'languages'], ['trust', 'Source', 'trust']];
const flags = [['conflicts', 'Has a conflict', 'conflicts'], ['modified', 'Edited here', 'modified'], ['picture', 'Has a picture', 'withPicture'], ['document', 'Has a manual or link', 'withDocument']];
const picked = new Map();
const PAGE = 200;

export const thumb = d => d.pictureSha ? h('img', { class: 'thumb', src: 'api/blobs/' + d.pictureSha, alt: '', loading: 'lazy' }) : h('span', { class: 'thumb none' });

export async function browse(params) {
  let filters = !localStorage.getItem('nofilters') && innerWidth > 760, selected = null, rows = [], total = 0, load = 0;
  const open = new Set(JSON.parse(localStorage.getItem('open') ?? '["format","vendor","category"]'));
  const tabs = h('div', { class: 'tabs', role: 'group', 'aria-label': 'File type' }), side = h('aside', { class: 'filters', 'aria-label': 'Filters' }), list = h('div', { class: 'list' });
  const detail = h('aside', { class: 'side-detail', 'aria-label': 'Selected device' }), status = h('div', { class: 'status' }), chips = h('div', { class: 'chips' }), split = h('div', { class: 'split' });
  const input = h('input', { type: 'search', placeholder: 'Vendor, model, ident, order or file name', value: params.get('text') ?? '', 'aria-label': 'Search the library', oninput: () => { clearTimeout(input.t); input.t = setTimeout(() => { params.delete('text'); if (input.value.trim()) params.set('text', input.value.trim()); changed(); }, 200); } });
  const pickBar = h('div', { class: 'row' });

  function changed() { history.replaceState(null, '', '#/browse' + (params.size ? '?' + params : '')); refresh(); }
  function toggle(key, value, on) { const rest = params.getAll(key).filter(v => v !== value); params.delete(key); rest.forEach(v => params.append(key, v)); if (on) params.append(key, value); changed(); }

  async function refresh() {
    const mine = ++load;
    const [page, info] = await Promise.all([get(`/devices?${params}&limit=${PAGE}`), get('/facets?' + params)]);
    if (mine !== load) return;
    rows = page.items; total = page.total;
    if (selected && !rows.some(r => r.id === selected)) { selected = null; layout(); }
    drawTabs(info); drawFilters(info); drawList();
  }

  function drawTabs({ facets, formats }) {
    const chosen = params.getAll('format');
    const count = facets.formats.reduce((n, f) => n + f.count, 0);
    const tab = (label, n, on, click) => h('button', { type: 'button', 'aria-pressed': String(on), class: on ? 'on' : '', onclick: click }, label !== 'All' && formatIcon(label), label, h('span', { class: 'n' }, n));
    fill(tabs, tab('All', count, chosen.length === 0, () => { params.delete('format'); changed(); }),
      facets.formats.map(f => { const t = tab(f.value, f.count, chosen.length === 1 && chosen[0] === f.value, () => { params.set('format', f.value); changed(); }); t.title = formats.find(x => x.code === f.value)?.description ?? ''; return t; }));
  }

  function drawFilters({ facets, formats }) {
    const active = [...params].filter(([k]) => k !== 'text' && k !== 'sort');
    fill(chips, active.map(([k, v]) => h('button', { type: 'button', title: 'Remove this filter', onclick: () => toggle(k, v, false) }, flags.find(f => f[0] === k)?.[1] ?? (k === 'deleted' ? 'Deleted' : k === 'language' ? language(v) : k === 'trust' ? trustLabel(v) : v), icon('close'))),
      active.length > 1 && h('button', { type: 'button', onclick: () => { for (const [k] of active) params.delete(k); changed(); } }, 'Clear all'));
    const scroll = side.scrollTop;
    const focus = side.contains(document.activeElement) ? document.activeElement.id : null, typed = side.querySelector('#vendor-find')?.value ?? '';
    fill(side, groups.map(([key, label, prop]) => {
      const chosen = params.getAll(key);
      const values = [...facets[prop], ...chosen.filter(c => !facets[prop].some(f => f.value.toLowerCase() === c.toLowerCase())).map(value => ({ value, count: 0 }))];
      if (!values.length) return null;
      const opts = h('div', { class: 'opts' }, values.map((f, i) => { const on = chosen.some(c => c.toLowerCase() === f.value.toLowerCase()); return h('label', { title: key === 'format' ? formats.find(x => x.code === f.value)?.description : key === 'trust' ? trustLabel(f.value) : f.value },
        h('input', { type: 'checkbox', id: `f-${key}-${i}`, checked: on, onchange: e => toggle(key, on ? chosen.find(c => c.toLowerCase() === f.value.toLowerCase()) : f.value, e.target.checked) }), h('span', { class: 'name' }, key === 'language' ? language(f.value) : key === 'trust' ? trustLabel(f.value) : f.value), h('span', { class: 'n' }, f.count)); }));
      const narrow = text => { for (const l of opts.children) l.hidden = !l.textContent.toLowerCase().includes(text.toLowerCase()); };
      const find = key === 'vendor' && values.length > 8 ? h('input', { type: 'search', id: 'vendor-find', placeholder: 'Find a vendor', value: typed, 'aria-label': 'Find a vendor', oninput: e => narrow(e.target.value) }) : null;
      if (find && typed) narrow(typed);
      return h('details', { open: open.has(key) || chosen.length > 0, ontoggle: e => { e.target.open ? open.add(key) : open.delete(key); localStorage.setItem('open', JSON.stringify([...open])); } }, h('summary', null, label), find, opts);
    }), h('details', { open: true }, h('summary', null, 'State'), h('div', { class: 'opts' }, flags.map(([key, label, prop]) => h('label', null, h('input', { type: 'checkbox', id: 'f-' + key, checked: params.has(key), onchange: e => toggle(key, 'true', e.target.checked) }), h('span', { class: 'name' }, label), h('span', { class: 'n' }, facets[prop]))),
      state.user.isAdmin && h('label', null, h('input', { type: 'checkbox', checked: params.has('deleted'), onchange: e => toggle('deleted', 'true', e.target.checked) }), h('span', { class: 'name' }, 'Deleted')))));
    if (focus) document.getElementById(focus)?.focus();
    side.scrollTop = scroll;
  }

  function drawList() {
    const sort = params.get('sort') ?? 'vendor';
    const by = (label, key) => h('button', { type: 'button', class: sort === key ? 'on' : '', title: 'Sort by ' + label.toLowerCase(), onclick: () => { params.set('sort', key); changed(); } }, label, sort === key && ' ▾');
    const th = (label, key, cls) => h('th', { class: cls, 'aria-sort': sort === key ? 'ascending' : null }, by(label, key));
    if (!rows.length) fill(list, h('div', { class: 'empty' }, params.size ? 'Nothing matches this search.' : 'The library is empty.', params.size ? h('button', { onclick: () => navigate('browse') }, 'Show everything') : state.adds && h('a', { class: 'button', href: '#/upload' }, icon('add'), 'Add files')));
    else {
      const body = h('tbody', null, rows.map(rowOf));
      fill(list, h('table', { class: 'cardy' }, h('thead', null, h('tr', null, h('th', { class: 'tight' }, h('input', { type: 'checkbox', 'aria-label': 'Select all shown', checked: rows.every(r => picked.has(r.id)), onchange: e => { rows.forEach(r => e.target.checked ? picked.set(r.id, r) : picked.delete(r.id)); drawList(); } })), h('th', { class: 'tight hide-m' }), h('th', null, h('span', { class: 'row' }, by('Model', 'model'), by('Vendor', 'vendor'))), th('Format', 'format'), th('Ident', 'ident'), th('Device type', 'category', 'hide-s hide-d hide-m'), th('Network', 'network', 'hide-d'), h('th', null, 'Source'), th('Changed', 'updated', 'hide-s hide-d hide-m'), h('th', null, 'State'))), body),
        rows.length < total && h('div', { class: 'empty' }, button(`Show more (${total - rows.length} left)`, async () => { rows = rows.concat((await get(`/devices?${params}&limit=${PAGE}&offset=${rows.length}`)).items); drawList(); })));
    }
    drawStatus();
  }

  function rowOf(d) {
    const tr = h('tr', { class: 'pick' + (selected === d.id ? ' on' : ''), tabIndex: 0, onclick: () => choose(d, tr), ondblclick: () => navigate('device/' + d.id), onkeydown: e => {
      if (e.target !== tr) return;
      if (e.key === 'Enter') navigate('device/' + d.id);
      if (e.key === ' ') { e.preventDefault(); choose(d, tr); }
      if (e.key === 'ArrowDown') { e.preventDefault(); tr.nextSibling?.focus(); }
      if (e.key === 'ArrowUp') { e.preventDefault(); tr.previousSibling?.focus(); }
    } },
      h('td', { class: 'tight', onclick: e => e.stopPropagation() }, h('input', { type: 'checkbox', checked: picked.has(d.id), 'aria-label': 'Select ' + deviceName(d), onchange: e => { e.target.checked ? picked.set(d.id, d) : picked.delete(d.id); drawStatus(); } })),
      h('td', { class: 'tight hide-m' }, thumb(d)), h('td', { class: 'name' }, h('a', { class: 'device-name', href: '#/device/' + d.id }, deviceName(d)), h('span', { class: 'small muted' }, d.vendor ?? 'Unknown vendor')),
      h('td', { class: 'tight' }, pill(d.format)), h('td', { class: 'mono tight' }, d.ident),
      h('td', { class: 'hide-s hide-d hide-m' }, d.category), h('td', { class: 'hide-d' }, d.network), h('td', { class: 'tight' }, trustBadges(d.trust)), h('td', { class: 'hide-s hide-d hide-m tight muted small' }, new Date(d.updatedAt).toLocaleDateString()),
      h('td', { class: 'tight' }, d.conflict && h('span', { class: 'tag bad' }, 'Conflict'), d.conflict && d.modified && ' ', d.modified && h('span', { class: 'tag' }, 'Edited')));
    return tr;
  }

  async function choose(d, tr) {
    selected = d.id;
    list.querySelectorAll('tr.on').forEach(r => r.classList.remove('on')); tr.classList.add('on');
    if (matchMedia('(max-width: 1150px)').matches) return navigate('device/' + d.id);
    layout();
    const data = await get('/devices/' + d.id);
    if (selected !== d.id) return;
    const files = data.lines.flatMap(l => { const r = l.revisions.find(x => x.id === l.currentId); return [{ l, r }]; });
    fill(detail, h('div', { class: 'row' }, h('h2', { class: 'grow' }, deviceName(d)), iconButton('Close', 'close', () => { selected = null; layout(); drawList(); })),
      d.pictureSha && h('div', { class: 'pic' }, h('img', { src: 'api/blobs/' + d.pictureSha, alt: 'Picture of ' + deviceName(d) })),
      block([['Vendor', d.vendor, 'wide'], ['Model', d.model, 'wide'], ['Ident number', d.ident, 'mono'], ['Format', pill(d.format)], ['Device type', d.category], ['Network', d.network], data.device.notes && ['Notes', h('span', { class: 'pre' }, data.device.notes), 'wide']]),
      h('h3', null, plural(files.length, 'current file')), files.map(({ l, r }) => h('div', { class: 'row' }, h('div', { class: 'grow' }, h('div', { class: 'mono pre' }, r.fileName), h('div', { class: 'small muted' }, [language(l.language), r.vendorRevision, community(r), plural(l.revisions.length, 'revision')].filter(Boolean).join(', ')), trustBadge(data.trust[r.id].state)),
        iconButton('Download ' + r.fileName, 'download', () => downloadRevision(r, data)))),
      [['Manuals and documents', data.documents.filter(a => !a.url)], ['Links', data.documents.filter(a => a.url)]].map(([title, list]) => list.length > 0 && [h('h3', null, title), list.map(a => h('div', null, a.url ? h('a', { href: a.url, target: '_blank', rel: 'noopener noreferrer' }, a.caption ?? a.url) : h('a', { href: '#/read/' + a.id }, a.caption ?? a.fileName)))]),
      h('div', { class: 'row' }, h('a', { class: 'button', href: '#/device/' + d.id }, icon('open'), 'Open device'), button('Add to basket', () => addDevices([d.id]), { icon: 'basket' }), state.projects && button('Add to project', () => addToProject({ deviceIds: [d.id] }), { icon: 'project' })));
  }

  /** Ticked devices that the current search leaves out. */
  const hidden = () => [...picked.values()].filter(d => !rows.some(r => r.id === d.id));
  function names() { const all = [...picked.values()].map(d => `${d.vendor ?? ''} ${deviceName(d)}`.trim()); return all.slice(0, 8).join(', ') + (all.length > 8 ? ` and ${all.length - 8} more` : ''); }
  function drawStatus() {
    fill(status, h('span', null, plural(total, 'device')), picked.size > 0 && h('span', null, `${picked.size} selected${hidden().length ? `, ${hidden().length} not shown in this list` : ''}`));
    fill(pickBar, picked.size === 0 && [button('Export result', () => exportDialog(null, params, total), { icon: 'download', disabled: !total }), state.adds && h('a', { class: 'button', href: '#/upload' }, icon('add'), 'Add files')], picked.size > 0 && [button('Export', () => exportDialog([...picked.keys()]), { icon: 'download' }), button('Add to basket', () => addDevices([...picked.keys()]), { icon: 'basket', title: 'Collect devices from several searches, and export them together' }), state.projects && button('Add to project', () => addToProject({ deviceIds: [...picked.keys()] }), { icon: 'project' }),
      state.edits && !params.has('deleted') && button('Source', async () => { if (await setTrust({ deviceIds: [...picked.keys()] })) refresh(); }, { icon: 'verified', title: 'Say where the current files of these devices come from' }),
      state.edits && (params.has('deleted') ? button('Put back', async () => { for (const id of picked.keys()) await api('POST', `/devices/${id}/restore`); picked.clear(); refresh(); })
        : button('Delete', async () => { if (await confirm('Delete these devices?', `${names()}. ${hidden().length ? `${hidden().length} of these ${plural(picked.size, 'device')} ${hidden().length === 1 ? 'is' : 'are'} not in the list you see now. ` : ''}${picked.size === 1 ? 'It' : 'They'} will leave the library here and on every synced computer. You can restore ${picked.size === 1 ? 'it' : 'them'} from the recycle bin.`, 'Delete')) { for (const id of picked.keys()) await api('DELETE', '/devices/' + id); picked.clear(); refresh(); } }, { icon: 'trash', kind: 'danger' })),
      button('Clear selection', () => { picked.clear(); drawList(); }, { kind: 'plain' })]);
  }
  function layout() { side.hidden = !filters; fill(split, filters && side, list, selected && detail); split.className = 'split' + (filters ? '' : ' nofilter') + (selected ? '' : ' nodetail'); }

  layout(); await refresh();
  return h('div', { class: 'browse' }, h('div', { class: 'bar' }, h('div', { class: 'search' }, icon('search'), input),
    button('Filters', () => { filters = !filters; filters ? localStorage.removeItem('nofilters') : localStorage.setItem('nofilters', 1); layout(); }, { icon: 'filter' }), chips, h('div', { class: 'grow' }), pickBar), tabs, split, status);
}

/** `basket` has what was chosen for each device. Without it, a single device asks for the versions here. */
export async function exportDialog(deviceIds, params, total, basket) {
  const many = k => params.getAll(k);
  const query = deviceIds ? null : { text: params.get('text'), formats: many('format'), vendors: many('vendor'), networks: many('network'), categories: many('category'), languages: many('language'), trust: many('trust'), withPicture: params.has('picture'), withDocument: params.has('document'), modifiedOnly: params.has('modified'), conflictsOnly: params.has('conflicts'), deletedOnly: params.has('deleted') };
  const extras = await api('POST', '/export/supporting', { deviceIds, query });
  const lines = deviceIds?.length === 1 && !basket ? (await get('/devices/' + deviceIds[0])).lines : [];
  const tree = versionTree(lines, lines.map(l => l.currentId));
  return dialog({
    title: basket ? `Export the basket, ${plural(total, 'device')}` : deviceIds ? `Export ${plural(deviceIds.length, 'device')}` : `Export this result, ${plural(total, "device")}`, action: 'Export',
    body: [select('Folders', 'flat', [['', 'One folder per vendor and device'], ['1', 'All files in one folder, for import into an engineering tool']], ''),
      tree, !basket && deviceIds?.length !== 1 && check('Also older vendor versions and community variants', 'all'), supporting(extras)],
    submit: (v, form) => download('/export', { deviceIds, query, flat: !!v.flat, allRevisions: !!v.all, revisionIds: basket ? [...basket.values()].flatMap(x => x ?? []) : tree && tickedVersions(form), pictures: !!v.pictures, documents: !!v.documents }),
  });
}
