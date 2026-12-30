export const samples = {
  startCall: `curl -X POST http://localhost:4220/api/v1/calls \\
  -H "X-API-Key: $MODEMTEL_API_KEY" \\
  -H "Content-Type: application/json" \\
  -d '{
    "phoneNumberId": "68a1f0c2e4b07d3a9c5e1f24",
    "to": "+12025550123",
    "streamUrl": "wss://app.example.com/audio",
    "statusCallback": "https://app.example.com/calls"
  }'`,

  startCallResponse: `{
  "data": {
    "id": "68a1f3d7e4b07d3a9c5e1f31",
    "phoneNumberId": "68a1f0c2e4b07d3a9c5e1f24",
    "from": "+12025550188",
    "to": "+12025550123",
    "direction": "Outbound",
    "status": "ringing",
    "audioSampleRate": 8000
  }
}`,

  webhook: `{
  "CallId": "68a1f3d7e4b07d3a9c5e1f31",
  "From": "+12025550123",
  "To": "+12025550188",
  "CallStatus": "incoming",
  "Direction": "inbound",
  "Timestamp": "2026-12-30T09:15:04.1204518Z",
  "AudioSampleRate": 8000
}`,

  completed: `{
  "CallId": "68a1f3d7e4b07d3a9c5e1f31",
  "From": "+12025550123",
  "To": "+12025550188",
  "CallStatus": "completed",
  "Direction": "inbound",
  "Timestamp": "2026-12-30T09:16:22.4817093Z",
  "Duration": 74
}`,

  connect: `<Response>
  <Connect>
    <Stream url="wss://app.example.com/audio" />
  </Connect>
</Response>`,

  reject: `<Response>
  <Reject />
</Response>`,

  say: `<Response>
  <Say>One moment, please.</Say>
  <Connect>
    <Stream url="wss://app.example.com/audio" />
  </Connect>
</Response>`,

  smsWebhook: `{
  "MessageId": "68a1f9b3e4b07d3a9c5e1f52",
  "PhoneNumberId": "68a1f0c2e4b07d3a9c5e1f24",
  "From": "+12025550123",
  "To": "+12025550188",
  "Body": "Is my order ready?",
  "MessageStatus": "received",
  "Direction": "inbound",
  "Timestamp": "2026-12-30T09:20:41.7730126Z"
}`,

  streamHeaders: `X-Audio-Sample-Rate: 8000
X-Audio-Format: pcm_s16le
X-Audio-Channels: 1`,

  server: `const reply = \`<Response>
  <Connect>
    <Stream url="wss://app.example.com/audio" />
  </Connect>
</Response>\`;

Bun.serve({
  port: 3000,
  async fetch(request, server) {
    const { pathname } = new URL(request.url);

    if (pathname === '/audio') {
      const sampleRate = request.headers.get('x-audio-sample-rate');
      if (server.upgrade(request, { data: { sampleRate } })) return;
      return new Response('Expected a WebSocket', { status: 400 });
    }

    if (pathname === '/calls' && request.method === 'POST') {
      const event = await request.json();
      console.log(event.CallStatus, event.From);
      return new Response(event.CallStatus === 'incoming' ? reply : '', {
        headers: { 'Content-Type': 'application/xml' },
      });
    }

    return new Response('Not found', { status: 404 });
  },
  websocket: {
    open(socket) {
      console.log('audio at', socket.data.sampleRate, 'Hz');
    },
    message(socket, message) {
      if (typeof message === 'string') console.log(message);
      else socket.send(message);
    },
  },
});`,

  sendSms: `curl -X POST http://localhost:4220/api/v1/messages \\
  -H "X-API-Key: $MODEMTEL_API_KEY" \\
  -H "Content-Type: application/json" \\
  -d '{
    "phoneNumberId": "68a1f0c2e4b07d3a9c5e1f24",
    "to": "+12025550123",
    "body": "Your order is ready."
  }'`,

  hdSetting: `{
  "ModemAudio": {
    "SampleRate": 16000
  }
}`,

  planError: `{
  "error": {
    "message": "The minutes of the plan are used up",
    "code": "PLAN_MINUTES_EXHAUSTED",
    "details": {
      "phoneNumberId": "68a1f0c2e4b07d3a9c5e1f24",
      "remaining": 0,
      "unit": "seconds",
      "credit": null,
      "renewsAt": "2027-01-11T00:00:00Z"
    }
  }
}`,

  error: `{
  "error": {
    "message": "Destination number is required",
    "code": "missing_destination"
  }
}`,
} as const;
