// Building blocks. Text always goes in as text nodes, never as HTML, because device files are not trusted.
export function h(tag, props, ...children) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(props ?? {})) {
    if (v == null || v === false) continue;
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k === 'class') el.className = v;
    else if (k in el && k !== 'list' && k !== 'form') el[k] = v;
    else el.setAttribute(k, v === true ? '' : v);
  }
  add(el, children);
  return el;
}
export function add(el, children) {
  for (const c of [children].flat(9)) if (c != null && c !== false) el.append(c instanceof Node ? c : String(c));
  return el;
}
export const fill = (el, ...children) => { el.replaceChildren(); return add(el, children); };

// Drawn for this program on a grid of 20. The networks are shapes of their wiring, not the protected logos.
const paths = {
  browse: 'M3 3.5H17V16.5H3ZM3 7.5H17M8 7.5V16.5',
  project: 'M2.5 5H8L10 7H17.5V16H2.5ZM6 11.5H14',
  add: 'M10 4V16M4 10H16',
  basket: 'M2 8H18L16 17H4ZM6 8L9 3M14 8L11 3M8 11V14M12 11V14',
  compare: 'M3 4H8.5V16H3ZM11.5 4H17V16H11.5ZM5 8H6.5M5 11H6.5M13.5 8H15M13.5 11H15',
  link: 'M7 7H13V13H7ZM10 2V7M10 13V18M2 10H7M13 10H18',
  users: 'M4.5 7A3 3 0 1 1 10.5 7A3 3 0 1 1 4.5 7ZM2 16.5C2 13.5 4.5 12 7.5 12S13 13.5 13 16.5M13 4.3A3 3 0 0 1 13 9.7M15 12.5C17 13.2 18 14.5 18 16.5',
  account: 'M6.7 6.5A3.3 3.3 0 1 1 13.3 6.5A3.3 3.3 0 1 1 6.7 6.5ZM3.5 17.5C3.5 14 6.5 12.2 10 12.2S16.5 14 16.5 17.5',
  search: 'M3.500000000000001 8.8A5.3 5.3 0 1 1 14.100000000000001 8.8A5.3 5.3 0 1 1 3.500000000000001 8.8ZM12.8 12.8L17 17',
  filter: 'M3 4H17L12 10.5V16.5L8 14.5V10.5Z',
  download: 'M10 3V13M6 9L10 13L14 9M4 17H16',
  document: 'M5 2.5H12L15.5 6V17.5H5ZM8 10H12.5M8 13.5H12.5',
  upload: 'M10 13V3M6 7L10 3L14 7M4 17H16',
  edit: 'M3 17L4 12.8L13 3.8L16.2 7L7.2 16ZM11.2 5.6L14.4 8.8',
  trash: 'M4 5.5H16M8 5.5V3.5H12V5.5M5.5 5.5L6.3 17H13.7L14.5 5.5M8.7 8.5V14M11.3 8.5V14',
  image: 'M3 4H17V16H3ZM3 13.5L7 9.5L10 12.5L13 9.5L17 13.5M7 7V7.1',
  lock: 'M4.5 9H15.5V17H4.5ZM7 9V6A3 3 0 0 1 13 6V9M10 12V14',
  menu: 'M3 5H17M3 10H17M3 15H17',
  theme: 'M3 10A7 7 0 1 1 17 10A7 7 0 1 1 3 10ZM10 3V17M10 6H15.5M10 10H17M10 14H15.5',
  close: 'M5 5L15 15M15 5L5 15',
  open: 'M7.5 4L13.5 10L7.5 16',
  back: 'M12.5 4L6.5 10L12.5 16',
  copy: 'M7 7H16.5V16.5H7ZM4 13H3.5V3.5H13V4',
  share: 'M13 4.5A2 2 0 1 1 17 4.5A2 2 0 1 1 13 4.5ZM3 10A2 2 0 1 1 7 10A2 2 0 1 1 3 10ZM13 15.5A2 2 0 1 1 17 15.5A2 2 0 1 1 13 15.5ZM6.8 9L13.2 5.5M6.8 11L13.2 14.5',
  update: 'M4 8A6.5 6.5 0 0 1 16 7M16 3.5V7H12.5M16 12A6.5 6.5 0 0 1 4 13M4 16.5V13H7.5',
  swap: 'M4 7H16L13 4M16 13H4L7 16',
  request: 'M3 4H17V13.5H9.5L6 17V13.5H3ZM7 8.8H13',
  catalogue: 'M3 5C3 3.8 6 3 10 3S17 3.8 17 5S14 7 10 7S3 6.2 3 5ZM3 5V15C3 16.2 6 17 10 17S17 16.2 17 15V5M3 10C3 11.2 6 12 10 12S17 11.2 17 10',
  star: 'M10 2.6L12.3 7.4L17.5 8.1L13.7 11.7L14.6 16.9L10 14.4L5.4 16.9L6.3 11.7L2.5 8.1L7.7 7.4Z',
  more: 'M4 10V10.1M10 10V10.1M16 10V10.1',
  verified: 'M10 2L16.5 4.5V9.5C16.5 13.5 13.8 16.6 10 18C6.2 16.6 3.5 13.5 3.5 9.5V4.5ZM7 9.8L9.2 12L13.2 7.6',
  signed: 'M4.7 7.8A5.3 5.3 0 1 1 15.3 7.8A5.3 5.3 0 1 1 4.7 7.8ZM7 12.5L6 18L10 16L14 18L13 12.5M7.8 7.9L9.4 9.5L12.4 6.3',
  vendor: 'M2.5 17V8L7.5 11V8L12.5 11V3.5H17.5V17ZM6 14H7M10 14H11M14 14H15',
  draft: 'M3 17L4 12.8L13 3.8L16.2 7L7.2 16ZM11.2 5.6L14.4 8.8',
  unverified: 'M2.5 10A7.5 7.5 0 1 1 17.5 10A7.5 7.5 0 1 1 2.5 10ZM7.8 7.9A2.3 2.3 0 1 1 10 10.4V11.4M10 14V14.1',
  broken: 'M10 2.8L18 16.8H2ZM10 8V11.8M10 14.2V14.3',
  fits: 'M6 4H3V16H6M14 4H17V16H14M6.8 10H13.2',
  fitsIn: 'M6 4H3V16H6M14 4H17V16H14M7 10.2L9.2 12.3L13 7.8',
  fitsOut: 'M6 4H3V16H6M14 4H17V16H14M10 6V10.8M10 13.8V13.9',
  fitsUnknown: 'M6 4H3V16H6M14 4H17V16H14',
  profibus: 'M2 10H18M2 7V13M18 7V13M6 10V4.5M10 10V15.5M14 10V4.5',
  profinet: 'M7.5 2H12.5V6.5H7.5ZM2 13.5H6.5V18H2ZM13.5 13.5H18V18H13.5ZM10 6.5V10M4.2 13.5V10H15.8V13.5',
  ethernetip: 'M8.6 5.2L5.2 8.6M11.4 5.2L14.8 8.6M5.2 11.4L8.6 14.8M14.8 11.4L11.4 14.8M8 3.8A2 2 0 1 1 12 3.8A2 2 0 1 1 8 3.8ZM1.7999999999999998 10A2 2 0 1 1 5.8 10A2 2 0 1 1 1.7999999999999998 10ZM14.2 10A2 2 0 1 1 18.2 10A2 2 0 1 1 14.2 10ZM8 16.2A2 2 0 1 1 12 16.2A2 2 0 1 1 8 16.2Z',
  iolink: 'M1.7999999999999998 10A2.7 2.7 0 1 1 7.2 10A2.7 2.7 0 1 1 1.7999999999999998 10ZM7.2 10H12M12 6H18V14H12Z',
  ethercat: 'M2.5 4.5H7.5V9.5H2.5ZM12.5 4.5H17.5V9.5H12.5ZM7.5 7H12.5M15 9.5V14.5H5M7.2 12.3L5 14.5L7.2 16.7',
  canopen: 'M2 6.5C7 6.5 7 13.5 10 13.5S13 6.5 18 6.5M2 13.5C7 13.5 7 6.5 10 6.5S13 13.5 18 13.5',
};
export function icon(name) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 20 20'); svg.setAttribute('class', 'i'); svg.setAttribute('aria-hidden', 'true');
  const p = document.createElementNS(svg.namespaceURI, 'path'); p.setAttribute('d', paths[name]); svg.append(p);
  return svg;
}
const formats = { GSD: ['f-gsd', 'profibus'], GSDML: ['f-gsdml', 'profinet'], EDS: ['f-eds', 'ethernetip'], IODD: ['f-iodd', 'iolink'], ESI: ['f-esi', 'ethercat'], CANopen: ['f-can', 'canopen'], XDD: ['f-can', 'canopen'] };
export const formatIcon = code => icon(formats[code]?.[1] ?? 'document');
/** The file format with the shape of its network, so that it can be told apart without colour. */
export const pill = code => h('span', { class: 'pill ' + (formats[code]?.[0] ?? '') }, formatIcon(code), code);
/** A picture that comes in a version for dark and one for light. */
export const themed = (name, cls = '', alt = '') => [['', 'for-light'], ['-dark', 'for-dark']].map(([end, when]) => h('img', { class: `${cls} ${when}`, src: `img/${name}${end}.svg`, alt }));
export const button = (label, onclick, { icon: i, kind = '', ...rest } = {}) =>
  h('button', { type: 'button', class: kind, onclick: guard(onclick), ...rest }, i && icon(i), label);
