# EG25-G: PC sounds play into calls

## Symptoms

- The other person hears Windows notifications or other PC sounds during a call.
- The PC speakers go quiet after the modem is connected.

## Cause

The EG25 appears in Windows as a sound card called `AC Interface`. Windows can make it the default output and input when it is connected. Every PC sound is then sent into the call, and any app that uses the default microphone can record the caller.

## What ModemTel does

ModemTel opens the modem's sound device directly, so it does not need it to be the default. At the start of each EG25 call, it logs a warning if the modem is a default output or input. It does not change the Windows setting.

## Fix

1. Open **Settings > System > Sound**.
2. Under **Output**, choose the PC speakers.
3. Under **Input**, choose the PC microphone. If the PC has no other microphone, the modem may stay the default.

Check again after moving the modem to another USB port, because Windows can treat it as a new device.
