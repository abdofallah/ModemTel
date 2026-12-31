import { SITE } from '../config';
import { statsScript } from '../data/scripts';

export const getStaticPaths = () => (SITE.umamiId ? [{ params: { script: 'stats' } }] : []);

export const GET = () => new Response(statsScript, { headers: { 'Content-Type': 'text/javascript; charset=utf-8' } });