export const iconButton = (label, i, onclick, kind = 'plain') => h('button', { type: 'button', class: kind + ' icon', title: label, 'aria-label': label, onclick: guard(onclick) }, icon(i));

/** Shows errors from a handler, and stops double clicks while it runs. */
function guard(handler) {
  return async function (event) {
    const el = this;
    try { const r = handler?.(event); if (r instanceof Promise) { el.disabled = true; await r; } }
    catch (e) { toast(e.message, true); }
    finally { el.disabled = false; }
  };
}
export function toast(text, error = false) {
  const el = h('div', { class: 'toast' + (error ? ' error' : '') }, text);
  document.getElementById('toasts').append(el);
  setTimeout(() => el.remove(), error ? 9000 : 4000);
}

/** Opens a form in a dialog. `submit` gets the form values; if it throws, the dialog stays open and shows why. `leave` can keep it open when someone cancels. */
export function dialog({ title, body, action = 'Save', submit, big, danger, leave }) {
  return new Promise(resolve => {
    const error = h('div', { class: 'note error', hidden: true, role: 'alert' });
    const ok = submit && h('button', { type: 'submit', class: danger ? 'danger' : 'primary' }, action);
    const form = h('form', {
      onsubmit: async e => {
        e.preventDefault(); ok.disabled = true; error.hidden = true;
        try { const r = await submit(Object.fromEntries(new FormData(form)), form); done(r ?? true); }
        catch (x) { error.textContent = x.message; error.hidden = false; ok.disabled = false; }
      },
    }, h('h2', null, title), body, error, h('div', { class: 'row end' }, h('button', { type: 'button', onclick: () => cancel() }, submit ? 'Cancel' : 'Close'), ok));
    const box = h('dialog', { class: big ? 'big' : '', oncancel: e => { e.preventDefault(); cancel(); } }, form);
    const cancel = async () => { if (!leave || await leave()) done(null); };
    const done = value => { box.close(); box.remove(); resolve(value); };
    document.body.append(box); box.showModal();
  });
}
export const confirm = (title, text, action, danger = true) => dialog({ title, body: h('p', null, text), action, danger, submit: async () => true });
export const field = (label, name, value = '', props = {}) => h('label', { class: 'field' }, h('span', null, label),
  props.rows ? h('textarea', { name, rows: props.rows, ...props }, value ?? '') : h('input', { name, value: value ?? '', ...props }));
