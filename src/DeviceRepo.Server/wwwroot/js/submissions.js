import { h, fill, icon, button, get, api, dialog, field, select, date, size, plural, toast, fileInput, files, dropZone, pill } from './ui.js';
import { refresh, state, lookForRequests } from './main.js';
import { trustBadge } from './trust.js';

const states = { waiting: ['Waiting', 'warn'], approved: ['Approved', 'ok'], declined: ['Declined', 'bad'] };
const signatures = { none: 'Not signed', trusted: 'Signed by a trusted signer', unknown: 'Signed by someone who is not trusted yet', partial: 'Only partly signed', broken: 'The signature is broken' };
const sources = [['', 'Choose'], ['vendor', 'It comes from the vendor, unchanged'], ['draft', 'Someone other than the vendor wrote or changed it'], ['unverified', 'I do not know']];

/** What was sent, for the person who sent it and for the administrators. All of it is text that strangers wrote. */
function entry(s, ...actions) {
  const name = s.fileName ?? 'Suggestion', [label, kind] = states[s.state];
  return h('div', { class: 'docrow submission' }, icon(s.fileName ? 'document' : 'request'), h('div', { class: 'grow' },
    h('div', { class: 'row' }, h('span', { class: s.fileName ? 'mono' : '' }, name), s.format && pill(s.format), h('span', { class: 'tag ' + kind }, !s.fileName && s.state === 'approved' ? 'Done' : label), s.source && trustBadge(s.source)),
    s.fileName && h('div', { class: 'small muted' }, [s.vendor, s.model, s.ident, s.vendorRevision && 'Revision ' + s.vendorRevision, size(s.size)].filter(Boolean).join(' · ')),
    s.signature && h('div', { class: 'small ' + (s.signature === 'broken' ? 'bad-text' : 'muted'), title: s.signatureText }, signatures[s.signature]),
    s.warning && h('div', { class: 'small muted' }, s.warning),
    s.note && h('div', { class: 'pre' }, s.note),
    // Shown in full, so that nobody opens it by mistake.
    s.url && h('div', { class: 'small' }, h('a', { href: s.url, target: '_blank', rel: 'noopener noreferrer nofollow' }, s.url)),
    s.deviceId && h('div', { class: 'small' }, h('a', { href: '#/device/' + s.deviceId }, s.state === 'waiting' ? 'The library already has this device' : 'Open the device')),
    h('div', { class: 'muted small' }, state.user.isAdmin && `Sent by ${s.user}, `, date(s.at), s.decidedAt && `. ${label} ${date(s.decidedAt)}${s.decidedBy ? ' by ' + s.decidedBy : ''}`),
    s.answer && h('div', { class: 'pre small' }, 'Answer: ' + s.answer)), h('div', { class: 'row' }, actions));
}

async function decide(s, approve) {
  const file = !!s.fileName;
  const done = await dialog({
    title: approve ? file ? 'Add this file to the library?' : 'Mark as done?' : 'Decline this?', action: approve ? file ? 'Approve' : 'Done' : 'Decline', danger: !approve,
    body: [approve && file && h('p', null, 'Everyone can find and download it then. Look at the file first. Approving does not make it Internal Verified.'), !approve && file && h('p', null, 'The file is deleted at once and cannot be restored.'), field(`Answer to ${s.user}`, 'answer', '', { rows: 2, maxLength: 1000 })],
    submit: v => api('POST', `/submissions/${s.id}/${approve ? 'approve' : 'decline'}`, { answer: v.answer }).then(r => r ?? true),
  });
  if (!done) return;
  toast(!approve ? 'It was declined.' : file ? done.result?.message ?? `${s.fileName} is in the library.` : 'It was marked as done.'); lookForRequests(); refresh();
}

const list = (title, items, row, empty) => h('section', { class: 'panel' }, h('header', null, h('h2', null, title)), items.length ? h('div', null, items.map(row)) : h('div', { class: 'empty' }, empty));

/** For administrators what waits for them, and for everyone else a form and what became of their own. */
export async function submissions() {
  const all = await get('/submissions'), waiting = all.filter(s => s.state === 'waiting'), decided = all.filter(s => s.state !== 'waiting');
  const mine = s => s.user.toLowerCase() === state.user.userName.toLowerCase();
  const remove = async s => { await api('DELETE', '/submissions/' + s.id); refresh(); };
  if (state.user.isAdmin) return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', null, 'Submissions')),
    h('p', { class: 'muted' }, 'Files and suggestions from people with an account. Nobody else sees them before you approve them. A file from a stranger can be harmful, so check where it comes from before you open it in another program.'),
    list('Waiting', waiting, s => entry(s, s.fileName && h('a', { class: 'button plain', href: `api/submissions/${s.id}/file` }, icon('download'), 'Download'), button('Decline', () => decide(s, false), { kind: 'plain' }), button(s.fileName ? 'Approve' : 'Done', () => decide(s, true), { kind: 'primary' })), 'Nothing is waiting for a decision.'),
    decided.length > 0 && list('Decided', decided, s => entry(s, mine(s) && button('Remove', () => remove(s), { kind: 'plain' })), ''));
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', null, 'Submit files')),
    h('p', { class: 'muted' }, 'Send a device file that the library should have, or say what is missing. An administrator looks at it first. Only send files that you may pass on.'),
    fileForm(), suggestionForm(), list('What you sent', all, s => entry(s, button(s.state === 'waiting' ? 'Take back' : 'Remove', () => remove(s), { kind: 'plain' })), 'You have not sent anything yet.'));
}

