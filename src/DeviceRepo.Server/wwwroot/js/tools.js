import { h, fill, icon, button, iconButton, get, api, dialog, confirm, field, select, date, plural, deviceName, toast, fileInput, files, dropZone, saveBlob, language } from './ui.js';
import { navigate, refresh, signOut, state, address, lookForRequests } from './main.js';

export async function upload() {
  const { formats } = await get('/facets');
  const chosen = [], list = h('div', { class: 'list' }), result = h('div', { class: 'col' });
  const draw = () => { fill(list, chosen.length > 0 && h('table', null, h('tbody', null, chosen.map((f, i) => h('tr', null, h('td', { class: 'mono' }, f.name), h('td', { class: 'tight muted small' }, `${(f.size / 1024).toFixed(1)} KB`), h('td', { class: 'tight' }, iconButton('Leave out ' + f.name, 'close', () => { chosen.splice(i, 1); draw(); }))))))); go.disabled = !chosen.length; };
  const take = l => { for (const f of l) if (!chosen.some(c => c.name === f.name && c.size === f.size)) chosen.push(f); draw(); };
  const input = fileInput(true, take);
  const words = { Added: ['New device', 'ok'], NewRevision: ['New revision', 'ok'], NewVariant: ['New version', 'ok'], Duplicate: ['Already there', ''], Picture: ['Picture', 'ok'], Document: ['Document', 'ok'], Skipped: ['Skipped', 'warn'], Failed: ['Failed', 'bad'] };
  const go = button('Add to library', async () => {
    const v = Object.fromEntries(new FormData(form));
    // In parts, so that a large folder does not become one huge upload.
    const all = [], batch = Date.now().toString(36) + Math.random().toString(36); let part = [], bytes = 0;
    const send = async () => { if (part.length) all.push(...await api('POST', '/import', files('files', part, { notes: v.notes, vendor: v.vendor, modified: v.modified ? 'true' : '' }), batch)); part = []; bytes = 0; };
    // Pictures and manuals go last, so that their devices are there first.
    const pictures = chosen.filter(f => /\.(pdf|md|docx?|rtf|odt|xlsx?|ods|chm|bmp|dib|png|jpe?g|gif|webp|ico)$/i.test(f.name));
    const whole = chosen.reduce((n, f) => n + f.size, 0) < 200e6;
    for (const f of whole ? chosen : [...chosen.filter(f => !pictures.includes(f)), ...pictures]) { if (bytes + f.size > 200e6) await send(); part.push(f); bytes += f.size; }
    await send();
    chosen.length = 0; draw();
    fill(result, h('section', { class: 'panel' }, h('header', null, h('h2', null, `${plural(all.length, 'file')} read`)), h('table', null, h('tbody', null, all.map(r => h('tr', null, h('td', { class: 'tight' }, h('span', { class: 'tag ' + words[r.status][1] }, words[r.status][0])), h('td', { class: 'mono' }, r.deviceId ? h('a', { href: '#/device/' + r.deviceId }, r.fileName) : r.fileName), h('td', { class: 'small muted' }, r.message)))))));
  }, { kind: 'primary', disabled: true });
  const form = h('form', { class: 'panel pad col', onsubmit: e => e.preventDefault() }, field('Revision notes', 'notes', '', { rows: 2, placeholder: 'For example where the files came from' }), field('Vendor, if the file does not say', 'vendor'), h('label', { class: 'check' }, h('input', { type: 'checkbox', name: 'modified' }), 'These files were changed by us, not released by the vendor'), h('div', { class: 'row end' }, go));
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', null, 'Add files')),
    dropZone(h('div', { class: 'drop' }, icon('upload'), h('strong', null, 'Drop device files, pictures, manuals or zip files here'), h('p', { class: 'muted' }, 'Vendor, model and ident number are read from the files. Languages and newer releases join the device they belong to. A manual joins the device it is added with.'), input, button('Choose files', () => input.click())), take), list, form, result,
    h('details', null, h('summary', null, 'File types'), h('p', { class: 'muted' }, formats.filter(f => f.code !== 'Other').map(f => f.description).join(', ') + '. Any other device file can be stored too, with details entered by hand.')));
}

