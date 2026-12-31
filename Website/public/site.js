(function () {
  var root = document.documentElement;
  var themeKey = 'modemtel-theme';
  var starsKey = 'modemtel-stars';

  function read(area, key) {
    try {
      return window[area].getItem(key);
    } catch (error) {
      return null;
    }
  }

  function save(area, key, value) {
    try {
      window[area].setItem(key, value);
    } catch (error) {
      return;
    }
  }

  function toggleTheme() {
    var current = root.dataset.theme || (matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark');
    root.dataset.theme = current === 'light' ? 'dark' : 'light';
    save('localStorage', themeKey, root.dataset.theme);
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

  function showStars(button, count) {
    if (!Number.isInteger(count) || count < 1) return false;
    button.querySelector('[data-count]').textContent = count > 999 ? (count / 1000).toFixed(1) + 'k' : count;
    var word = button.querySelector('[data-count-word]');
    word.textContent = ' ' + word.dataset.countWord;
    return true;
  }

  function loadStars() {
    var button = document.querySelector('[data-stars]');
    if (!button || matchMedia('(max-width: 40rem)').matches) return;
    if (showStars(button, Number(read('sessionStorage', starsKey)))) return;
    fetch(button.dataset.stars, { credentials: 'omit', referrerPolicy: 'no-referrer' })
      .then(function (response) { return response.ok ? response.json() : {}; })
      .then(function (repository) {
        if (showStars(button, repository.stargazers_count)) save('sessionStorage', starsKey, repository.stargazers_count);
      })
      .catch(function () {});
  }

  document.addEventListener('click', function (event) {
    var button = event.target.closest('button');
    if (!button) return;
    if (button.hasAttribute('data-theme-toggle')) toggleTheme();
    if (button.hasAttribute('data-copy')) copyCode(button);
  });

  if (document.readyState === 'complete') loadStars();
  else addEventListener('load', loadStars);

  if (!('IntersectionObserver' in window)) return;
  var observer = new IntersectionObserver(function (entries) {
    entries.forEach(function (entry) {
      entry.target.classList.toggle('is-idle', !entry.isIntersecting);
    });
  }, { rootMargin: '100px' });
  document.querySelectorAll('.fx').forEach(function (element) {
    observer.observe(element);
  });
})();
