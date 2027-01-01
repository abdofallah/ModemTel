<p align="center">
  In the name of Allah, the Most Gracious, the Most Merciful.<br/>
  To Whom belongs all thanks.
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./Documentation/public/logo-on-dark.svg">
    <img src="./Documentation/public/logo-on-light.svg" alt="ModemTel" width="320">
  </picture>
</p>

<p align="center">
  <a href="./Documentation/content/docs/get-started/index.mdx"><b>Get Started</b></a> &nbsp; • &nbsp;
  <a href="./Documentation/README.md"><b>Documentation</b></a> &nbsp; • &nbsp;
  <a href="./Documentation/content/docs/build/index.mdx"><b>Build an App</b></a> &nbsp; • &nbsp;
  <a href="https://www.badal.om"><b>Badal Technologies</b></a>
</p>

<p align="center">
  <img src="https://img.shields.io/github/commit-activity/m/abdofallah/ModemTel?color=black" alt="Activity">
</p>

# A phone API on your own SIM card

**ModemTel** turns a USB cellular modem with a SIM card into a phone API. Your app starts calls with a REST request, receives calls through a webhook, and hears and speaks over a WebSocket.

It is a .NET 8 app that runs on your own computer. ModemTel carries the call. Your app decides what to say and do.

## Deployment

There is no hosted version, installer or published release yet. You build ModemTel from source and run it yourself.

> [!NOTE]
> ModemTel is under development. The code in this repository changes often and has no release yet, so test it with your own modem and SIM card before you depend on it.

**Requirements:** Windows, the .NET 8 SDK, MongoDB, a Redis-compatible server, a supported modem and a SIM card without a PIN lock. An EG25-G on community firmware also needs `adb`.

1. Get the source:

   ```powershell
   git clone https://github.com/abdofallah/ModemTel.git
   cd ModemTel\ModemTelApp
   ```

2. In `appsettings.json`, set `MongoDatabase:ConnectionString`, `MongoDatabase:DatabaseName` and `RedisDatabase:ConnectionString`.

3. Set `PiperTTS:DownloadMissingVoices` to `false`, unless you want ModemTel to download every text to speech voice when it starts.

4. Start ModemTel:

   ```powershell
   dotnet run --configuration Release --no-launch-profile -- --urls http://127.0.0.1:4220
   ```

5. Open `http://127.0.0.1:4220` and create the administrator account.

[Read the full guide](./Documentation/content/docs/get-started/index.mdx), which also covers the databases.

> [!IMPORTANT]
> Windows can use the modem as an internet connection and use up the SIM's data. It can also make an EG25-G the default sound device, so that PC sounds play into calls. Check the [Windows settings](./Documentation/content/docs/modems/windows-settings.mdx) after you connect a modem.

---

## How It Works

```mermaid
flowchart LR
    Phone["Phone network"] <--> Modem["USB modem with a SIM"]
    Modem <--> MT["ModemTel"]
    MT -- "Webhooks" --> App["Your app"]
    App -- "REST API" --> MT
    MT <-- "Call audio over WebSocket" --> App
```

### 1. [Outgoing Calls](./Documentation/content/docs/build/outgoing-calls.mdx)

Create an API key in the dashboard, then start a call:

```bash
curl http://127.0.0.1:4220/api/v1/calls \
  -H "X-API-Key: YOUR_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
    "phoneNumberId": "PHONE_NUMBER_ID",
    "to": "+12025550198",
    "streamUrl": "ws://127.0.0.1:8080/audio"
  }'
```

### 2. [Incoming Calls](./Documentation/content/docs/build/incoming-calls.mdx)

ModemTel sends a webhook when the phone rings. Your app replies with a short XML document that says what to do, such as connecting the call to your app.

### 3. [Live Call Audio](./Documentation/content/docs/build/audio.mdx)

ModemTel opens a WebSocket to your app and carries plain 16-bit PCM in both directions, at 8 or 16 kHz.

### 4. [SMS](./Documentation/content/docs/build/sms.mdx)

Send and read text messages with the same API key. Sending failed in our tests, so try it with your own SIM first.

### 5. [SIM Plans](./Documentation/content/docs/dashboard/sim-plans.mdx)

Tell ModemTel how many minutes and messages your mobile plan includes. It counts them, warns you, and can stop calls and messages before you pay extra. It can also [ask your operator for the balance](./Documentation/content/docs/dashboard/balance-checks.mdx).

### 6. [Dashboard](./Documentation/content/docs/dashboard/index.mdx)

Manage modems, phone numbers, SIM plans, webhooks and API keys in the browser, and [listen to a call](./Documentation/content/docs/dashboard/live-listening.mdx) while it is running.

