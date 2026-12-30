import { h, fill, icon, button, get, api, dialog, confirm, field, select, check, plural, pill, toast } from './ui.js';
import { refresh, state } from './main.js';
import { trustBadge } from './trust.js';

/** Searches other servers that are catalogues, and copies from them. What they send is text that strangers wrote. */
export async function catalogues(params) {
  const list = await get('/catalogues'), admin = state.user.isAdmin;
  const add = async () => { if (await dialog({ title: 'Add a catalogue', action: 'Add', body: [field('Address', 'url', '', { required: true, placeholder: 'https://example.com/repo' }), h('p', { class: 'muted small' }, 'Everyone who can sign in here can then search it and copy files from it.')], submit: v => api('POST', '/catalogues', v) })) refresh(); };
  const head = h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Catalogues'), admin && button('Add a catalogue', add, { icon: 'add' }));
  if (!list.length) return h('div', { class: 'page narrow' }, head, h('section', { class: 'panel' }, h('div', { class: 'empty' }, admin ? 'No catalogue has been added yet. Add one to search it and copy device files from it.' : 'No catalogue has been added yet. An administrator can add one.')));
  const chosen = list.find(c => c.id === params.get('from')) ?? list[0];
  const found = h('section', { class: 'panel list' }), text = h('input', { type: 'search', placeholder: 'Vendor, model, ident number or file name', 'aria-label': 'Search the catalogue', value: params.get('text') ?? '' });
  const remove = async () => { if (await confirm('Remove this catalogue?', `${chosen.name} will not be searched any more. Files that were copied from it stay.`, 'Remove')) { await api('DELETE', '/catalogues/' + chosen.id); refresh(); } };
  const copy = async (d, row) => {
    const name = d.model ?? d.ident ?? 'Unnamed device';
    const done = await dialog({ title: 'Copy to the library', action: 'Copy', body: [h('p', null, `${name} from ${chosen.name}.`), h('p', { class: 'muted small' }, 'Its current files are copied. A file that is Internal Verified there is Unverified here, until an administrator of this server has checked it.'), check('Also copy pictures and manuals', 'extras', { checked: true })],
      submit: v => api('POST', `/catalogues/${chosen.id}/devices/${encodeURIComponent(d.id)}/copy`, { extras: !!v.extras }) });
    if (!done) return;
    const fresh = done.files.filter(f => !['Failed', 'Skipped', 'Duplicate'].includes(f.status)).length;
    toast(fresh || done.extras ? `Copied ${plural(fresh, 'file')}${done.extras ? ` and ${plural(done.extras, 'picture or manual', 'pictures and manuals')}` : ''}.` : 'The library already had everything.');
    if (done.problems.length) await dialog({ title: 'Some things were left out', body: done.problems.map(p => h('p', null, p)) });
    d.here = true; row.replaceWith(line({ ...d, id: d.id, local: done.deviceId }));
  };
  const line = d => { const row = h('tr', null, h('td', null, d.vendor), h('td', null, h('div', null, d.model ?? d.ident ?? 'Unnamed device'), d.here && h('a', { class: 'small', href: '#/device/' + (d.local ?? d.id) }, 'In the library')), h('td', { class: 'mono hide-s' }, d.ident), h('td', { class: 'tight' }, pill(d.format)), h('td', { class: 'hide-s' }, d.trust.map(trustBadge)),
    h('td', { class: 'tight' }, button(d.here ? 'Copy again' : 'Copy', () => copy(d, row), { kind: d.here ? 'plain' : '' }))); return row; };
  let turn = 0;
  const search = async () => {
    const mine = ++turn, q = text.value.trim(), body = h('tbody'), more = h('div');
    const load = async () => {
      const page = await get(`/catalogues/${chosen.id}/devices?text=${encodeURIComponent(q)}&offset=${body.children.length}`);
      if (mine !== turn) return;
      body.append(...page.items.map(line));
      fill(found, body.children.length ? [h('header', null, h('h2', null, plural(page.total, 'device'))), h('table', null, h('thead', null, h('tr', null, ['Vendor', 'Device', 'Ident', 'Format', 'Source there', ''].map((t, i) => h('th', { class: i === 2 || i === 4 ? 'hide-s' : '' }, t)))), body), more] : h('div', { class: 'empty' }, 'Nothing was found.'));
      fill(more, page.items.length > 0 && body.children.length < page.total && h('div', { class: 'empty' }, button('Show more', load)));
    };
    try { fill(found, h('div', { class: 'empty' }, `Asking ${chosen.name}`)); await load(); } catch (e) { if (mine === turn) fill(found, h('div', { class: 'note error', role: 'alert' }, e.message)); }
  };
  let timer; text.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(search, 400); });
  search();
  return h('div', { class: 'page' }, head, h('p', { class: 'muted' }, 'Search a catalogue on another server and copy device files into this library. Each file is checked here again, and keeps a note of where it came from.'),
    h('div', { class: 'row low' }, select('Catalogue', 'from', list.map(c => [c.id, c.name]), chosen.id, { onchange: e => { location.hash = `#/catalogues?from=${e.target.value}&text=${encodeURIComponent(text.value)}`; } }), h('div', { class: 'search grow' }, icon('search'), text), admin && button('Remove', remove, { kind: 'plain', icon: 'trash' })), found);
}
