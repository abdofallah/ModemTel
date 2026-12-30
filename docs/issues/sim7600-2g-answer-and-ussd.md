# SIM7600: USSD needs 2G, and 2G calls refuse an early answer

## Symptoms

- A USSD code gets no reply while the modem is on 4G.
- After switching to 2G, `ATA` returns `NO CARRIER` and the caller keeps hearing the ring tone.
- After a USSD menu, the modem refuses to return to 4G for up to a minute.

## Cause

**USSD on 4G.** On the network we tested, USSD menus were answered only on 2G. Other networks may answer on 4G.

**Early answer.** On 2G, `AT+CLCC` lists the incoming call about 1.1 seconds before the first `RING` line. The modem refuses `ATA` until that line arrives.

| When `ATA` was sent | Answered |
|---|---|
| Before the first `RING` line, on 2G | 0 of 6 |
| After the first `RING` line, on 2G | 5 of 5, in 0.75 to 1.1 seconds |

An open USSD menu made no difference.

This applies to the SIM7600. The EG25-G sent no `RING` line on its AT port in our tests, so waiting for one only delays the answer there.

**Slow return to 4G.** After `AT+CUSD=2` closes the menu, `AT+CNMP=2` can return an error for up to a minute.

## Using the modem from your own software

1. Read the current mode with `AT+CNMP?` and save it somewhere that survives a restart.
2. Switch to 2G with `AT+CNMP=13`, wait until the modem is registered, then send the USSD code.
3. Close the menu with `AT+CUSD=2`.
4. Restore the saved mode. If it is refused, keep trying for at least a minute.
5. On the SIM7600, answer calls after the first `RING` line, not when `AT+CLCC` first shows them. Stop waiting after about 3 seconds and try `ATA` anyway.
6. On the EG25-G, do not wait for a `RING` line. Send `ATA` when `AT+CLCC` shows the call, and try again if it is refused.

ModemTel works this way. In one real call during a balance check on 2G, the SIM7600G-H answered about 4 seconds after `AT+CLCC` first showed the call.

## Permanent fix

None known. The timing is inside the modem firmware.
