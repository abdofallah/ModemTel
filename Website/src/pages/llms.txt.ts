import { SITE } from '../config';
import { publishedFeatures } from '../data/features';
import { samples } from '../data/samples';
import { dictionary } from '../i18n';
import { DEFAULT_LOCALE } from '../i18n/locales';

const { features, home, how, hardware, hd, uses, docs, changelog, contact, samples: names } = dictionary(DEFAULT_LOCALE);

const pages = [
  { path: '/how-it-works/', text: how },
  { path: '/hardware/', text: hardware },
  { path: '/hd-voice/', text: hd },
  { path: '/use-cases/', text: uses },
  { path: '/docs/', text: docs },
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
  ...(SITE.docsUrl ? [`Documentation: ${SITE.docsUrl}`] : []),
  '',
  '## Pages',
  '',
  ...pages.map(({ path, text }) => `- [${text.heading}](${SITE.url}${path}): ${text.description}`),
  '',
  `## ${docs.api.title}`,
  '',
  docs.api.body,
  '',
  ...list(docs.api.rows),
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
  `## ${docs.sms.title}`,
  '',
  docs.sms.body,
  ...code(names.smsWebhook, 'json', samples.smsWebhook),
  '',
  `## ${how.stream.title}`,
  '',
  how.stream.body,
  ...code(names.streamHeaders, 'http', samples.streamHeaders),
  '',
  ...home.audio.facts.map((fact) => `- ${fact.term}: ${fact.text}`),
  '',
  `## ${docs.plan.title}`,
  '',
  home.plan.body,
  '',
  ...home.plan.facts.map((fact) => `- ${fact.term}: ${fact.text}`),
  '',
  home.plan.note,
  '',
  docs.plan.body,
  '',
  ...list(docs.plan.rows),
  ...code(names.planError, 'json', samples.planError),
  '',
  ...docs.plan.notes.map((note) => `- ${note}`),
  '',
  ...publishedFeatures(features).flatMap(({ text }) => [`## ${text.title}`, '', text.body, '', ...text.points.map((point) => `- ${point}`), '']),
  `## ${hardware.heading}`,
  '',
  ...hardware.modems.map((modem) =>
    `- ${modem.name}. ${hardware.testedLabel}: ${modem.tested.join('; ') || hardware.none}. ${hardware.untestedLabel}: ${modem.untested.join('; ')}.`),
  ...list(hardware.systems.rows),
  '',
  `## ${home.limits.title}`,
  '',
  ...home.limits.items.map((item) => `- ${item.title}: ${item.text}`),
  '',
];

export const GET = () =>
  new Response(lines.join('\n'), { headers: { 'Content-Type': 'text/plain; charset=utf-8' } });