export const select = (label, name, options, value, props = {}) => h('label', { class: 'field' }, h('span', null, label),
  h('select', { name, ...props }, options.map(([v, t]) => h('option', { value: v, selected: v === value }, t))));

export const vendorVersion = source => !source ? 'Unknown vendor version' : source.startsWith('file of ') ? 'Vendor ' + source : 'Vendor version ' + source;
/**
 * Ticks for the versions of a device: the vendor's versions, with the community variants below each. Ticking a version ticks all below it.
 * Null if there is only one file, because then there is nothing to choose.
 */
export function versionTree(lines, ticked) {
  const count = lines.flatMap(l => l.revisions).length;
  if (count < 2) return null;
  const leaf = (r, label, current) => h('div', { class: 'node' }, h('span', { class: 'fold' }), h('label', { class: 'check' }, h('input', { type: 'checkbox', name: 'version', value: r.id, checked: ticked.includes(r.id) }),
    h('span', null, label, current && h('span', { class: 'tag current' }, 'Current'), r.notes && h('span', { class: 'muted small' }, r.notes.split('\n')[0]))));
  const branch = (label, kids, open) => {
    const below = h('div', { class: 'kids', hidden: !open }, kids);
    const fold = h('button', { type: 'button', class: 'plain fold', 'aria-expanded': String(open), 'aria-label': 'Show or hide what is below ' + label, onclick: () => { below.hidden = !below.hidden; fold.setAttribute('aria-expanded', String(!below.hidden)); } }, icon('open'));
    return h('div', null, h('div', { class: 'node' }, fold, h('label', { class: 'check' }, h('input', { type: 'checkbox', class: 'branch' }), h('span', null, label))), below);
  };
  const versions = l => [...Map.groupBy(l.revisions, r => r.sourceVersion)].map(([source, all]) => {
    const edited = r => r.origin === 'modified';
    if (all.length === 1 && !edited(all[0])) return leaf(all[0], vendorVersion(source), all[0].id === l.currentId);
    const name = r => edited(r) ? (r.communityVersion ? 'Community v' + r.communityVersion : 'Edited') : 'Vendor file';
    return branch(vendorVersion(source), all.map(r => leaf(r, name(r) + (all.filter(x => name(x) === name(r)).length > 1 ? `, added ${date(r.createdAt)}` : ''), r.id === l.currentId)), count <= 12 || all.some(r => ticked.includes(r.id)));
  });
  const tree = h('div', { class: 'tree', role: 'group', 'aria-label': 'Versions' }, branch('All versions', lines.length === 1 ? versions(lines[0]) : lines.map(l => branch([l.variant, language(l.language)].filter(Boolean).join(', '), versions(l), true)), true));
  const below = box => [...box.closest('.node').nextSibling.querySelectorAll('[name=version]')];
  const show = () => tree.querySelectorAll('.branch').forEach(box => { const on = below(box).filter(x => x.checked).length; box.checked = on === below(box).length; box.indeterminate = on > 0 && !box.checked; });
  tree.addEventListener('change', e => { if (e.target.matches('.branch')) below(e.target).forEach(x => { x.checked = e.target.checked; }); show(); });
  show();
  return h('div', { class: 'field' }, h('span', { class: 'muted small' }, 'Versions'), tree);
}
export function tickedVersions(form) {
  const all = [...form.querySelectorAll('[name=version]:checked')].map(x => x.value);
  if (!all.length) throw new Error('Tick at least one version.');
  return all;
}

