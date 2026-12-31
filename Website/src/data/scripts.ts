import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { SITE } from '../config';

const settings = {
  src: SITE.umamiUrl,
  id: SITE.umamiId,
  host: new URL(SITE.url).hostname,
};

export const themeScript = `(function (root) {
  root.classList.add('js');
  try {
    var theme = localStorage.getItem('modemtel-theme');
    if (theme === 'light' || theme === 'dark') root.dataset.theme = theme;
  } catch (error) {}
})(document.documentElement);`;

export const statsScript = `(function () {
  var settings = ${JSON.stringify(settings)};
  if (location.hostname !== settings.host) return;

  function start() {
    var script = document.createElement('script');
    script.src = settings.src;
    script.dataset.websiteId = settings.id;
    script.dataset.domains = settings.host;
    script.dataset.doNotTrack = 'true';
    script.dataset.excludeSearch = 'true';
    document.head.appendChild(script);
  }

  if (document.readyState === 'complete') start();
  else addEventListener('load', start);
})();
`;

const versioned = (path: string, content: string) =>
  `${path}?v=${createHash('sha256').update(content).digest('hex').slice(0, 10)}`;

export const siteScriptUrl = versioned('/site.js', readFileSync('public/site.js', 'utf8').replaceAll('\r\n', '\n'));
export const statsScriptUrl = versioned('/stats.js', statsScript);