function fileForm() {
  let chosen = [];
  const names = h('div'), result = h('div', { class: 'col' });
  const draw = () => { fill(names, chosen.map(f => h('div', { class: 'mono' }, f.name))); send.disabled = !chosen.length; };
  const take = l => { chosen = [...l]; draw(); };
  const input = fileInput(true, take);
  const form = h('form', { class: 'col', onsubmit: e => e.preventDefault() }, select('Where does it come from?', 'source', sources, ''), field('Web page where you found it, if there is one', 'url', '', { type: 'url', placeholder: 'https://' }), field('Note for the administrators', 'note', '', { rows: 2, maxLength: 1000 }));
  const send = button('Send', async () => {
    const v = Object.fromEntries(new FormData(form));
    if (!v.source) throw new Error('Choose where the file comes from.');
    if (!form.reportValidity()) return;
    // One at a time, so that a refused file does not stop the others.
    const refused = [], problems = []; let sent = 0;
    for (const f of chosen) try { await api('POST', '/submissions', files('file', [f], v)); sent++; } catch (e) { refused.push(f); problems.push(`${f.name}: ${e.message}`); }
    chosen = refused; draw();
    if (sent) toast(`${plural(sent, 'file')} sent. An administrator will look at ${sent > 1 ? 'them' : 'it'}.`);
    if (!problems.length) return refresh();
    fill(result, problems.map(p => h('div', { class: 'note error', role: 'alert' }, p)));
  }, { kind: 'primary', disabled: true });
  return h('section', { class: 'panel' }, h('header', null, h('h2', null, 'Send device files')), h('div', { class: 'pad col' },
    dropZone(h('div', { class: 'drop' }, icon('upload'), h('strong', null, 'Drop device files here'), h('p', { class: 'muted' }, 'GSD, GSDML, EDS, IODD and the like, up to 32 MB each. Unpack zip files first.'), input, button('Choose files', () => input.click())), take), names, form, result, h('div', { class: 'row end' }, send)));
}

function suggestionForm() {
  const form = h('form', { class: 'pad col', onsubmit: async e => {
    e.preventDefault(); const go = form.querySelector('button'); go.disabled = true;
    try { await api('POST', '/submissions', files('file', [], Object.fromEntries(new FormData(form)))); toast('Your suggestion was sent.'); refresh(); } catch (x) { toast(x.message, true); go.disabled = false; }
  } }, field('Which device or file is missing?', 'note', '', { rows: 2, required: true, maxLength: 1000, placeholder: 'Vendor, model and order number' }), field('Web page with the file or the device, if you know one', 'url', '', { type: 'url', placeholder: 'https://' }),
  h('div', { class: 'row end' }, h('button', { type: 'submit' }, 'Send suggestion')));
  return h('section', { class: 'panel' }, h('header', null, h('h2', null, 'Suggest something')), form);
}

const drawn = on => { const s = icon('star'); if (on) s.classList.add('on'); return s; };
/** What people think of one exact file. Beside where it comes from and never mixed with it, because a liked file can still be the wrong one. */
export function rating(revision, r) {
  if (state.mode !== 'catalogue') return null;
  const text = r ? `${r.average.toLocaleString(undefined, { maximumFractionDigits: 1 })} of 5, ${plural(r.count, 'rating')}` : 'Not rated yet';
  if (state.user.visitor) return r && h('div', { class: 'rating small muted', title: 'What people with an account think of this file' }, drawn(true), text);
  const give = value => async () => { await api('PUT', `/revisions/${revision.id}/rating`, { value: value === r?.mine ? null : value }); refresh(); };
  return h('div', { class: 'rating small muted' }, h('span', { class: 'stars', role: 'group', 'aria-label': 'Your rating' }, [1, 2, 3, 4, 5].map(n => { const b = button('', give(n), { kind: 'plain', title: r?.mine === n ? 'Take back your rating' : `Give ${n} of 5`, 'aria-label': `${n} of 5`, 'aria-pressed': String(r?.mine === n) }); b.append(drawn(n <= (r?.mine ?? 0))); return b; })), text, r?.mine && `, yours is ${r.mine}`);
}
