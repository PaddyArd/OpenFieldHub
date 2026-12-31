import { h, fill, button, api, get, confirm } from './ui.js';
import { navigate } from './main.js';

/** When the visitor's own copy ends, or 0 as long as they changed nothing. The server says so with every answer. */
let ends = 0, draw = () => {}, timer;
document.addEventListener('democopy', e => { if (e.detail !== ends) { ends = e.detail; draw(); } });

/** Says on every page that this is a demo, and what becomes of the changes. */
export function demoBanner() {
  const text = h('span', { class: 'grow' }), again = h('span'), privacy = h('span');
  let minutes = 120;
  draw = () => {
    clearTimeout(timer);
    if (ends) timer = setTimeout(() => { ends = 0; draw(); navigate('browse'); }, Math.max(0, ends - Date.now()) + 1000);
    fill(text, h('strong', null, 'Demo. '), 'The vendor and the devices are made up. ', ends
      ? `Only you see your changes. They are deleted at ${new Date(ends).toLocaleTimeString(undefined, { timeStyle: 'short' })}. Do not enter anything personal or confidential.`
      : `Try to edit something: only you see your changes, and they are deleted after ${minutes % 60 ? minutes + ' minutes' : minutes === 60 ? 'an hour' : minutes / 60 + ' hours'}. Do not enter anything personal or confidential.`);
    fill(again, ends > 0 && button('Start again', async () => { if (await confirm('Start again?', 'Everything that you changed in the demo is deleted now.', 'Start again')) { await api('DELETE', '/demo'); navigate('browse'); } }));
  };
  draw();
  get('/demo').then(d => { minutes = d.minutes; fill(privacy, d.privacy && h('a', { href: d.privacy, target: '_blank', rel: 'noopener noreferrer' }, 'Privacy')); draw(); }, () => {});
  return h('div', { class: 'demo', role: 'note' }, text, again, privacy, h('a', { class: 'button primary', href: 'https://openfieldhub.dev/', target: '_blank', rel: 'noopener noreferrer' }, 'Run your own'));
}
