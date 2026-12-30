# Owner review

Nothing here is published. Please go through this list before the site goes live.

## Must be settled before launch

1. **Domain.** The site uses `https://www.modemtel.com` for canonical links, the sitemap and social links. The domain has to be bought again first. To use another address, set `SITE_URL` when building.
2. **Push the code first.** The site describes HD voice, the audio headers, real numbers in the API, SMS webhooks, SIM plans, API keys limited to numbers, and `<Play>`, `<Redirect>` and `<Say>` followed by `<Connect>`. All of this is only in local working copies, not in the public repository. The repository also has no README, and every main button on the site leads there.
3. **Licence.** Read and approve `LICENSE.md`, and have a lawyer look at it if you can. The terms page has a short summary and links to the file on GitHub. The link works only after the file is pushed.
4. **Look at the pages.** The agent that built the site could not view images. Layout was checked by script only.
5. **Turn on private vulnerability reporting.** Do this in the security settings of the GitHub repository. The contact page and `SECURITY.md` both send security reports there, and the link does not work before it is on.
6. **Statistics.** Create a website in Umami for the address of the site, and set its id as `UMAMI_WEBSITE_ID` when building. Until then, the site has no statistics script. The privacy page switches to the text about statistics by itself. Read `privacyStats` in `src/i18n/en.ts` before you turn it on.

## Drafts that need your approval

| Item | Where | What to check |
|---|---|---|
| Privacy page | `privacy` in `src/i18n/en.ts` | Not reviewed by a lawyer. Confirm that the host keeps access logs as described, and for how long |
| Terms page | `terms` in `src/i18n/en.ts` | Not reviewed by a lawyer. It names no governing law |
| Date on both pages | `legalUpdated` in `src/config.ts` | Set it to the day you approve them |
| Contact address | `email` in `src/config.ts` | `contact@badal.om` comes from existing Badal material. Confirm that it is read. It is for general and privacy questions. Security reports go to GitHub |
| Operator name | `operator` in `src/config.ts` | The site says Badal Technologies. The terms page also names Abdullah bin Amir Trading SPC, as in the licence |

## Choices you may want to change

- The footer opens its last line with "In the name of Allah, the Most Gracious & Merciful", as on your other sites.
- The site is in English only. The text is in one file, so Arabic can follow. See `README.md`.
- No prices, customers, download button or release number are shown, because none exist yet.
- The changelog says there are no releases yet.
- The docs page is a short guide. Set `DOCS_URL` when docs.modemtel.com exists, and `ISSUE_NOTES_URL` when `docs/issues` is public.
- The logo is wider and flatter now, so that it looks more like a phone handset. Old and new are side by side in `.devtools/logo-candidates/index.html`. The files are in `public/brand`.
- The drawings use four colours with a fixed meaning: blue for ModemTel and your app, coral for the person on the phone, violet for the SIM and the network, amber for running low.
- The site has many animations. A pause button in the header stops them, and they are off for visitors who ask for reduced motion.
- Three features are prepared but not shown: listening to a live call, recording, and mobile data. See `README.md`.
- The icons and drawings were made for this site. The fonts are Inter and JetBrains Mono, and their licence files are in `public/fonts`.

## Product limits the site states

These come from reading the source, including changes that are not merged yet. They were not all tried on real calls. Update the text when the code changes.

- Nothing after `<Connect>` in a reply runs. A reply without `<Connect>` ends with a hang-up.
- `<Play>` accepts WAV files only, up to 20 MB and 10 minutes.
- Sending key presses works from both tested modems. Receiving them is described as not reliable yet: the SIM7600G-H sometimes reports one press twice, and the community firmware of the EG25-G does not pass them on. Details are in `docs/issues/key-presses.md`.
- Webhooks are not signed.
- Sending SMS currently fails on both test SIMs, and the reason is not known. The site says it is not confirmed on current hardware. No SMS webhook has been received in a real test.
- Linux and the SIM7670 were not part of the current hardware tests.
- SIM plans do not count data yet. The site says so, and shows data only as reported by the operator or typed in.
- A plan that has bundles, but none for SMS, refuses SMS until you allow pay as you go for them. The docs page explains this. Tell the developers if you want another default.
- Balance checks by operator menu are described as proven on one network with the SIM7600G-H, where they needed 2G. Checks by SMS are described as not proven.
- The plan page on the home page is a drawing with made-up data, and says so.
- Try email warnings once with your real mail provider. They worked with a local test receiver, but TLS and login are not tested.
- The privacy page now says that the software asks GitHub once a day for a new version.
