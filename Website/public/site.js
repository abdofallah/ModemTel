(function () {
  var root = document.documentElement;
  var themeKey = 'modemtel-theme';
  var motionKey = 'modemtel-motion';

  function read(key) {
    try {
      return localStorage.getItem(key);
    } catch (error) {
      return null;
    }
  }

  function save(key, value) {
    try {
      localStorage.setItem(key, value);
    } catch (error) {
      return;
    }
  }

  var theme = read(themeKey);
  if (theme === 'light' || theme === 'dark') root.dataset.theme = theme;
  if (read(motionKey) === 'off') root.dataset.motion = 'off';
  root.classList.add('js');

  function toggleTheme() {
    var current = root.dataset.theme || (matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark');
    root.dataset.theme = current === 'light' ? 'dark' : 'light';
    save(themeKey, root.dataset.theme);
  }

  function showMotion() {
    document.querySelectorAll('[data-motion-toggle]').forEach(function (button) {
      button.setAttribute('aria-pressed', String(root.dataset.motion === 'off'));
    });
  }

  function toggleMotion() {
    if (root.dataset.motion === 'off') delete root.dataset.motion;
    else root.dataset.motion = 'off';
    save(motionKey, root.dataset.motion || 'on');
    showMotion();
  }

  function copyCode(button) {
    var label = button.querySelector('span');
    var code = button.closest('figure').querySelector('pre').textContent;
    var original = button.dataset.copy;

    function show(text) {
      label.textContent = text;
      clearTimeout(button.resetTimer);
      button.resetTimer = setTimeout(function () {
        label.textContent = original;
      }, 2000);
    }

    if (!navigator.clipboard) return show(button.dataset.failed);
    navigator.clipboard.writeText(code).then(
      function () { show(button.dataset.copied); },
      function () { show(button.dataset.failed); }
    );
  }

  document.addEventListener('click', function (event) {
    var button = event.target.closest('button');
    if (!button) return;
    if (button.hasAttribute('data-theme-toggle')) toggleTheme();
    if (button.hasAttribute('data-motion-toggle')) toggleMotion();
    if (button.hasAttribute('data-copy')) copyCode(button);
  });

  document.addEventListener('DOMContentLoaded', function () {
    showMotion();
    if (!('IntersectionObserver' in window)) return;
    var observer = new IntersectionObserver(function (entries) {
      entries.forEach(function (entry) {
        entry.target.classList.toggle('is-idle', !entry.isIntersecting);
      });
    }, { rootMargin: '100px' });
    document.querySelectorAll('.fx').forEach(function (element) {
      observer.observe(element);
    });
  });
})();
