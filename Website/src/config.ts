const clean = (value: string | undefined) => (value ?? '').trim().replace(/\/+$/, '');

const repo = 'https://github.com/abdofallah/ModemTel';

export const SITE = {
  name: 'ModemTel',
  url: clean(process.env.SITE_URL) || 'https://www.modemtel.com',
  docsUrl: clean(process.env.DOCS_URL),
  issueNotesUrl: clean(process.env.ISSUE_NOTES_URL),
  repo,
  repoIssues: `${repo}/issues`,
  repoCommits: `${repo}/commits/master`,
  securityReport: `${repo}/security/advisories/new`,
  licence: `${repo}/blob/master/LICENSE.md`,
  umamiId: clean(process.env.UMAMI_WEBSITE_ID),
  umamiUrl: clean(process.env.UMAMI_URL) || 'https://umami.badal.om/script.js',
  operator: 'Badal Technologies',
  operatorUrl: 'https://badal.om',
  email: 'contact@badal.om',
  legalUpdated: '2026-12-30',
  copyrightYear: 2026,
};
