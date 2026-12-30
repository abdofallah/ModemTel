import { SITE } from '../config';

export const getStaticPaths = () => (SITE.umamiId ? [{ params: { script: 'stats' } }] : []);

const settings = {
  src: SITE.umamiUrl,
  id: SITE.umamiId,
  host: new URL(SITE.url).hostname,
};

const code = `(function () {
  var settings = ${JSON.stringify(settings)};
  if (location.hostname !== settings.host) return;
  var script = document.createElement('script');
  script.defer = true;
  script.src = settings.src;
  script.dataset.websiteId = settings.id;
  script.dataset.domains = settings.host;
  script.dataset.doNotTrack = 'true';
  script.dataset.excludeSearch = 'true';
  document.head.appendChild(script);
})();
`;

export const GET = () => new Response(code, { headers: { 'Content-Type': 'text/javascript; charset=utf-8' } });
