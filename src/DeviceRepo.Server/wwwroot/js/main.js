import { h, fill, icon, get, api, toast, themed } from './ui.js';
import { entry, entries } from './signin.js';
import { browse } from './browse.js';
import { device, compare } from './device.js';
import { projects, project } from './projects.js';
import { read } from './reader.js';
import { connection } from './https.js';
import { basket, showCount } from './basket.js';
import { upload, linkBuilder, users, account } from './tools.js';
import { apps, updates } from './updates.js';
import { requests } from './versions.js';
import { submissions } from './submissions.js';
import { catalogues } from './catalogues.js';
import { recycled, audit } from './recycle.js';
import { demoBanner } from './demo.js';
import { snapshots, needsCare } from './snapshots.js';

/** `user.visitor` is set for someone who looks around without signing in. The server decides what they get; the page only leaves out what they cannot use. */
export const state = {
  user: null, httpsPort: null, visitors: false, mode: 'workspace',
  /** Whether this server has projects and what belongs to them. A catalogue has none. */
  get projects() { return this.mode !== 'catalogue' && !!this.user && !this.user.visitor; },
  /** Whether this person may change the library. In a catalogue only administrators do. */
  get edits() { return !!this.user && !this.user.visitor && (this.mode !== 'catalogue' || this.user.isAdmin); },
  /** A demo, where everyone changes a copy of their own. It takes no files and has no accounts. */
  get demo() { return this.mode === 'demo'; },
  /** Whether this person may add files, pictures, manuals and links. */
  get adds() { return this.edits && !this.demo; },
};
const visitor = { userName: null, isAdmin: false, visitor: true };
const forVisitors = ['browse', 'device', 'compare', 'read', 'basket'];
const notInCatalogue = ['projects', 'project', 'link', 'apps', 'requests', 'catalogues'], onlyInCatalogue = ['submissions'], notInDemo = ['upload', 'link', 'account', 'apps', 'requests', 'catalogues', 'submissions'];
/** The https address of this page if it was opened over http and the server has one. */
export const secure = () => location.protocol === 'http:' && state.httpsPort ? `https://${location.hostname}:${state.httpsPort}` : null;
/** Where this server is, for the apps. A proxy can have it under a path. */
export const address = () => secure() ?? new URL('.', location.href).href.replace(/\/$/, '');
const root = document.getElementById('app');
const views = { browse, device, compare, projects, project, read, upload, link: linkBuilder, users, connection, account, apps, updates, recycled, audit, requests, submissions, catalogues, snapshots, basket };

/** An entry of the menu. `first` ones stay in view on a phone, the others open with More. */
const go = (to, label, i, first) => h('a', { href: '#/' + to, 'data-view': to, title: label, class: first ? 'first' : '' }, icon(i), h('span', { class: 'label' }, label));
const narrow = matchMedia('(max-width: 1000px)');
let main, menu, news, asked, people, copies;
function frame() {
  main = h('main', { tabIndex: -1 });
  // Slim when someone chose so, or in a small window while they chose nothing.
  const slim = () => (localStorage.getItem('slim') ?? (narrow.matches ? '1' : '0')) === '1';
  const box = h('div', { class: 'frame' + (slim() ? ' slim' : '') });
  narrow.onchange = () => box.classList.toggle('slim', slim());
  const collapse = h('button', { class: 'collapse', title: 'Collapse the menu', 'aria-label': 'Collapse the menu', onclick: () => localStorage.setItem('slim', box.classList.toggle('slim') ? 1 : 0) }, icon('menu'), h('span', { class: 'label' }, 'Collapse'));
  const theme = h('button', { title: 'Light or dark', 'aria-label': 'Light or dark', onclick: () => {
    const next = document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark';
    document.documentElement.dataset.theme = next; localStorage.setItem('theme', next);
  } }, icon('theme'), h('span', { class: 'label' }, 'Light or dark'));
  const more = h('button', { class: 'more first', 'aria-expanded': 'false', onclick: () => more.setAttribute('aria-expanded', String(menu.classList.toggle('open'))) }, icon('more'), h('span', { class: 'label' }, 'More'));
  menu = h('nav', { class: 'side', 'aria-label': 'Main' },
    h('div', { class: 'brand' }, themed('logo', '', 'OpenFieldHub'), themed('mark', 'mark', 'OpenFieldHub')),
    state.user.visitor ? [go('browse', 'Library', 'browse', true), go('basket', 'Basket', 'basket', true), go('compare', 'Compare', 'compare'), h('div', { class: 'grow' }), h('button', { class: 'first', title: 'Sign in', onclick: () => signIn() }, icon('account'), h('span', { class: 'label' }, 'Sign in'))]
      : [go('browse', 'Library', 'browse', true), state.projects && go('projects', 'Projects', 'project', true), go('basket', 'Basket', 'basket', true), go('compare', 'Compare', 'compare'), state.adds && go('upload', 'Add files', 'add', true), state.mode === 'catalogue' && !state.user.isAdmin && go('submissions', 'Submit files', 'request', true), state.projects && !state.demo && go('catalogues', 'Catalogues', 'catalogue'), state.projects && !state.demo && go('link', 'PROFIBUS link', 'link'), state.edits && go('recycled', 'Recycle bin', 'trash'),
        h('div', { class: 'grow' }), state.projects && !state.demo && go('apps', 'Get the app', 'download'), state.user.isAdmin && [asked = state.projects ? go('requests', 'Requests', 'request') : go('submissions', 'Submissions', 'request'), people = go('users', 'Users', 'users'), go('audit', 'Audit trail', 'document'), go('connection', 'Connection', 'lock'), copies = go('snapshots', 'Backups', 'copy'), news = go('updates', 'Updates', 'update')], !state.demo && go('account', state.user.userName, 'account')], theme, collapse, more);
  fill(root, state.demo && demoBanner(), add2(box, h('div', { class: 'top' }, themed('logo', '', 'OpenFieldHub')), menu, main));
  showCount();
  if (state.user.isAdmin) lookForRequests();
  if (state.user.isAdmin) get('/updates').then(u => { if (u.latest?.newer) { news.classList.add('new'); news.title = `Version ${u.latest.version} is available`; } }, () => {});
  if (state.user.isAdmin) get('/snapshots').then(s => { if (needsCare(s)) { copies.classList.add('new', 'bad'); copies.title = 'The backups need a look'; } }, () => {});
}
/** Marks the menu entry while someone waits for an administrator to decide. */
export function lookForRequests() {
  if (!state.user?.isAdmin) return;
  const mark = (entry, name, n) => { entry.classList.toggle('new', n > 0); entry.classList.toggle('bad', n > 0); entry.title = n ? `${name}: ${n} to decide` : name; };
  get('/info').then(i => { mark(asked, state.projects ? 'Requests' : 'Submissions', i.openRequests); mark(people, 'Users', i.waitingSignUps); }, () => {});
}
setInterval(lookForRequests, 120000);
const add2 = (el, ...c) => { el.append(...c); return el; };

