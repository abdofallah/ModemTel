import { spawnSync } from 'node:child_process';

const settings = {
  SITE_URL: 'https://www.modemtel.com',
  DOCS_URL: 'https://docs.modemtel.com',
  UMAMI_WEBSITE_ID: '123ea974-6ac3-44c6-a6ec-e75b9a569dab',
};

const { status } = spawnSync('bun run build', { shell: true, stdio: 'inherit', env: { ...process.env, ...settings } });
process.exit(status ?? 1);
