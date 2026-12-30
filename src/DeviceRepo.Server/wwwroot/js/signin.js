import { h, fill, api, get, field, themed } from './ui.js';
import { state, secure } from './main.js';

const problems = {
  expired: 'That took too long, or was begun in another browser. Try again.', cancelled: 'You did not finish signing in there.', failed: 'The other service did not answer as it should. Try again later.',
  waiting: 'Your account waits for an administrator to approve it. You can sign in after that.',
  blocked: 'This account is blocked. Ask an administrator.', unknown: 'There is no account here for that, and this server does not let people sign up.',
};
/** What can be opened without being signed in. The words are the start of the address. */
export const entries = ['signin', 'signup', 'forgot', 'join', 'reset'];
const newPassword = label => field(label, 'password', '', { type: 'password', autocomplete: 'new-password', required: true, minLength: 10, maxLength: 200 });
const plain = (text, to) => h('a', { class: 'small', href: '#/' + to }, text);

/** Shows one of the forms. `done` gets the person who is signed in then, `visit` lets someone look around. */
export async function entry(root, what, arg, done, visit) {
  const options = await get('/auth/options').catch(() => ({ providers: [], unknown: true }));
  const page = (title, text, inputs, action, submit, more) => {
    const error = h('div', { class: 'note error', hidden: true, role: 'alert' });
    const form = h('form', { class: 'panel', onsubmit: async e => {
      e.preventDefault(); error.hidden = true; form.querySelector('button[type=submit]').disabled = true;
      try { await submit(Object.fromEntries(new FormData(form))); }
      catch (x) { error.textContent = x.message; error.hidden = false; form.querySelector('button[type=submit]').disabled = false; }
    } }, themed('logo-tall', 'logo', 'OpenFieldHub'), title && h('h1', null, title), text && h('p', null, text), inputs,
      inputs && secure() && h('div', { class: 'note warning' }, 'This page is not encrypted, so others on the network could read your password. ', h('a', { href: secure() }, 'Open the encrypted page'), '. The browser may show a warning first.'),
      error, action && h('button', { class: 'primary', type: 'submit' }, action), more,
      options.privacy && h('p', { class: 'small muted' }, h('a', { href: options.privacy, target: '_blank', rel: 'noopener noreferrer' }, 'Privacy notice'), ' says what this server keeps about you.'));
    fill(root, h('div', { class: 'login' }, form));
    form.querySelector('input')?.focus();
  };
  const back = plain('Back to signing in', 'signin');
  const services = verb => options.providers.map(p => h('a', { class: 'button', href: 'api/auth/with/' + p.id }, `${verb} with ${p.name}`));
  const sent = text => page('Look at your mail', text, null, null, null, back);
  const mail = () => field('Email address', 'email', '', { type: 'email', autocomplete: 'email', required: true, maxLength: 254 });

  if (what === 'signup' && options.signUp) return page('Sign up', [options.mail && 'You get a link by email, to choose your name and password. ', options.approval && 'An administrator has to approve your account before you can sign in.'], options.mail && mail(), options.mail && 'Send the link',
    async v => { await api('POST', '/auth/signup', v); sent('If the address is right, a mail is on its way. Its link works for 24 hours. Look in the spam folder too.'); }, [options.providers.length > 0 && h('div', { class: 'other' }, services('Sign up')), back]);
  if (what === 'forgot' && options.mail) return page('Forgot password', 'You get a link by email, to choose a new one. This works if you signed up with an email address.', mail(), 'Send the link',
    async v => { await api('POST', '/auth/forgot', v); sent('If there is an account with this address, a mail is on its way. Its link works for an hour.'); }, back);
  // Without them the page would not know what to ask for, and the server would refuse the account.
  if (what === 'join' && options.unknown) return page('Something went wrong', 'The server did not say what it needs for an account. Load this page again in a moment.', null, null, null, back);
  if (what === 'join') return page('Choose your name', 'Others can see this name, so it does not have to be your real one. It cannot be changed later.',
    [field('User name', 'userName', '', { autocomplete: 'username', required: true, minLength: 3, maxLength: 40 }), arg && newPassword('Password, at least 10 characters'),
      options.approval && [field('Who are you?', 'about', '', { required: true, minLength: 2, maxLength: 200, autocomplete: 'off', placeholder: 'Your name and company' }), h('p', { class: 'small muted' }, 'So that an administrator can recognise you. Only administrators see this, and it is deleted once they decide.')]], options.approval ? 'Ask for the account' : 'Create the account',
    async v => { const user = await api('POST', '/auth/join', { ...v, token: arg });
      if (user.waiting) { history.replaceState(null, '', '#/signin'); return page('Almost done', ['An administrator has to approve your account now. ', arg ? 'You get a mail when it is approved.' : 'Come back later and sign in the same way to see whether that is done.', ' If nobody decides within 30 days, your details are deleted.'], null, null, null, h('a', { class: 'small', href: '#/signin/again' }, 'Back to signing in')); }
      history.replaceState(null, '', '#/browse'); done(user); }, back);
  if (what === 'reset') return page('New password', 'You are signed out everywhere when you save it.', newPassword('New password, at least 10 characters'), 'Save',
    async v => { await api('POST', '/auth/reset', { ...v, token: arg }); history.replaceState(null, '', '#/signin'); page('Password saved', 'Sign in with your new password.', null, null, null, h('a', { class: 'button', href: '#/signin/again' }, 'Sign in')); }, back);

  page(null, problems[arg] && h('span', { class: 'note error', role: 'alert' }, problems[arg]),
    [field('User name', 'userName', '', { autocomplete: 'username', required: true }), field('Password', 'password', '', { type: 'password', autocomplete: 'current-password', required: true })], 'Sign in',
    async v => { const user = await api('POST', '/auth/login', v); done(user); },
    [(options.signUp || options.mail) && h('div', { class: 'row between' }, options.signUp && plain('Sign up', 'signup'), options.mail && plain('Forgot password', 'forgot')),
      (options.providers.length > 0 || state.visitors) && h('div', { class: 'other' }, services('Sign in'), state.visitors && h('button', { type: 'button', onclick: visit }, 'Look around without signing in'))]);
}