let turn = 0;
async function route() {
  // A link from a mail also opens where someone is signed in.
  if (state.user && !state.user.visitor && ['signin', 'signup', 'forgot'].includes(place()[0])) return navigate('browse');
  if (!state.user || entries.includes(place()[0])) return signIn();
  const [path, query = ''] = location.hash.replace(/^#\/?/, '').split('?');
  const [view, ...rest] = path.split('/');
  const name = views[view] && !(state.mode === 'catalogue' ? notInCatalogue : state.demo ? notInDemo : onlyInCatalogue).includes(view) ? view : 'browse';
  if (state.user.visitor && !forVisitors.includes(name)) return signIn();
  menu.classList.remove('open'); menu.querySelector('.more').setAttribute('aria-expanded', 'false');
  document.querySelectorAll('nav.side a').forEach(a => { const on = a.dataset.view === ({ device: 'browse', read: 'browse', project: 'projects' }[name] ?? name); a.classList.toggle('on', on); on ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current'); });
  const mine = ++turn;
  try {
    const page = await views[name](new URLSearchParams(query), ...rest.map(decodeURIComponent));
    if (mine === turn) { fill(main, page); main.scrollTop = 0; }
  } catch (e) {
    if (mine === turn && state.user) fill(main, h('div', { class: 'page' }, h('div', { class: 'note error' }, e.message), h('div', null, h('a', { href: '#/browse' }, 'Back to all devices'))));
  }
}
export const refresh = route;
export function navigate(to) { if (location.hash === '#/' + to) route(); else location.hash = '#/' + to; }

const place = () => location.hash.replace(/^#\/?/, '').split(/[/?]/);
function signIn() {
  state.user = null;
  const [what, arg] = place();
  entry(root, what, entries.includes(what) ? arg : null, user => { state.user = user; frame(); if (entries.includes(place()[0])) navigate('browse'); else route(); }, visit);
}
function visit() {
  state.user = visitor; frame();
  if (forVisitors.includes(location.hash.replace(/^#\/?/, '').split(/[/?]/)[0])) route(); else navigate('browse');
}
export async function signOut() { await api('POST', '/auth/logout'); signIn(); }

document.addEventListener('signedout', () => { if (state.user) { const was = state.user; if (was.visitor) state.visitors = false; signIn(); toast(was.visitor ? 'Sign in to use this server.' : 'Your sign-in has ended. Sign in again.', true); } });
document.addEventListener('answeredasvisitor', () => { if (state.user && !state.user.visitor) document.dispatchEvent(new Event('signedout')); });
addEventListener('hashchange', route);
addEventListener('dragover', e => e.preventDefault());
addEventListener('drop', e => e.preventDefault());
const info = await get('/info');
state.httpsPort = info.httpsPort; state.visitors = info.visitors; state.mode = info.mode;
if (info.userName && !['join', 'reset'].includes(place()[0])) { state.user = { userName: info.userName, isAdmin: info.isAdmin }; frame(); route(); }
else if (entries.includes(place()[0])) signIn();
else if (state.visitors && forVisitors.concat('', state.mode === 'catalogue' ? notInCatalogue : []).includes(location.hash.replace(/^#\/?/, '').split(/[/?]/)[0])) visit();
else signIn();
