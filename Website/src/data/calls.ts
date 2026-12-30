import type { Dictionary } from '../i18n/en';

export interface Step<Id extends string = string> {
  id: Id;
  from: number;
  to: number;
  code?: string;
  audio?: boolean;
}

const phone = 0;
const modem = 1;
const modemtel = 2;
const app = 3;

export const outgoing: Step<keyof Dictionary['ladder']['outgoing']>[] = [
  { id: 'request', from: app, to: modemtel, code: 'POST /api/v1/calls' },
  { id: 'dial', from: modemtel, to: modem, code: 'ATD+12025550123;' },
  { id: 'ring', from: modem, to: phone },
  { id: 'stream', from: modemtel, to: app, code: 'WebSocket to streamUrl' },
  { id: 'answer', from: phone, to: modem },
  { id: 'progress', from: modemtel, to: app, code: '"CallStatus": "in-progress"' },
  { id: 'audio', from: phone, to: app, audio: true },
  { id: 'hangup', from: phone, to: modem },
  { id: 'completed', from: modemtel, to: app, code: '"CallStatus": "completed"' },
];

export const incoming: Step<keyof Dictionary['ladder']['incoming']>[] = [
  { id: 'ring', from: phone, to: modem },
  { id: 'caller', from: modem, to: modemtel, code: '+CLIP: "+12025550123"' },
  { id: 'webhook', from: modemtel, to: app, code: '"CallStatus": "incoming"' },
  { id: 'reply', from: app, to: modemtel, code: '<Connect><Stream /></Connect>' },
  { id: 'pickup', from: modemtel, to: modem, code: 'ATA' },
  { id: 'stream', from: modemtel, to: app, code: 'X-Audio-Sample-Rate: 8000' },
  { id: 'audio', from: phone, to: app, audio: true },
  { id: 'hangup', from: phone, to: modem },
  { id: 'completed', from: modemtel, to: app, code: '"CallStatus": "completed"' },
];
