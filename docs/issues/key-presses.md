# Key presses are missing or arrive twice

## Symptoms

- The caller presses a key and nothing is reported.
- One key press is reported twice.
- Some keys are missing when they are sent quickly.

## What we measured

| Keys sent by | Received by | Result |
|---|---|---|
| Normal phone | SIM7600G-H | All 3 keys reported, once each (1 call) |
| Normal phone | EG25-G with community firmware | Nothing reported on the AT port (3 calls), but the firmware's log shows a message at the time of each key |
| Normal phone | EG25-G with community firmware, through ModemTel's helper | All 5 keys reported, once each (1 call) |
| EG25-G | SIM7600G-H | Received, but some keys are reported twice, about 0.5 seconds apart |
| SIM7600G-H | EG25-G with community firmware | Nothing reported on the AT port. A test program on the modem received all 5 keys, once each (1 call) |
| SIM7600G-H | EG25-G with community firmware, through ModemTel's helper | Received, but some keys were lost when they were sent quickly |

In the call with the test program, the SIM7600G-H sent every key.

## Cause

**EG25-G with community firmware.** The key presses reach the modem, but the firmware does not pass them on. ModemTel therefore reads them with its own helper, see below.

- The modem's voice service sends a message (`0x002B`) for each key. OpenQTI, the main program of the community firmware, receives it and only writes `Unhandled message for the Voice Service: 002b` to its log, `/persist/openqti.log`.
- `AT+QTONEDET=1` should switch on key detection. The community firmware takes this command over, answers `OK` and does nothing with it.

We read both in the source of OpenQTI. The original Quectel firmware was not tested.

`AT+QURCCFG="urcport","all"` does not help with keys. It does make the modem report incoming calls (`+CRING` and `+CLIP`) on the AT port, which it did not do with `"usbat"`.

**Double keys on the SIM7600G-H.** Not known. It happened only when the EG25-G sent the keys.

**Lost keys between the two modems.** Not known. It happened when the keys were sent quickly.

## Using the modem from your own software

- On the SIM7600G-H, send one key per `AT+VTS` command. Several keys in one command returned an error.
- Do not treat two equal keys within half a second as proof that the caller pressed the key twice.
- On the EG25-G with community firmware, do not rely on `OK` as a sign that key detection is on.
- Do not try to find the keys in the call audio. In our recordings, most of the key tones were missing.
- Let callers speak their answer, or ask them to confirm important input.

## Permanent fix

**EG25-G with community firmware.** ModemTel loads a small helper into the modem's memory. The helper asks the voice service for these messages itself, next to OpenQTI and without flashing. It can tell the keys of the other person apart from the keys the EG25-G sends.

- It needs `adb`, and it works with one such modem at a time.
- It is gone after a restart of the modem, and ModemTel loads it again.
- The dashboard shows on the modem page if receiving key presses is available.
- ModemTel's logs say how many keys were received or sent, never which ones.

If the connection to the helper drops during a call, ModemTel gets the keys when the connection is back. This worked in our test on a real call. If keys are lost anyway, ModemTel writes a warning to its log.

Not tested: the original Quectel firmware, and more than the one call from a normal phone.

If you write your own helper, these are the messages:

| Part of the message | Meaning |
|---|---|
| Field `0x01`, byte 1 | Call number |
| Field `0x01`, byte 2 | `8`: the other person pressed a key. `1` and `3`: start and end of a key this modem sent |
| Field `0x01`, byte 3 | How many keys follow |
| Field `0x01`, from byte 4 | The keys as text |

**Double keys on the SIM7600G-H, and lost keys.** None yet.
