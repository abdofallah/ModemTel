# EG25-G: silent calls on community firmware

Applies to the PinePhone community firmware (OpenQTI). Tested on 0.7.4. The relevant code is the same in 0.8.0.

## Symptoms

Calls made with AT commands connect, but neither side hears anything. The USB sound device is present and opens normally.

## Cause

OpenQTI opens the call audio path when it sees call events pass through to the host over QMI, which is how a PinePhone makes calls. Software that uses AT commands does not use QMI, so nothing opens the path.

OpenQTI's internal QMI client does receive the call status message (`0x002e`), but logs it as unhandled. `AT+QPCMV` is accepted and does nothing.

## What ModemTel does

ModemTel copies a small helper to the modem over adb and starts it. The helper opens the audio path and keeps it open. It lives in RAM, so a power cycle removes it and ModemTel loads it again.

The helper runs at the rate set in `ModemAudio:SampleRate`. ModemTel restarts it if the rate changes.

Settings in `appsettings.json`:

```json
"QuectelVoiceBridge": {
  "Enabled": true,
  "AdbPath": "adb"
}
```

`AdbPath` must point to `adb`, or `adb` must be in the PATH. ADB must also be enabled on the modem.

## Using the helper without ModemTel

The source, build script and binary are in `Firmware/eg25-openqti/voice-bridge`.

```
adb push modemtel-voice-bridge /run/modemtel-voice-bridge
adb shell chmod 755 /run/modemtel-voice-bridge
adb shell /run/modemtel-voice-bridge start both 8000
```

Use `status` to check it and `stop` to close the audio path. If more than one device is connected, select the modem with `adb -t <transport id>`.

## Permanent fix

A patch in `Firmware/eg25-openqti/patches` makes OpenQTI open and close the audio path itself. It also makes `AT+EN_PCM16K` and `AT+EN_PCM8K` work.

**Status: experimental. Do not flash it.** The patch carries audio in both directions on outgoing VoLTE calls, tested from RAM on 0.7.4. However, the modem crashed twice while a patched build was running: once while a new build was being loaded, and once about 7 seconds after a call ended. After each crash only the diagnostic port came back. The cause of those two crashes is not known. The modem has also restarted on its original program about 10 seconds after a call, and its power chip recorded a loss of power. Fix the power supply before judging the patch. See [USB drops and restart loops](eg25-usb-restart-loop.md).

Not tested yet: flashing it, incoming calls, 2G/3G calls, and running it on 0.8.0.

`try-from-ram.ps1` loads the patched program into RAM. A power cycle restores the original. Do not run the helper and the patched program together: set `QuectelVoiceBridge:Enabled` to `false` first.
