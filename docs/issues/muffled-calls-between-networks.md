# Muffled calls between networks

## Symptoms

The caller's voice is muffled on some calls. Other calls to the same modem are clear.

## Cause

In testing it followed the SIM and its network, not the modem:

| Same phone on operator A calls | SIM7600G-H | EG25-G |
|---|---|---|
| SIM on operator A | Clear | Clear |
| SIM on operator B | Muffled | Muffled |

The SIM cards were swapped between the modems to test this. The muffling stayed with the operator B number, and the voice was already muffled when it reached the PC.

The exact reason is not known. Crossing networks does not always cause it: a call from the same phone to another phone on operator B was clear. The voice quality agreed for each call is a possible explanation, but it was not confirmed.

## What ModemTel does

Nothing. The sound is lost before it reaches the modem's audio output.

## What helps

- Give callers a number on their own network.
- To check your own setup, swap the SIM cards between two modems and repeat the call. If the problem moves with the SIM, the modem is not the cause.
