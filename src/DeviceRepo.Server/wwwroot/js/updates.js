import { h, fill, button, get, api, confirm, date, size } from './ui.js';
import { state, secure, address } from './main.js';

const kinds = {
  'windows-setup': ['Windows', 'Setup, for most people'], 'windows-portable': ['Windows', 'Zip, to run without installing'], 'linux-deb': ['Debian and Ubuntu', 'The app'],
  'linux-readers': ['Debian and Ubuntu', 'Readers for manuals in the app, optional'], 'linux-tar': ['Other Linux systems', 'Archive, to run without installing'],
};

/** The apps that match this server. */
export async function apps() {
  const { version, files } = await get('/apps');
  return h('div', { class: 'page narrow' }, h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Get the app')),
    h('p', { class: 'muted' }, 'The app works without a network and syncs with this server. Connect it to ', h('span', { class: 'mono' }, address()), ' with the same user name and password as here.'),
    files.length > 0 && secure() && h('div', { class: 'note warning' }, 'Installers are only given out over HTTPS, so that nobody can exchange them on the way. ', h('a', { href: secure() + '/#/apps' }, 'Open the encrypted page'), ' and sign in there.'),
    files.length === 0 ? h('div', { class: 'note warning' }, state.user.isAdmin ? ['The server has no apps to offer yet. ', h('a', { href: '#/updates' }, 'Updates'), ' says why.'] : 'The server has no apps to offer yet. Ask your administrator for the installer.')
      : h('section', { class: 'panel list' }, h('header', null, h('h2', null, 'Version ' + version)), h('table', null, h('tbody', null, files.map(f => { const [system, what] = kinds[f.kind] ?? ['Other', f.name]; return h('tr', null, h('td', null, system), h('td', null, what), h('td', { class: 'tight muted small' }, size(f.size)), h('td', { class: 'tight' }, !secure() && h('a', { class: 'button', href: 'api/apps/' + encodeURIComponent(f.name), download: f.name, 'aria-label': `Download ${f.name}` }, 'Download'))); })))),
    files.length > 0 && h('p', { class: 'muted' }, 'To update, close the app and install the new version over the old one. The library on your computer stays. On Debian and Ubuntu, install a package with ', h('span', { class: 'mono' }, 'sudo apt install ./<file>'), '.'));
}

const steps = { Idle: 'Starting', Checking: 'Checking the new version', Stopping: 'Stopping the server', BackingUp: 'Making a backup', Installing: 'Installing the new version', Starting: 'Starting the new version', GoingBack: 'Going back to the old version' };
const wait = ms => new Promise(r => setTimeout(r, ms));

/** New versions of the server, for administrators. */
export async function updates() {
  const page = h('div', { class: 'page narrow' });
  const before = await get('/updates');
  draw(before);
  if (busy(before)) follow(before);
  return page;

  function busy(u) { return !!(u.work && !u.work.error) || !!u.last?.busy; }

  /** Watches a running update. The server is away for a part of it, so errors are expected. */
  async function follow(first) {
    let last = first, away = 0;
    await wait(0); // The page is put in place after this function returns.
    while (page.isConnected && state.user) {
      const step = last.last?.busy ? steps[last.last.step] : last.work?.waiting ? 'Handing over to the update helper' : last.work ? `Downloading version ${last.work.version}, ${last.work.percent}%` : null;
      fill(page, head(), h('section', { class: 'panel pad col' }, h('h2', null, 'The server is being updated'), h('p', { role: 'status' }, away ? 'The server is away while the backup is made and the new version starts.' : step + '.'),
        !away && last.work && !last.work.waiting && h('progress', { max: 100, value: last.work.percent, 'aria-label': 'Download' }),
        h('p', { class: 'muted' }, away > 240 ? 'This takes longer than usual. A large library needs more time for its backup. If the server does not return, look at "docker compose logs updater" on it.' : 'You can leave this page open. Nobody can use the web page or sync until the server is back, and the apps keep working offline.')));
      await wait(2000);
      try {
        const response = await fetch('api/updates');
        if (!response.ok) throw new Error();
        last = await response.json(); away = 0;
        // A new version may have a new page, so load it.
        if (last.version !== first.version) { location.reload(); return; }
        if (!busy(last)) { draw(last); return; }
      } catch { away += 2; }
    }
  }

  function head(u) {
    return h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Updates'), u?.hasToken && button('Look for updates', async () => draw(await api('POST', '/updates/check')), { icon: 'update' }));
  }

  function draw(u) {
    const l = u.latest, end = u.last && !u.last.busy ? u.last : null;
    const start = async () => {
      const ok = await confirm(`Update the server to version ${l.version}?`, `The server makes a backup and is away for some minutes. If the new version does not start, the old one comes back with the library as it is now.${l.appsStop ? ' People have to update their apps before they can sync again.' : ''}`, 'Back up and update', false);
      if (!ok) return;
      follow(await api('POST', '/updates/start', { version: l.version }));
    };
    fill(page, head(u),
      u.work?.error && h('div', { class: 'note error', role: 'alert' }, `The update did not start. ${u.work.error}`),
      end && h('div', { class: 'note ' + (end.step === 'Failed' ? 'error' : 'info') }, end.step === 'Failed' ? `The update to version ${end.version} on ${date(end.finishedAt)} failed. ${end.message}` : `Updated from version ${end.from} to ${end.version} on ${date(end.finishedAt)} by ${end.by}. ${end.message ?? ''}`, end.backup && ` Backup: ${end.backup}.`),
      h('section', { class: 'panel pad col' }, h('h2', null, `This server runs version ${u.version}`),
        !u.hasToken ? h('p', null, 'It cannot look for new versions yet. Set UPDATE_TOKEN in the settings on the server to turn this on. The server guide describes it under "Update".')
          : u.problem ? h('div', { class: 'note warning' }, u.problem)
          : !l ? h('p', { class: 'muted' }, 'Looking for new versions.')
          : !l.newer ? h('p', null, 'This is the newest version.') : null,
        u.checkedAt && h('p', { class: 'muted small' }, `Last looked on ${date(u.checkedAt)}. The server looks twice a day, and only installs something when you say so.`)),
      l?.newer && h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, `Version ${l.version} is available`), !l.byHand && u.helper && button('Update', start, { kind: 'primary' })),
        h('div', { class: 'pad col' }, l.publishedAt && h('p', { class: 'muted small' }, `Published on ${date(l.publishedAt)}`),
          l.byHand ? h('div', { class: 'note warning' }, 'This version changes how the server is set up, so it has to be installed by hand. The server guide describes it under "Update".')
            : !u.helper && h('div', { class: 'note warning' }, 'The update helper is not running, so there is no Update button. The server guide describes how to turn it on, and how to update by hand, under "Update".'),
          l.appsStop && h('div', { class: 'note warning' }, 'The apps that people use now cannot sync with this version. They get a notice with a download, and keep their work until they are updated.'),
          l.notes && h('div', { class: 'pre' }, l.notes))),
      h('section', { class: 'panel pad col' }, h('h2', null, 'Apps'), h('p', null, u.apps && state.projects ? ['The apps of this version can be downloaded under ', h('a', { href: '#/apps' }, 'Get the app'), '.'] : u.appsProblem ?? (u.hasToken ? 'The apps for this version are being downloaded.' : 'With UPDATE_TOKEN set, the server also offers the apps that match it.'))));
  }
}
