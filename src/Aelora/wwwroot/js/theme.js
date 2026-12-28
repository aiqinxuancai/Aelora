(() => {
  let theme = 'auto';
  try {
    theme = localStorage.getItem('aelora.theme');
    if (theme === null) {
      theme = localStorage.getItem('aria2fast.theme');
      if (theme !== null) {
        try {
          localStorage.setItem('aelora.theme', theme);
        } catch {}
      }
    }
    theme ||= 'auto';
  } catch {
    theme = 'auto';
  }
  const media = matchMedia('(prefers-color-scheme: dark)');
  const apply = () => {
    document.documentElement.dataset.theme = theme === 'auto' ? (media.matches ? 'dark' : 'light') : theme;
    document.querySelector('meta[name=theme-color]').content =
      document.documentElement.dataset.theme === 'dark' ? '#17171d' : '#ffffff';
    document.documentElement.style.colorScheme = document.documentElement.dataset.theme;
    document.dispatchEvent(new CustomEvent('aelora-theme', { detail: document.documentElement.dataset.theme }));
  };
  window.setTheme = value => {
    theme = ['auto', 'light', 'dark'].includes(value) ? value : 'auto';
    try {
      localStorage.setItem('aelora.theme', theme);
    } catch {}
    apply();
  };
  window.getTheme = () => theme;
  media.addEventListener('change', apply);
  apply();
})();
