# SIM7600: no audio on the call after a hang-up

Original report: https://github.com/Xinyuan-LilyGO/T-SIM7600X/issues/122

## Symptoms

A call ends while audio is still being written to the modem. On the next call, writes to the audio port fail and there is no sound until the modem is reset or replugged.

## Status

Reported on the SIM7600G and SIM7600G-H, but not reproduced on the current setup. Calls were ended while audio was still playing at least five times, on both outgoing and incoming calls. The next call had audio each time. The original cause was never found, so it may still happen on other setups.

The [USB errors during calls](sim7600-usb-errors-silent-calls.md) can look the same, so some earlier reports may have had that cause.

## What ModemTel does

- Stops the audio writer when the call ends.
- Limits write retries, so a failing port cannot block the next call.
- Sends `AT+CPCMREG=0` when audio stops, and tries `AT+CPCMREG=1` up to three times on the next call.

## If it happens

1. Stop writing to the audio port.
2. Send `AT+CPCMREG=0`, then close the audio port.
3. If the next call is still silent, send `AT+CRESET` while no call is active.

## Permanent fix

None yet. It needs a reliable way to reproduce the problem first.