export async function linkBuilder() {
  const variants = await get('/link'), chosen = new Map();
  const templates = fileInput(true, async l => { try { const r = await api('POST', '/link/templates', files('files', l)); toast(`${plural(r.added, 'template')} added.`); refresh(); } catch (e) { toast(e.message, true); } }, '.zip,.jar,.dat');
  const ready = variants.filter(v => v.available);
  let existing = null, timer;
  const kind = select('Link module', 'kind', ready.map(v => [v.kind, `${v.label}: ${v.orderNumbers}`]), ready[0]?.kind, { onchange: () => find.dispatchEvent(new Event('input')) });
  const picked = h('div'), found = h('div', { class: 'list' }), result = h('div', { class: 'col' });
  const current = () => variants.find(v => v.kind === kind.querySelector('select').value);
  const drawPicked = () => { fill(picked, chosen.size ? h('table', null, h('tbody', null, [...chosen.values()].map(({ d, l, r }) => h('tr', null, h('td', null, d.vendor), h('td', null, deviceName(d)), h('td', { class: 'mono' }, r.fileName), h('td', { class: 'tight' }, iconButton('Remove', 'close', () => { chosen.delete(r.id); drawPicked(); })))))) : h('p', { class: 'muted pad' }, 'No devices yet. Add them from the list below.')); build.disabled = !chosen.size; };
  const pick = async d => {
    const data = await get('/devices/' + d.id);
    const variantNames = [...new Set(data.lines.map(l => l.variant.toLowerCase()))];
    const order = { default: 1, en: 0 };
    const best = variantNames.map(v => data.lines.filter(l => l.variant.toLowerCase() === v).sort((a, b) => (order[a.language] ?? 2) - (order[b.language] ?? 2))[0]);
    let lines = best;
    if (best.length > 1) { const v = await dialog({ title: 'Which file of this device?', action: 'Add', body: best.map((l, i) => h('label', { class: 'check' }, h('input', { type: 'radio', name: 'i', value: i, checked: !i }), h('span', { class: 'mono' }, l.revisions.find(r => r.id === l.currentId).fileName))), submit: async x => x.i }); if (v == null) return; lines = [best[v]]; }
    for (const l of lines) { const r = l.revisions.find(x => x.id === l.currentId); chosen.set(r.id, { d, l, r }); }
    drawPicked();
  };
  const find = h('input', { type: 'search', placeholder: 'Search PROFIBUS devices', 'aria-label': 'Search PROFIBUS devices', oninput: () => { clearTimeout(timer); timer = setTimeout(show, 200); } });
  async function show() {
    const pa = current()?.isPa;
    const { items } = await get(`/devices?limit=60&format=GSD&network=${encodeURIComponent(pa ? 'PROFIBUS PA' : 'PROFIBUS DP')}&text=${encodeURIComponent(find.value)}`);
    fill(found, items.length ? h('table', null, h('tbody', null, items.map(d => h('tr', null, h('td', null, d.vendor), h('td', null, deviceName(d)), h('td', { class: 'mono tight' }, d.ident), h('td', { class: 'tight' }, button('Add', () => pick(d), { icon: 'add' })))))) : h('div', { class: 'empty' }, `No ${pa ? 'PROFIBUS PA' : 'PROFIBUS DP'} devices match.`));
  }
  const extendInput = fileInput(false, ([f]) => { existing = f; extendName.textContent = f.name; clear.hidden = false; }, '.gsd');
  const extendName = h('span', { class: 'mono' }, 'A new file is made');
  const clear = iconButton('Make a new file instead', 'close', () => { existing = null; extendName.textContent = 'A new file is made'; clear.hidden = true; }); clear.hidden = true;
  const c1 = h('input', { type: 'checkbox' });
  const build = button('Build GSD file', async () => {
    const f = new FormData(); f.append('kind', current().kind); for (const id of chosen.keys()) f.append('revisionId', id); if (c1.checked) f.append('currentC1', 'true'); if (existing) f.append('existing', existing);
    const r = await api('POST', '/link/build', f);
    const file = r.content && new File([Uint8Array.from(atob(r.content), c => c.charCodeAt(0))], r.fileName);
    fill(result, h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow mono' }, file ? r.fileName : 'No file was made'), file && [button('Download', () => saveBlob(file, r.fileName), { icon: 'download', kind: 'primary' }), button('Save in a project', () => saveIn(file), { icon: 'project' })]),
      h('div', { class: 'pad col' }, r.messages.map(m => h('div', { class: 'note ' + m.level }, m.fileName && h('strong', { class: 'mono' }, m.fileName + ' '), m.text))), file && h('div', { class: 'code' }, h('ol', null, r.text.split(/\r?\n/).map(l => h('li', null, l))))));
    result.scrollIntoView({ behavior: 'smooth' });
  }, { kind: 'primary', disabled: true });
  async function saveIn(file) {
    const list = (await get('/projects')).filter(p => p.canEdit);
    if (!list.length) throw new Error('Create a project first.');
    const id = await dialog({ title: 'Save in a project', action: 'Save', body: select('Project', 'id', list.map(({ project: p }) => [p.id, p.name]), list[0].project.id), submit: async v => { await api('POST', `/projects/${v.id}/files`, files('files', [file], { note: 'Made with the PROFIBUS link builder from ' + [...chosen.values()].map(c => c.r.fileName).join(', ') })); return v.id; } });
    if (id) navigate('project/' + id);
  }
  drawPicked(); if (ready.length) await show();
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'PROFIBUS link'), templates, button(ready.length ? 'Replace templates' : 'Add templates', () => templates.click(), { icon: 'upload' })),
    h('p', { class: 'muted' }, 'Behind a Siemens DP/PA-Link or Y-Link, a PROFIBUS master from another vendor sees all devices as one. This puts their GSD files into the one that the master needs, as the Siemens GSD tool does.'),
    !ready.length ? h('div', { class: 'note warning' }, 'The Siemens templates are not in the library yet. Add your gsd-tool.zip once, and every user and synced computer has them.')
      : [h('section', { class: 'panel pad col' }, kind, h('div', { class: 'row' }, h('span', { class: 'muted' }, 'Extend an existing file:'), extendName, clear, extendInput, button('Choose', () => extendInput.click())), h('label', { class: 'check', title: 'The Siemens tool only knows an older keyword, so it leaves out the alarm marker for most newer devices.' }, c1, 'Recognise the current C1_Read_Write_supp keyword, which the Siemens tool ignores')),
        h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Devices behind the link'), build), picked), result, h('section', { class: 'panel' }, h('header', null, h('div', { class: 'search grow' }, icon('search'), find)), found)]);
}

