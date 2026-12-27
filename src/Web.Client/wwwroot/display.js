// Loaded before the pages, so they never appear in the wrong theme first. Without a choice, the theme of the system counts
(() => {
  const root = document.documentElement;

  // The storage can be turned off in the browser. Then a choice lasts until the page is closed
  const read = name => {
    try {
      return localStorage.getItem(`vardhall-${name}`);
    } catch {
      return null;
    }
  };

  const applyTheme = value => {
    if (value === 'light' || value === 'dark') {
      root.dataset.theme = value;
    } else {
      delete root.dataset.theme;
    }
  };

  applyTheme(read('theme'));

  window.vardhallDisplay = {
    get: read,
    set: (name, value) => {
      if (name === 'theme') {
        applyTheme(value);
      }
      try {
        localStorage.setItem(`vardhall-${name}`, value);
      } catch { }
    },
  };
})();
