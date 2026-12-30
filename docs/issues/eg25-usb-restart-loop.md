# EG25-G: USB drops and restart loops

## Symptoms

- Windows repeats the connect and disconnect sound about every 12 seconds.
- Device Manager briefly shows `Android` (`VID_18D1&PID_D00D`), then it disappears.
- The AT, NMEA and sound devices do not appear.

`Android` is the modem's bootloader. The modem is starting, but it restarts before it finishes booting.

## Cause

Not proven. The loop was seen twice. It stopped once after changing the USB adapter and once after moving the modem to another USB port, with no change to the firmware. That points to the connection or its power.

## Fix

1. Unplug the modem for 30 seconds.
2. Check that it is seated firmly in the adapter.
3. Connect it directly to another USB port, without a hub, and leave other modems unplugged.
4. If it still loops, use another adapter.

A loop alone does not mean that the modem is bricked, and it is not a reason to flash it.

## Restart shortly after a call

The modem restarted by itself about 10 seconds after a call, on unmodified community firmware 0.7.4. After it started again, `dmesg` showed:

```
Power-on reason: Triggered from SMPL (sudden momentary power loss)
Power-off reason: Triggered from UVLO (Under Voltage Lock Out)
```

This means the supply voltage dropped too low for a moment. A weak USB port, adapter or cable can cause it, and so can a loose connection.

To check the reason after a restart:

```
adb shell dmesg | grep -i "power-o"
```

Use an adapter or hub with its own power supply. **Do not flash the modem while this happens.** Losing power during a flash can leave it unable to start.

## Only the diagnostic port comes back

If the AT, NMEA and sound devices disappear and only `Quectel USB DM Port` returns, the modem has probably crashed. In this state the port reports itself as `QHSUSB__BULK`, which is Qualcomm's emergency mode. This is different from the restart loop above.

It was seen twice, both times while the experimental [audio patch](eg25-silent-calls-community-firmware.md) was running. Unplug the modem for 30 seconds to restart it.

## Reading flash can hang the modem

On community firmware 0.7.4, reading the raw flash partitions with `dd` over adb hung the modem's Linux system twice. Recovery needed a power cycle. Do not use this method for backups.
