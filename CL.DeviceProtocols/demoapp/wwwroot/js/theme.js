// Before anything is drawn, so that a dark page never flashes white. "auto" follows the system.
(function () {
  const dark = matchMedia('(prefers-color-scheme: dark)');
  const use = () => {
    const wanted = localStorage.getItem('theme') || 'auto';
    document.documentElement.dataset.bsTheme = wanted === 'auto' ? (dark.matches ? 'dark' : 'light') : wanted;
  };
  use();
  dark.addEventListener('change', use);
  window.setTheme = name => { localStorage.setItem('theme', name); use(); };
  window.getTheme = () => localStorage.getItem('theme') || 'auto';
})();
