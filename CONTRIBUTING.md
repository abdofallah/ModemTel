# Contributing to ModemTel

**In the name of Allah, the Most Gracious, the Most Merciful.**

Thank you for your interest in contributing to ModemTel. This document explains how to report a problem, test a modem and send a change.

## Before You Start

ModemTel controls real hardware. A mistake can place a real call, spend a SIM card's credit or restart a modem.

*   **[How calls work](./Documentation/content/docs/intro/how-calls-work.mdx)**: The path between the phone network, ModemTel and an app.
*   **[Known modem issues](./docs/issues/README.md)**: Problems we already know, with test results.
*   **[Install on Windows](./Documentation/content/docs/get-started/index.mdx)**: How to build and run ModemTel.

**About the licence:** ModemTel is source-available under its own [licence](./LICENSE.md). It allows personal and commercial use, but section 3.1 excludes certain people and organisations, and illegal use is not allowed. Please read it before you start. It has no separate terms for contributions, so ask in an issue first if that matters to you.

## Ways to Contribute

### 1. Testing Modems
This is the most useful way to help. The SIM7670, Linux and other firmware versions were not part of our tests. SMS did not work reliably for us, and key presses were tested on only a few calls, so results from other SIM cards and networks help a lot.

Tell us the modem, its firmware and which of these work:
1.  Outgoing and incoming calls.
2.  Sound in both directions.
3.  Hanging up from each side.
4.  Sending and receiving SMS.

### 2. Fixing Problems
Look at the open issues and at the known modem issues. Several have no known cause yet.

### 3. Documentation
The documentation site is in [`Documentation`](./Documentation/README.md). Corrections are welcome, also small ones.

## Development Workflow

We follow a standard Fork & Pull Request workflow.

1.  **Fork the Repository** to your own GitHub account.
2.  **Clone** the repository locally.
3.  **Create a Branch** for your feature or fix.
    *   Format: `feat/feature-name` or `fix/issue-description`.
4.  **Implement your changes.**
5.  **Build the solution:** `dotnet build ModemTelSolution.sln`
6.  **Test your changes.**
    *   Modem code needs a test with a real modem. Say which modem and firmware you used.
    *   If you could not test something, say so. An honest gap is better than a guess.
7.  **Submit a Pull Request (PR)** against the `master` branch.

## Coding Standards

*   **Architecture:** Keep controllers in `ModemTelApp` small. Put logic in the managers in `MTInfrastructure`, and shared types in `MTCore`.
*   **Async/Await:** Use asynchronous calls for database and network access.
*   **Logging:** Use `ILogger`. Do not use `Console.WriteLine`.
*   **API changes:** Update `Documentation/openapi/v1.json` when a public endpoint changes.
*   **Security:** Never commit API keys, passwords or connection strings.
*   **Privacy:** Remove phone numbers and IMEI numbers from code, logs and screenshots.

## Code of Conduct & Ethics

*   We do not support features designed for surveillance, fraud, spam calls or harassment.
*   Please read the [Code of Conduct](./CODE_OF_CONDUCT.md). It applies to every contribution.

## Reporting Issues

*   **Security Vulnerabilities:** Do not open a public issue. Follow the [Security Policy](./SECURITY.md).
*   **Bugs:** Open an issue with the steps, the modem, its firmware and the log lines.
*   **Feature Requests:** Open an issue to discuss the idea before you write code.

---

**Thank you for helping us build ModemTel.**
