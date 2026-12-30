import { h, icon, button, api, dialog, confirm, field, select, date, toast } from './ui.js';
import { refresh, state } from './main.js';

// Where a file comes from. The words and the order are the same as TrustStates in the core, and those in the app.
const states = {
  verified: ['Internal Verified', 'ok', 'An administrator checked this exact file and released it for use'],
  signed: ['Vendor Signed', 'ok', 'The package is signed, unchanged, and its signer is one that an administrator trusts'],
  vendor: ['Vendor, Unsigned', '', 'Someone says that it came from the vendor. Nothing proves it'],
  draft: ['Community Draft', 'warn', 'Changed or written by someone other than the vendor, and not checked'],
  unverified: ['Unverified', '', 'Nobody has said where it comes from'],
  broken: ['Signature Broken', 'bad', 'The package was changed after it was signed. Get it from the vendor again'],
};
export const trustLabel = code => states[code]?.[0] ?? code;
/** Never by colour alone: an icon and the name are always there. */
export const trustBadge = code => { const [label, kind, tip] = states[code] ?? [code, '', '']; return h('span', { class: `tag trust trust-${code} ${kind}`, title: tip }, icon(code in states ? code : 'unverified'), label); };
/** One tag for each source among the current files of a device. */
export const trustBadges = codes => h('div', { class: 'tags' }, (codes?.length ? codes : ['unverified']).map(trustBadge));

const fits = (label, c) => (c.stated || c.typed) && h('span', { class: 'tag fits', title: [c.stated && 'Read from the file: ' + c.stated, c.typed && `Typed in${c.typedBy ? ' by ' + c.typedBy : ''}: ${c.typed}`].filter(Boolean).join('\n') },
  icon('fits'), h('span', null, label + ' ', h('span', { class: 'mono' }, [c.stated, c.typed && c.typed + ' (typed in)'].filter(Boolean).join('; '))));

const fit = { in: ['in', 'fitsIn', 'fits'], out: ['out', 'fitsOut', 'does not fit'], unknown: ['', 'fitsUnknown', 'cannot tell'] };
/** The installed firmware of a file in a project, and whether the file is for it. The words are the same as FirmwareStates in the core. */
export const firmwareTag = f => f.firmware && h('span', { class: 'tag fits ' + fit[f.firmware.state][0], title: f.firmware.text }, icon(fit[f.firmware.state][1]), h('span', null, h('span', { class: 'mono' }, f.item.installed), ' ' + fit[f.firmware.state][2]));

/** The lines about source and compatibility below a revision. */
export function trustDetails(t) {
  const admin = state.user.isAdmin;
  const signer = on => async () => {
    if (on && !await confirm('Trust this signer?', `${t.signatureText} Everything that was signed with this certificate, now and later, will be Vendor Signed. Only do this if you know that the certificate belongs to the vendor. Its fingerprint is ${t.signer}.`, 'Trust', false)) return;
    await api(on ? 'POST' : 'DELETE', '/signers/' + t.signer); toast(on ? 'The signer is trusted.' : 'The signer is no longer trusted.'); refresh();
  };
  return [
    (t.note || t.setBy) && h('div', { class: 'small muted' }, [t.setBy && `${trustLabel(t.state)}, set by ${t.setBy}, ${date(t.setAt)}`, t.note].filter(Boolean).join(': ')),
    t.signature && h('div', { class: 'small muted' }, t.signatureText, t.signature === 'unknown' && ' Nobody has confirmed yet that this signer is the vendor.',
      admin && t.signature === 'unknown' && button('Trust this signer', signer(true), { kind: 'plain' }), admin && t.signature === 'trusted' && button('Stop trusting this signer', signer(false), { kind: 'plain' })),
    h('div', { class: 'row small' }, fits('Bus revision', t.bus), fits('Firmware', t.firmware), !t.bus.stated && !t.bus.typed && !t.firmware.stated && !t.firmware.typed && h('span', { class: 'tag fits none' }, icon('fitsUnknown'), 'Compatibility not stated')),
  ];
}

/** Asks where files come from. `what` holds revisionIds or deviceIds. */
export async function setTrust(what, current, note) {
  const choices = ['verified', 'vendor', 'draft', 'unverified'].filter(c => c !== 'verified' || state.user.isAdmin);
  const start = choices.includes(current) ? current : 'unverified', tip = h('p', { class: 'muted small' }, states[start][2] + '.');
  return dialog({
    title: 'Where does this come from?', body: [select('Source', 'state', choices.map(c => [c, states[c][0]]), start, { onchange: e => { tip.textContent = states[e.target.value][2] + '.'; } }), tip,
      field('Note, for example the web address or what was checked', 'note', note ?? '', { maxLength: 200 }), what.deviceIds && h('p', { class: 'muted small' }, 'This is about the current files of the devices. Earlier revisions stay as they are.'),
      h('p', { class: 'muted small' }, 'It counts for exactly these contents. An edited file starts again as a Community Draft.', !state.user.isAdmin && ' Only administrators can set Internal Verified.')],
    submit: v => api('POST', '/trust', { ...what, ...v }),
  });
}

export const setCompatibility = (r, t) => dialog({
  title: 'What does this file fit?', body: [h('p', { class: 'mono' }, r.fileName), h('p', { class: 'muted small' }, 'What the file says itself is shown beside this. What you enter is marked as typed in.'),
    field(`Bus revision${t.bus.stated ? ', the file says ' + t.bus.stated : ', for example PROFINET V2.4'}`, 'bus', t.bus.typed, { maxLength: 200 }), field(`Firmware${t.firmware.stated ? ', the file says ' + t.firmware.stated : ', for example V2.1 to V3.4'}`, 'firmware', t.firmware.typed, { maxLength: 200 })],
  submit: v => api('POST', `/revisions/${r.id}/compatibility`, v),
});
