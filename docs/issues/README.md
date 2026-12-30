# Known modem issues

Each page lists the symptoms, the cause, what ModemTel does about it, and the permanent fix if there is one.

| Issue | Modem | ModemTel | Permanent fix |
|---|---|---|---|
| [Silent calls and USB error 31](sim7600-usb-errors-silent-calls.md) | SIM7600 | Handled | Root cause not found |
| [No audio on the call after a hang-up](sim7600-audio-freeze-after-hangup.md) | SIM7600 | Partly covered | Not reproduced yet |
| [Audio stuck at 16 kHz](sim7600-stuck-at-16khz.md) | SIM7600 | Resets the modem automatically | Not needed |
| [USSD needs 2G, and early answers are refused](sim7600-2g-answer-and-ussd.md) | SIM7600 | Optional 2G switch for balance checks, off by default | None known |
| [Key presses missing or doubled](key-presses.md) | Both | Works from a normal phone on the SIM7600G-H, not on the EG25-G | EG25-G: cause found in the community firmware, a fix without flashing worked in a first test and is not part of ModemTel yet |
| [Silent calls on community firmware](eg25-silent-calls-community-firmware.md) | EG25-G | Handled | Experimental firmware patch, unstable, do not flash |
| [HD voice (16 kHz)](hd-voice.md) | Both | Supported, off by default | Needs an HD call from the network |
| [Muffled calls between networks](muffled-calls-between-networks.md) | Both | Not applicable | Use a number on the caller's network |
| [PC sounds in calls](eg25-windows-default-sound-device.md) | EG25-G | Warns in the log | Choose another default device |
| [USB drops and restart loops](eg25-usb-restart-loop.md) | EG25-G | Not applicable | Better port, adapter or power |

## Test setup

- SIM7600G-H, firmware `LE20B04SIM7600G22`, SIMCom Windows driver 2.1.2.1
- EG25-G, community firmware (OpenQTI 0.7.4)
- Windows, both modems on USB adapters

Results on other firmware, drivers or Linux may differ.

## Keep the PC off the SIM's data plan

Windows can use the modem as a mobile data connection. If you only want calls, disable the modem's network adapter in Network Connections. Windows can create a new, enabled adapter when the modem moves to another USB port, so check again after moving it.