export async function api(method, url, body, batch) {
  const options = { method, headers: { 'X-DeviceRepo': '1' } };
  if (batch) options.headers['X-DeviceRepo-Batch'] = batch;
  if (body instanceof FormData) options.body = body;
  else if (body !== undefined) { options.body = JSON.stringify(body); options.headers['Content-Type'] = 'application/json'; }
  let response;
  try { response = await fetch('api' + url, options); } catch { throw new Error('The server cannot be reached.'); }
  if (!response.ok) {
    const message = await response.json().then(j => j.error, () => null);
    if (response.status === 401 && !message) { document.dispatchEvent(new Event('signedout')); throw new Error('Your sign-in has ended.'); }
    throw Object.assign(new Error(message ?? `The server answered with an error (${response.status}).`), { status: response.status });
  }
  if (response.headers.has('X-DeviceRepo-Demo')) document.dispatchEvent(new CustomEvent('democopy', { detail: Number(response.headers.get('X-DeviceRepo-Demo')) }));
  // The server no longer knows this sign-in and answers as it does to anyone.
  if (response.headers.has('X-DeviceRepo-Visitor')) document.dispatchEvent(new Event('answeredasvisitor'));
  if (response.status === 204) return null;
  return response.headers.get('Content-Type')?.includes('json') ? response.json() : response;
}
export const get = url => api('GET', url);
export async function download(url, body) {
  const response = await api('POST', url, body);
  const name = /filename\*=UTF-8''([^;]+)/.exec(response.headers.get('Content-Disposition') ?? '');
  saveBlob(await response.blob(), name ? decodeURIComponent(name[1]) : 'export.zip');
}
export function saveBlob(blob, name) {
  const a = h('a', { href: URL.createObjectURL(blob), download: name });
  a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 60000);
}
export const check = (label, name, props = {}) => h('label', { class: 'check' }, h('input', { type: 'checkbox', name, ...props }), h('span', null, label));
/** Ticks for the supporting files of a download, where there are any. */
export const supporting = s => [s.pictures > 0 && check(`Pictures (${s.pictures}, ${size(s.pictureBytes)})`, 'pictures', { checked: true }), s.documents > 0 && check(`Manuals and documents (${s.documents}, ${size(s.documentBytes)})`, 'documents', { checked: true })];
export const files = (name, list, extra = {}) => { const f = new FormData(); for (const x of list) f.append(name, x); for (const [k, v] of Object.entries(extra)) if (v != null && v !== '') f.append(k, v); return f; };