/** Asks who an earlier user of the same name was, because their projects go by the name. */
async function addUser(v) {
  const user = { ...v, isAdmin: !!v.isAdmin };
  try { return await api('POST', '/users', user); }
  catch (e) {
    if (e.status !== 409) throw e;
    const answer = await dialog({ title: `Is this the same ${v.userName} as before?`, action: 'Add', body: [h('p', null, `An earlier user of this name left projects behind.`),
      select('This is', 'who', [['', 'Choose'], ['same', 'The same person, who gets the projects back'], ['other', 'Someone else. The projects become mine']], '', { required: true })],
    submit: a => api('POST', '/users', { ...user, samePerson: a.who === 'same' }).then(() => true) });
    if (!answer) throw new Error('The user was not added.');
    return true;
  }
}

export async function users() {
  const [list, settings, waiting] = await Promise.all([get('/users'), get('/settings'), get('/sign-ups')]);
  const visitors = async () => {
    const on = !settings.visitors;
    if (on && !await confirm('Let people look without signing in?', 'Everyone who can reach this server can then search, view, compare and download all device files, pictures and manuals. They do not see projects, notes or the names of people, and cannot change anything.', 'Turn on', false)) return;
    await api('PATCH', '/settings', { visitors: on }); state.visitors = on; toast(on ? 'People can look around without signing in.' : 'Everyone has to sign in.'); refresh();
  };
  const keep = async () => { if (await dialog({ title: 'How many versions of a project are kept?', body: [field(`Shared projects, from 1 to 1000`, 'open', settings.publicVersions, { type: 'number', min: 1, max: 1000, required: true }), field('Private projects, the most that a user may choose', 'most', settings.mostPrivateVersions, { type: 'number', min: 1, max: 1000, required: true }), h('p', { class: 'muted small' }, 'After a lower number, the oldest versions go to the recycle bin within a day.')], submit: v => api('PATCH', '/settings', { publicVersions: Number(v.open), mostPrivateVersions: Number(v.most) }) })) refresh(); };
  const decide = async (w, approve) => {
    const text = approve ? state.mode === 'catalogue' ? `${w.userName} can then sign in, see and download all device files, and send files for you to approve.` : `${w.userName} can then sign in, see all device files, notes and shared projects, and change and delete device files.`
      : `The name, ${w.signedUpWith.includes('@') ? 'the email address' : `the number of the ${w.signedUpWith} account`} and the text are deleted. ${w.userName} is not told, and could sign up again.`;
    if (!await dialog({ title: approve ? `Approve ${w.userName}?` : `Decline ${w.userName}?`, body: h('p', null, text), action: approve ? 'Approve' : 'Decline', danger: !approve, submit: () => api('POST', `/sign-ups/${w.id}/${approve ? 'approve' : 'decline'}`).then(() => true) })) return refresh();
    toast(approve ? `${w.userName} can sign in now.` : 'The sign-up was declined.'); lookForRequests(); refresh();
  };
  const change = async (u, body) => { await api('PATCH', '/users/' + encodeURIComponent(u.userName), body); refresh(); };
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Users'), button('Add user', async () => { if (await dialog({ title: 'Add user', action: 'Add', body: [field('User name', 'userName', '', { required: true, autocomplete: 'off' }), field('First password, at least 10 characters', 'password', '', { type: 'password', required: true, minLength: 10, autocomplete: 'new-password' }), h('label', { class: 'check' }, h('input', { type: 'checkbox', name: 'isAdmin' }), 'Administrator: can also manage users and settings, and restore what others deleted')], submit: addUser })) refresh(); }, { icon: 'add', kind: 'primary' })),
    waiting.length > 0 && h('section', { class: 'panel' }, h('header', null, h('h2', null, 'Waiting for approval')), waiting.map(w => h('div', { class: 'docrow' }, icon('account'), h('div', { class: 'grow' }, h('strong', null, w.userName),
      h('div', { class: 'pre' }, w.about), h('div', { class: 'muted small' }, `Signed up with ${w.signedUpWith}, ${date(w.createdAt)}`)), h('div', { class: 'row' }, button('Decline', () => decide(w, false), { kind: 'plain' }), button('Approve', () => decide(w, true), { kind: 'primary' })))),
      h('p', { class: 'muted small pad' }, 'They cannot sign in yet. What they say about themselves is not checked. After 30 days without a decision, a sign-up is deleted.')),
    h('section', { class: 'panel list' }, h('table', null, h('thead', null, h('tr', null, ['Name', 'Role', 'Added', 'Last seen', ''].map(t => h('th', null, t)))), h('tbody', null, list.map(u => { const me = u.userName === state.user.userName; return h('tr', null, h('td', null, u.userName, me && h('span', { class: 'muted' }, ' (you)'), u.signedUpWith && h('div', { class: 'muted small' }, 'Signed up with ' + u.signedUpWith)), h('td', null, u.disabled ? h('span', { class: 'tag bad' }, 'Blocked') : u.isAdmin ? h('span', { class: 'tag ok' }, 'Administrator') : 'User'), h('td', { class: 'muted small' }, date(u.createdAt)), h('td', { class: 'muted small' }, u.lastSeen ? date(u.lastSeen) : 'Never'),
      h('td', { class: 'tight' }, !me && [button(u.isAdmin ? 'Make user' : 'Make administrator', () => change(u, { isAdmin: !u.isAdmin }), { kind: 'plain' }), button(u.disabled ? 'Unblock' : 'Block', () => change(u, { disabled: !u.disabled }), { kind: 'plain' }), button('Set password', async () => { if (await dialog({ title: `New password for ${u.userName}`, body: field('Password, at least 10 characters', 'password', '', { type: 'password', required: true, minLength: 10, autocomplete: 'new-password' }), submit: v => api('PATCH', '/users/' + encodeURIComponent(u.userName), v) })) toast('The password was changed and the user signed out everywhere.'); }, { kind: 'plain' }), iconButton('Remove ' + u.userName, 'trash', async () => { if (await confirm('Remove this user?', `${u.userName} can no longer sign in. Their files and projects stay. Administrators can still open the projects.`, 'Remove')) { await api('DELETE', '/users/' + encodeURIComponent(u.userName)); refresh(); } })])); })))),
    state.mode === 'catalogue' ? h('p', { class: 'muted' }, settings.visitors ? 'This server is a catalogue. Everyone who can reach it can search, view, compare and download device files, pictures and manuals without signing in.' : 'This server is a private catalogue. Only people with an account can search, view, compare and download device files, pictures and manuals.') : [
    h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Without signing in'), h('span', { class: 'tag' + (settings.visitors ? ' ok' : '') }, settings.visitors ? 'On' : 'Off'), button(settings.visitors ? 'Turn off' : 'Turn on', visitors)),
      h('p', { class: 'muted pad' }, settings.visitors ? 'Everyone who can reach this server can search, view, compare and download device files, pictures and manuals, but not projects or notes.' : 'Only people with an account can use this server.')),
    h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Versions of projects'), button('Change', keep, { icon: 'edit' })),
      h('p', { class: 'muted pad' }, `Shared projects keep their latest ${plural(settings.publicVersions, 'version')}. For private projects each user chooses, up to ${settings.mostPrivateVersions}.`))],
    h('section', { class: 'panel' }, h('header', null, h('h2', null, 'What each level may do')), h('table', null, h('thead', null, h('tr', null, ['', 'Without signing in', 'User', 'Administrator'].map(t => h('th', null, t)))), h('tbody', null, (state.mode === 'catalogue' ? [['Search, view, compare and download device files', settings.visitors, true, true], ['Send device files and suggestions, and rate files', false, true, true], ['Read and write notes', false, false, true], ['Add, edit, delete and restore device files, pictures and manuals', false, false, true], ['Say where a device file comes from, and choose which signers to trust', false, false, true], ['Audit trail, users, settings and updates', false, false, true]] : [
      ['Search, view, compare and download device files', settings.visitors, true, true], ['Projects, notes and the app', false, true, true], ['Add, edit and delete device files, pictures and manuals', false, true, true],
      ['Say where a device file comes from and what it fits', false, true, true], ['Set Internal Verified, and choose which signers to trust', false, false, true],
      ['Delete their own private projects, and ask for shared ones to be deleted', false, true, true], ['Restore what they deleted themselves', false, true, true], ['Delete any project, and versions of projects', false, false, true], ['Restore what anyone deleted, and see the audit trail', false, false, true], ['Users, settings and updates', false, false, true]]).map(([what, ...may]) => h('tr', null, h('td', null, what), may.map(m => h('td', { class: m ? '' : 'muted' }, m ? 'Yes' : 'No'))))))));
}

