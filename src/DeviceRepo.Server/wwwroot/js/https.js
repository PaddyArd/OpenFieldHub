import { h, button, get, api, dialog, confirm, field, date, toast, files, block } from './ui.js';
import { refresh } from './main.js';

/** HTTPS: the certificate, and whether HTTP stays on. Everything that changes something needs HTTPS itself. */
export async function connection() {
  const { status: s, viaHttps } = await get('/https');
  const title = h('div', { class: 'head' }, h('h1', { class: 'grow' }, 'Connection'));
  if (!s.available) return h('div', { class: 'page narrow' }, title, h('div', { class: 'note' }, 'This server has no HTTPS port. Its settings leave it to a proxy, or were made for development.'));
  const c = s.certificate, address = `https://${location.hostname}:${s.port}`;
  const days = Math.floor((new Date(c.until) - Date.now()) / 864e5);
  const fits = c.names.some(n => n.toLowerCase() === location.hostname.toLowerCase().replace(/^\[|\]$/g, '') || (n.startsWith('*.') && location.hostname.toLowerCase().split('.').slice(1).join('.') === n.slice(2).toLowerCase()));

  const changed = 'Browsers and apps that do not trust the new certificate by themselves show a warning, and people have to compare the fingerprint and confirm it.';
  const done = text => { toast(text + ' Reload the page if it stops responding.'); refresh(); };
  const load = () => dialog({
    title: 'Load a certificate', action: 'Load', body: [
      h('p', null, 'Choose a .pfx or .p12 file, or the .pem or .crt files with the certificate, its private key and any intermediate certificates.'),
      h('label', { class: 'field' }, h('span', null, 'Files'), h('input', { type: 'file', name: 'files', multiple: true, required: true, accept: '.pfx,.p12,.pem,.crt,.cer,.key' })),
      field('Password, if the file or the key has one', 'password', '', { type: 'password', autocomplete: 'off' }), h('p', { class: 'muted small' }, changed)],
    submit: (v, form) => api('POST', '/https/certificate', files('files', form.querySelector('input[type=file]').files, { password: v.password })),
  }).then(r => r && done('The certificate is in use.'));
  const make = () => dialog({
    title: 'Make a new self-signed certificate', action: 'Make', danger: true, body: [
      field('Names and IP addresses of this server, one on each line', 'names', [...new Set([location.hostname, ...(s.ownCertificate ? [] : c.names)])].filter(n => n !== 'localhost').join('\n'), { rows: 3 }), h('p', { class: 'muted small' }, changed)],
    submit: v => api('POST', '/https/self-signed', { names: v.names.split(/[\s,;]+/).filter(Boolean) }),
  }).then(r => r && done('The new certificate is in use.'));
  const goBack = async () => { if (await confirm('Go back to the self-signed certificate?', 'The loaded certificate is no longer used. ' + changed, 'Go back')) { await api('POST', '/https/self-signed', {}); done('The self-signed certificate is in use.'); } };
  const httpOff = async () => {
    if (!s.httpOff && !await confirm('Turn off HTTP?', `The server then answers only at ${address}. Apps that are connected with an http address stop syncing until people connect them again with the https address. Their work stays on their computers.`, 'Turn off HTTP')) return;
    await api('PUT', '/https/http', { off: !s.httpOff });
    toast(s.httpOff ? 'HTTP is on.' : 'HTTP is off.'); refresh();
  };
  const redirect = async () => { await api('PUT', '/https/http', { redirect: !s.redirect }); toast(s.redirect ? 'Browsers may stay on HTTP.' : 'Browsers are now sent to HTTPS.'); refresh(); };
  const only = b => { b.disabled = !viaHttps; return b; };

  return h('div', { class: 'page narrow' }, title,
    !viaHttps && h('div', { class: 'note warning' }, 'You are using HTTP, so what you send can be read on the network. To change anything here, open ', h('a', { href: address + '/#/connection' }, address), ' and sign in there. With a self-signed certificate the browser shows a warning first.'),
    h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'Certificate'), h('span', { class: 'tag' + (s.ownCertificate ? ' ok' : '') }, s.ownCertificate ? 'Loaded' : 'Self-signed')),
      h('div', { class: 'pad col' },
        days < 0 ? h('div', { class: 'note error' }, 'This certificate has expired.') : days < 30 && h('div', { class: 'note warning' }, `This certificate expires in ${days} days.`),
        s.ownCertificate && !fits && h('div', { class: 'note warning' }, `This certificate was not issued for ${location.hostname}, so browsers and apps warn at this address.`),
        block([['Issued to', c.subject], ['Issued by', c.issuer], ['Names', c.names.join(', '), 'wide'], ['Valid from', date(c.from)], ['Valid until', date(c.until)], ['SHA-256 fingerprint', c.fingerprint, 'mono wide']]),
        !s.ownCertificate && h('p', { class: 'muted' }, 'The server made this certificate itself. Traffic is encrypted, but browsers warn because no authority vouches for the server. Apps show this fingerprint once and ask whether it is right.'),
        h('div', { class: 'row wrap' }, only(button('Load a certificate', load, { kind: 'primary', icon: 'upload' })), only(s.ownCertificate ? button('Go back to self-signed', goBack) : button('Make a new one', make)),
          h('a', { class: 'button', href: 'api/https/certificate', download: '' }, 'Download certificate')))),
    h('section', { class: 'panel' }, h('header', null, h('h2', { class: 'grow' }, 'HTTP'), h('span', { class: 'tag' + (s.httpOff ? ' ok' : ' warn') }, s.httpOff ? 'Off' : 'On')),
      h('div', { class: 'pad col' }, h('p', null, s.httpOff ? 'The server answers only over HTTPS.' : 'The server also answers over HTTP, without encryption. Move the apps to the https address before you turn it off.'),
        !s.httpOff && h('p', null, s.redirect ? `Browsers that open the http address are sent to ${address}. The apps are not.` : `Browsers that open the http address stay there. You can send them to ${address} if that address works from everyone's computer.`),
        h('div', { class: 'row' }, only(button(s.httpOff ? 'Turn on HTTP' : 'Turn off HTTP', httpOff, { kind: s.httpOff ? '' : 'danger' })), !s.httpOff && only(button(s.redirect ? 'Let browsers stay on HTTP' : 'Send browsers to HTTPS', redirect))))));
}
