# HD voice (16 kHz)

Original EG25-G report: https://github.com/the-modem-distro/pinephone_modem_sdk/issues/252

## What is needed

- **16 kHz audio path:** the PC and the modem exchange audio at 16 kHz.
- **HD call:** the network carries the wider sound range between both phones.

Both are needed. ModemTel controls only the first. If the call itself is not HD, 16 kHz audio works but sounds like a normal call.

## Turning it on

In `appsettings.json`:

```json
"ModemAudio": {
  "SampleRate": 16000
}
```

Use `8000` (default) or `16000`, then restart ModemTel. The setting applies to all modems.

## What connected apps must do

At 16000, stream audio is 16 kHz, 16-bit, mono PCM in both directions. An app that assumes 8 kHz plays it at the wrong speed. ModemTel announces the rate in:

- the `X-Audio-Sample-Rate` header when it opens the audio WebSocket, with `X-Audio-Format: pcm_s16le` and `X-Audio-Channels: 1`
- `AudioSampleRate` in the `incoming` and `in-progress` webhook events
- `audioSampleRate` in the calls API

## Test results

A normal call carries nothing useful above 4 kHz, so sound at 5 to 6 kHz shows that a call is HD. Levels are relative to the whole voice signal.

| Modem | Call | 5 to 6 kHz |
|---|---|---|
| SIM7600G-H | Same network, two calls | -20 and -19 dB |
| SIM7600G-H | Between networks | -87 dB |
| EG25-G | Same network, one call with a quiet voice | -50 dB |
| EG25-G | Between networks | -79 dB |

The EG25-G result is on community firmware 0.7.4 with the ModemTel helper. It is one quiet call, so it should be repeated at normal volume. Quectel's original firmware was not needed for it.

## Notes

- Some phones show an HD tag during the call and others do not. A missing tag does not prove that the call is not HD.
- Calls between networks were not HD in these tests. See [Muffled calls between networks](muffled-calls-between-networks.md).
- On unpatched community firmware, `AT+EN_PCM16K` returns `ERROR`. ModemTel does not use it. It starts its helper with `start both 16000`.
- The SIM7600 needs a reset to go back to 8 kHz. See [Audio stuck at 16 kHz](sim7600-stuck-at-16khz.md).