### 7. [Call Recording](./Documentation/content/docs/dashboard/recordings.mdx)

Record calls as stereo WAV files, with an optional spoken announcement for the other person. Check the law in your country first.

### 8. [Mobile Data Proxy](./Documentation/content/docs/dashboard/data-proxy.mdx)

Give programs an internet connection through the SIM card, over HTTP or SOCKS5. This works only with an EG25-G on community firmware.

There is a complete example app in [C#](./Documentation/examples/csharp/Program.cs), [JavaScript](./Documentation/examples/javascript/server.mjs) and [Python](./Documentation/examples/python/server.py).

---

## What Has Been Tested

| Part | State |
| :--- | :--- |
| SIM7600G-H on Windows | Outgoing calls, incoming calls, hang-ups from either side |
| EG25-G on Windows, with community firmware | Outgoing calls, incoming calls, hang-ups from either side |
| Long calls | One call of more than 2 minutes between the two modems, without gaps in the sound |
| HD voice (16 kHz) | Heard and measured on the SIM7600G-H. Only one quiet call was measured on the EG25-G. The network must carry an HD call. |
| Call instructions, API hang-up and reject | Tested on calls between the two modems, except `<Hangup>` |
| Receiving key presses | Worked from a normal phone, in one call with each modem. Between our two modems, some keys were lost when they were sent quickly. The EG25-G needs community firmware. Some keys arrived twice on the SIM7600G-H when an EG25-G sent them. |
| Call recording | Tested on real calls with both modems, in both directions |
| Live listening | Tested on two real calls |
| Mobile data proxy | Tested with one EG25-G on community firmware, also with a pulled cable, a plan without data and an own name server |
| SMS | Sending failed in our tests, and the cause is not proven. Receiving worked on both modems, also for long SMS, with one webhook for each message. Splitting a long text to send was not tested. |
| SIM plans | Tested on real calls: counting, refusing, ending a call before an unpaid minute, continuing on credit, and a warning by webhook. Warnings by email were tested only with a local mail server, without TLS and sign-in. |
| Balance checks | By menu code: tested with one SIM card in each modem. By SMS: not tested. |
| SIM7670 | In the code, not tested |
| Linux | In the code, not tested |

Each modem handles one call at a time. Calls and messages cost whatever your mobile operator charges.

Problems we found, and what ModemTel does about them, are in [Known modem issues](./docs/issues/README.md).

## Project Layout

| Folder | Contents |
| :--- | :--- |
| `ModemTelApp` | Web app, dashboard and API |
| `MTInfrastructure` | Modem control, calls, messages, webhooks and database access |
| `MTCore` | Shared data types and interfaces |
| `Dependencies` | Serial port library |
| `Firmware` | Helpers and an experimental patch for the EG25-G. **Do not flash the patch.** |
| `docs/issues` | Known modem issues, with test results |
| `Documentation` | Documentation site |

---

## Contributing

Bug reports, code, and test results for other modems, firmware versions and Linux are welcome.
Please read our [Contribution Guidelines](./CONTRIBUTING.md) before submitting a Pull Request.

## Security

Anyone who can use your ModemTel server can make calls that you pay for. Keep it on a private network, or put HTTPS and access rules in front of it.

If you discover a vulnerability, please do not report it in a public issue.
Please read our [Security Policy](./SECURITY.md).

## Contact

For questions about ModemTel, open an [issue](https://github.com/abdofallah/ModemTel/issues). For anything that should not be public, write to [contact@badal.om](mailto:contact@badal.om).

## Licence

ModemTel is **source-available** under its own licence. This is a short summary. Only the full [LICENSE](./LICENSE.md) counts.

*   **Allowed:** Personal, internal, client and commercial use, including a paid hosted or SaaS service. You may change and distribute the software.
*   **Ethical clause:** Section 3.1 excludes certain people and organisations on political and ethical grounds, including by nationality and residence. Check that you may use ModemTel.
*   **Not allowed:** Any illegal use, such as fraud, harassment or unauthorised surveillance.
*   **Names and notices:** Do not name your own product after ModemTel or Badal Technologies, or suggest that they endorse it. Keep the copyright and trademark notices.

There is no warranty. The law of Oman applies.

## Acknowledgments

ModemTel builds on the work of these projects:

*   [Piper](https://github.com/rhasspy/piper), for text to speech
*   [NAudio](https://github.com/naudio/NAudio), for audio on Windows
*   [The PinePhone modem community firmware](https://github.com/the-modem-distro/pinephone_modem_sdk), for the EG25-G
