// Runs before the page is drawn, so that the wrong colours never flash up.
(() => {
  const saved = localStorage.getItem('theme');
  const dark = saved ? saved === 'dark' : !matchMedia('(prefers-color-scheme: light)').matches;
  document.documentElement.dataset.theme = dark ? 'dark' : 'light';
})();
