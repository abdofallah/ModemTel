# SIM7600: silent or choppy calls and USB error 31

## Symptoms

- The call connects but one or both sides hear nothing.
- Audio breaks up, often in the first seconds.
- Reads and writes fail with "A device attached to the system is not functioning" (`ERROR_GEN_FAILURE`, 31).

## Cause

During a call, USB transfers on the AT and audio ports fail briefly and then work again. No errors were seen while the modem was idle.

The failures turn into silent calls when the software closes and reopens the port after each one. In one call with audio off, the old serial library failed 55 of 183 commands. Keeping the port open failed 3 of 188.

Why the transfers fail is not known. It happened with two USB adapters, with adb stopped, and without ModemTel running. The modem firmware and the Windows driver are both still possible.

## What ModemTel does

- Keeps the port open through error 31. It closes the port only if the device is gone or keeps failing for more than 3 seconds.
- Retries failed audio writes, and failed AT writes that are safe to repeat. Answering a call (`ATA`) and answering an operator menu are written only once, because the modem may have received the command even though the write reported an error.
- Sends audio in 40 ms frames with a 200 ms buffer.
- Starts audio when the call is answered, even if the `VOICE CALL: BEGIN` message is lost.

Without retries, 2 to 13% of the audio was lost. With retries and the buffer, none was lost in testing.

The code is in `WindowsSerialPort.cs`, `AtCommandProcessor.cs` and `Simcom7600AudioProcessor.cs`.

## Using the modem from your own software

1. Do not close the port on error 31. For audio, wait about 5 ms and retry the same data. For AT commands, retry only those that are safe to run twice. After a failed `ATA`, `ATD` or menu answer, check the state first, for example with `AT+CLCC`.
2. Keep about 200 ms of audio queued so that a retry is not heard.
3. Do not depend on `VOICE CALL: BEGIN`. Poll `AT+CLCC` as well.

## Permanent fix

None yet. The cause has to be found before the firmware or driver can be patched.
