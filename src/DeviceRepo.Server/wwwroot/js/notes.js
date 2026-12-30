import { h, fill, api, button, dialog, confirm, fileInput, size, toast } from './ui.js';
import { markdown } from './reader.js';

const most = 64 * 1024;
const bytes = text => new TextEncoder().encode(text).length;

/** Writes the notes of a device in Markdown. The server draws the preview, so it looks exactly like the saved notes. */
export function editNotes(d) {
  const text = h('textarea', { class: 'write', name: 'notes', 'aria-label': 'Notes about this device', placeholder: 'What others should know about this device', oninput: () => count() });
  text.value = d.notes ?? '';
  const first = text.value;
  const preview = h('div', { class: 'write doc notes', hidden: true, tabIndex: 0, 'aria-label': 'Preview' });
  const room = h('span', { class: 'small' });
  const count = () => { const n = bytes(text.value); room.textContent = `${size(n)} of 64 KB`; room.className = 'small ' + (n > most ? 'toomuch' : 'muted'); };
  const show = async () => { fill(preview, markdown(await api('POST', '/notes/preview', { notes: text.value }))); };
  const look = button('Preview', async () => {
    if (preview.hidden) await show();
    preview.hidden = !preview.hidden; text.hidden = !preview.hidden;
    look.textContent = preview.hidden ? 'Preview' : 'Write';
    if (preview.hidden) text.focus();
  });
  const input = fileInput(false, async ([file]) => {
    try {
      if (file.size > most) throw new Error(`${file.name} is larger than 64 KB. Add it as a document instead.`);
      const added = (await file.text()).replace(/\r\n?/g, '\n');
      if (added.includes('\0')) throw new Error(`${file.name} is not a text file.`);
      text.value = text.value.trim() ? text.value.trimEnd() + '\n\n' + added : added;
      count();
      if (!preview.hidden) await show();
    } catch (e) { toast(e.message, true); }
  }, '.md,.markdown,.txt');
  count();
  return dialog({
    title: 'Notes', big: true,
    body: [h('div', { class: 'row' }, look, input, button('Open a file', () => input.click(), { title: 'Add the text of a Markdown file' }), h('div', { class: 'grow' }), room), text, preview,
      h('p', { class: 'mono small muted pre' }, '# Heading   **bold**   - list   1. steps   [link](https://…)   | table |')],
    submit: () => api('PATCH', '/devices/' + d.id, { notes: text.value, notesFrom: d.notes ?? '' }),
    leave: async () => text.value === first || await confirm('Leave without saving?', 'Your changes to these notes will be lost.', 'Leave'),
  });
}
