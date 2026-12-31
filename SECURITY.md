# Security Policy

**In the name of Allah, the Most Gracious, the Most Merciful.**

We view the protection of people's calls, messages and data as an **Amanah** (Trust). A ModemTel server can make calls and send messages that its owner pays for, so its security matters.

## Supported Versions

ModemTel has no published releases yet. Security fixes go to the `master` branch only.

## Reporting a Vulnerability

If you discover a security vulnerability in ModemTel, please **DO NOT** open a public issue on GitHub.

### How to Report
Use GitHub's private vulnerability reporting:
**[Report a vulnerability](https://github.com/abdofallah/ModemTel/security/advisories/new)**

If you cannot use GitHub, write to [contact@badal.om](mailto:contact@badal.om).

In your report, please include:
1.  **Type of issue**, such as an authentication bypass, injection or a leaked secret.
2.  **Steps to reproduce** the issue.
3.  **Impact:** what an attacker could do or read.

Remove real phone numbers, IMEI numbers, API keys and message texts.

### What Happens Next
We check the report, work on a fix and tell you in the same private report. We do not promise a fixed response time. Please keep the details private until a fix is available. We will credit you if you want.

## Scope

### In Scope
*   **API:** Ways around API keys, their permissions or their phone numbers.
*   **Dashboard:** Sign-in bypasses, cross-site scripting or data leaks.
*   **Webhooks and audio:** Ways to make ModemTel expose data or reach systems it should not.
*   **Modem control:** Ways to send unwanted commands to a modem through ModemTel.

### Out of Scope
*   **Server setup:** Problems caused by an open database, a weak password or a missing firewall.
*   **Mobile networks:** Weaknesses of operators, SIM cards or caller numbers.
*   **Modem firmware and drivers:** Please report these to their makers, unless ModemTel causes the problem.
*   **The experimental EG25-G patch:** It is known to be unstable and must not be flashed.

## Guidelines for Running ModemTel

You are the administrator of your own server.

1.  **Keep it private.** Listen on `127.0.0.1`, or use a private network or VPN.
2.  **Finish the setup page at once.** Until then, anyone who can open it can create the administrator account.
3.  **Protect the databases.** Do not expose MongoDB (`27017`) or the Redis-compatible server (`6379`) to the internet.
4.  **Use HTTPS.** If the server must be reachable, put a reverse proxy with a valid certificate in front of it.
5.  **Limit requests in the proxy.** ModemTel does not limit API requests or sign-in attempts.
6.  **Give each app its own API key**, with only the permissions and phone numbers it needs. Delete keys you no longer use.
7.  **Protect recordings and the data proxy.** Recordings are not encrypted, so limit who can read their folder. Never open the port of the mobile data proxy to the internet.

The [security guide](./Documentation/content/docs/help/security.mdx) explains each step.

---

**Thank you for helping us keep ModemTel and the people who use it safe.**