const languages = { default: 'Neutral', en: 'English', de: 'German', fr: 'French', it: 'Italian', es: 'Spanish', pt: 'Portuguese' };
export const language = code => languages[code] ?? code.toUpperCase();
export const date = value => new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
export const size = n => n < 1024 ? n + ' B' : n < 1048576 ? (n / 1024).toFixed(1) + ' KB' : (n / 1048576).toFixed(1) + ' MB';
/** The number of an edited file, with the vendor's version that it was made from. */
export const community = r => r?.communityVersion && `Community v${r.communityVersion} from ${r.communityBase}`;
/**
 * Asks whether an edit is a minor or a major change. The first edit of a version of the vendor's file is always 1.0, so there is nothing to ask.
 * For a file from outside there is no source, and only saving it shows which version it belongs to.
 */
export const communityChoice = (line, source) => {
  const last = (line?.revisions ?? []).filter(r => r.communityMajor > 0 && (!source || r.communityBase === source)).sort((a, b) => b.communityMajor - a.communityMajor || b.communityMinor - a.communityMinor)[0];
  const number = (major, minor) => source ? `, v${major}.${minor}` : '';
  return last && select(source ? `Community version, from ${source}` : 'Community version', 'major', [['', 'Minor change' + number(last.communityMajor, last.communityMinor + 1)], ['true', 'Major change' + number(last.communityMajor + 1, 0)]], '');
};
export const plural = (n, one, many = one + 's') => `${n.toLocaleString()} ${n === 1 ? one : many}`;
export const deviceName = d => d.model ?? d.ident ?? 'Unnamed device';
export const block = (pairs, cls = '') => h('div', { class: 'block ' + cls }, pairs.filter(Boolean).map(([k, v, c]) => h('div', { class: c?.includes('wide') ? 'wide' : '' }, h('span', { class: 'k' }, k), h('span', { class: c?.includes('mono') ? 'mono' : '' }, v || '–'))));
export function fileInput(multiple, onfiles, accept) {
  return h('input', { type: 'file', multiple, accept, hidden: true, onchange: e => { const list = [...e.target.files]; e.target.value = ''; if (list.length) onfiles(list); } });
}
export function dropZone(el, onfiles) {
  el.addEventListener('dragover', e => { e.preventDefault(); el.classList.add('over'); });
  el.addEventListener('dragleave', () => el.classList.remove('over'));
  el.addEventListener('drop', e => { e.preventDefault(); el.classList.remove('over'); if (e.dataTransfer.files.length) onfiles([...e.dataTransfer.files]); });
  return el;
}
