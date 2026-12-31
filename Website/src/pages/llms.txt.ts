import { SITE } from '../config';
import { publishedFeatures } from '../data/features';
import { samples } from '../data/samples';
import { dictionary } from '../i18n';
import { DEFAULT_LOCALE } from '../i18n/locales';

const { features, home, how, hardware, hd, uses, changelog, contact, samples: names } = dictionary(DEFAULT_LOCALE);

const pages = [
  { path: '/how-it-works/', text: how },
  { path: '/hardware/', text: hardware },
  { path: '/hd-voice/', text: hd },
  { path: '/use-cases/', text: uses },
  { path: '/changelog/', text: changelog },
  { path: '/contact/', text: contact },
];

const list = (rows: string[][]) => rows.map(([first, ...rest]) => `- ${first}: ${rest.join('. ')}`);
const code = (title: string, lang: string, sample: string) => ['', `${title}:`, '', `\`\`\`${lang}`, sample, '```'];

const lines = [
  `# ${SITE.name}`,
  '',
  `> ${home.description}`,
  '',
  `Source code: ${SITE.repo}`,
  `Documentation: ${SITE.docsUrl}`,
  '',
  '## Pages',
  '',
  ...pages.map(({ path, text }) => `- [${text.heading}](${SITE.url}${path}): ${text.description}`),
  '',
  `## ${home.call.title}`,
  '',
  ...home.call.body,
  ...code(names.startCall, 'bash', samples.startCall),
  '',
  `## ${how.incoming.title}`,
  '',
  how.incoming.body,
  ...code(names.webhook, 'json', samples.webhook),
  ...code(names.connect, 'xml', samples.connect),
  '',
  ...list(how.reply.rows),
  '',
  ...how.reply.notes.map((note) => `- ${note}`),
  '',
  `## ${how.events.title}`,
  '',
  ...list(how.events.rows),
  '',
  how.events.security,
  '',
  `## ${how.stream.title}`,
  '',
  how.stream.body,
  ...code(names.streamHeaders, 'http', samples.streamHeaders),
  '',
  ...home.audio.facts.map((fact) => `- ${fact.term}: ${fact.text}`),
  '',
  `## ${home.plan.title}`,
  '',
  home.plan.body,
  '',
  ...home.plan.facts.map((fact) => `- ${fact.term}: ${fact.text}`),
  '',
  home.plan.note,
  '',
  `${home.plan.link}: ${SITE.docsUrl}/build/sim-plans`,
  '',
  ...publishedFeatures(features).flatMap(({ text }) => [`## ${text.title}`, '', text.body, '', ...text.points.map((point) => `- ${point}`), '', ...(text.note ? [text.note.replaceAll('](/', `](${SITE.url}/`), ''] : [])]),
  `## ${hardware.heading}`,
  '',
  ...hardware.modems.map((modem) =>
    `- ${modem.name}. ${hardware.testedLabel}: ${modem.tested.join('; ') || hardware.none}. ${hardware.untestedLabel}: ${modem.untested.join('; ')}. ${modem.notes.join(' ')}`.trimEnd()),
  ...list(hardware.systems.rows),
  '',
  `## ${home.limits.title}`,
  '',
  ...home.limits.items.map((item) => `- ${item.title}: ${item.text}`),
  '',
];

export const GET = () =>
  new Response(lines.join('\n'), { headers: { 'Content-Type': 'text/plain; charset=utf-8' } });
