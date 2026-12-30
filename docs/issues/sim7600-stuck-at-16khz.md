# SIM7600: audio stuck at 16 kHz

## Symptoms

- `AT+CPCMFRM?` returns `+CPCMFRM: 1`.
- `AT+CPCMFRM=0` returns `ERROR`.
- Software that expects 8 kHz sends and receives audio at the wrong speed.

## Cause

On firmware `LE20B04SIM7600G22`, `AT+CPCMFRM=1` switches the audio port from 8 kHz to 16 kHz, but the command does not switch it back.

## What ModemTel does

It reads the rate back after setting it. If the modem is locked to a different rate and no call is active, ModemTel resets it with `AT+CRESET` and sets it up again when it returns.

It resets only once. If the rate is still wrong after that, it logs an error and asks for the modem to be unplugged.

## Manual fix

With no call active, send:

```
AT+CRESET
```

Wait for the modem to come back, then check that `AT+CPCMFRM?` returns `+CPCMFRM: 0`.