export async function account() {
  const [list, own, { hasPassword }] = await Promise.all([get('/me/computers'), state.projects && get('/me/settings'), get('/auth/options')]);
  const form = h('form', { class: 'panel pad col', onsubmit: async e => { e.preventDefault(); try { await api('POST', '/me/password', Object.fromEntries(new FormData(form))); toast('Password changed. You were signed out everywhere else.'); refresh(); } catch (x) { toast(x.message, true); } } }, h('h2', null, 'Change password'), field('Current password', 'current', '', { type: 'password', required: true, autocomplete: 'current-password' }), field('New password, at least 10 characters', 'new', '', { type: 'password', required: true, minLength: 10, autocomplete: 'new-password' }), h('div', { class: 'row end' }, h('button', { type: 'submit' }, 'Change password')));
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, state.user.userName), button('Sign out', signOut)), hasPassword ? form : h('p', { class: 'muted' }, 'You sign in with another service, so you have no password here.'),
    own && h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Private projects'), button('Change', async () => { if (await dialog({ title: 'Versions of your private projects', body: field(`How many are kept, from 1 to ${own.mostPrivateVersions}`, 'n', own.privateVersions, { type: 'number', min: 1, max: own.mostPrivateVersions, required: true }), submit: v => api('PATCH', '/me/settings', { privateVersions: Number(v.n) }) })) refresh(); }, { icon: 'edit' })),
      h('p', { class: 'pad' }, `The latest ${plural(own.privateVersions, 'version')} of each private project ${own.privateVersions === 1 ? 'is' : 'are'} kept. Older ones go to the recycle bin.`)),
    h('section', { class: 'panel' }, h('header', null, h('h2', null, 'Signed in on')), h('table', null, h('tbody', null, list.map(c => h('tr', null, h('td', null, c.name), h('td', { class: 'muted small' }, 'Last used ' + date(c.lastSeen)), h('td', { class: 'tight' }, button('Sign out', async () => { await api('DELETE', '/me/computers/' + c.id); refresh(); }, { kind: 'plain' }))))))),
    state.projects && h('p', { class: 'muted' }, 'To work offline, ', h('a', { href: '#/apps' }, 'get the app'), ' for Windows or Linux and enter this server address: ', h('span', { class: 'mono' }, address())));
}
