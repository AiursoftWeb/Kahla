(function () {
  try {
    var names = ['kahla', 'sakura', 'violet', 'communist', 'grass', 'yellow'];
    var lightColors = ['#18a4f9', '#cf4c78', '#5f4b8b', '#df2710', '#409344', '#d4a00a'];
    var darkColors = ['#18a4f9', '#cf4c78', '#5f4b8b', '#c92014', '#409344', '#c99708'];
    var raw = localStorage.getItem('kahla_theme_id');
    var id = raw === null ? 0 : parseInt(raw, 10);
    if (!Number.isFinite(id) || id < 0 || id > 17) id = 0;
    var colorIdx = Math.floor(id / 3);
    var mode = id % 3;
    var prefersDark = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
    var isDark = mode === 2 || (mode === 0 && prefersDark);
    var root = document.documentElement;
    root.className = 'theme-' + names[colorIdx] + '-' + (isDark ? 'dark' : 'light');
    root.setAttribute('data-theme', isDark ? 'dark' : 'light');
    var meta = document.querySelector('meta[name="theme-color"]');
    if (meta) meta.setAttribute('content', (isDark ? darkColors : lightColors)[colorIdx]);
  } catch (e) {}
})();
