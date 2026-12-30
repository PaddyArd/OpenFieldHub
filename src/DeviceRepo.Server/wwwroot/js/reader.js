import { h, icon, get, size, date, deviceName, plural } from './ui.js';

/** Draws the blocks that the server makes of Markdown. */
export const markdown = blocks => blocks.map(block);
const block = b => {
  const text = () => b.text.map(run), inner = () => b.blocks.map(block);
  switch (b.kind) {
    case 'heading': return h('h' + Math.min(b.level + 1, 6), null, text());
    case 'quote': return h('blockquote', null, inner());
    case 'bullets': return h('ul', null, inner());
    case 'numbers': return h('ol', { start: b.level }, inner());
    case 'item': return h('li', null, inner());
    case 'code': return h('pre', { tabIndex: 0 }, b.text.map(t => t.text));
    case 'rule': return h('hr');
    case 'table': return h('div', { class: 'wide' }, h('table', null, inner()));
    case 'header': return h('tr', null, b.blocks.map(c => h('th', null, c.text.map(run))));
    case 'row': return h('tr', null, inner());
    case 'cell': return h('td', null, text());
    default: return h('p', null, text());
  }
};
const run = t => {
  let el = t.text.split('\n').flatMap((part, i) => i ? [h('br'), part] : [part]);
  if (t.code) el = h('code', null, el);
  if (t.bold) el = h('strong', null, el);
  if (t.italic) el = h('em', null, el);
  if (t.struck) el = h('s', null, el);
  return t.url ? h('a', { href: t.url, target: '_blank', rel: 'noopener noreferrer' }, el) : el;
};

/** Shows a PDF, Markdown or text document. The server sends Markdown as plain blocks, so nothing in the file becomes HTML. */
export async function read(params, id) {
  const { attachment: a, device: d, reader } = await get('/attachments/' + id);
  const file = `api/attachments/${id}/file`;
  const head = (...tools) => h('div', { class: 'head' }, h('a', { class: 'button plain icon', href: '#/device/' + d.id, 'aria-label': 'Back', title: 'Back to the device' }, icon('back')), h('h1', null, a.caption ?? a.fileName),
    h('span', { class: 'muted grow' }, [deviceName(d), a.caption && a.fileName, size(a.size), date(a.createdAt)].filter(Boolean).join(', ')), ...tools, h('a', { class: 'button', href: file }, icon('download'), 'Download'));
  if (reader === 'Pdf') {
    if (navigator.pdfViewerEnabled === false) return h('div', { class: 'page' }, head(), h('div', { class: 'empty panel' }, 'This browser cannot show PDF files in a page. Download the file to read it.'));
    return h('div', { class: 'page reader' }, head(h('a', { class: 'button', href: file + '?view=true', target: '_blank', rel: 'noopener' }, icon('open'), 'New tab')), h('iframe', { class: 'panel', src: file + '?view=true', title: a.caption ?? a.fileName }));
  }
  if (reader === 'None') return h('div', { class: 'page' }, head(), h('div', { class: 'empty panel' }, 'This type of file cannot be shown here. Download it to open it.'));
  const { text, blocks } = await get(`/attachments/${id}/text`);
  const count = h('span', { class: 'muted small' });
  const shown = text?.split('\n'); if (shown?.at(-1) === '') shown.pop();
  const lines = shown?.slice(0, 20000);
  const body = blocks ? h('article', { class: 'panel doc' }, blocks.map(block)) : h('div', { class: 'panel code', tabIndex: 0 }, h('ol', null, lines.map(l => h('li', null, l))));
  const parts = blocks ? [...body.children] : [...body.firstChild.children];
  let hits = [], at = -1;
  const step = by => { if (hits.length) { at = (at + by + hits.length) % hits.length; hits[at].scrollIntoView({ block: 'center' }); } };
  const find = h('input', { type: 'search', placeholder: 'Find', 'aria-label': 'Find in this document', onkeydown: e => { if (e.key === 'Enter') step(e.shiftKey ? -1 : 1); }, oninput: () => {
    const q = find.value.toLowerCase(); parts.forEach(p => p.classList.remove('hit'));
    hits = q ? parts.filter(p => p.textContent.toLowerCase().includes(q)) : []; hits.forEach(p => p.classList.add('hit')); at = -1; count.textContent = q ? plural(hits.length, 'place') : ''; step(1);
  } });
  return h('div', { class: 'page' }, head(h('div', { class: 'search' }, icon('search'), find), count),
    shown && shown.length > lines.length && h('div', { class: 'note warning' }, `Only the first ${lines.length.toLocaleString()} of ${shown.length.toLocaleString()} lines are shown. Download the file to see the rest.`), body);
}
