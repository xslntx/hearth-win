# Hearth for Windows

The native Windows client for a self-hosted [Hearth](https://github.com/modnite/hearth-server)
server: chat, calls, screen sharing. Built with the .NET 2.0 compiler that ships with
Windows so the output runs from Windows XP through Windows 11.

## Build

    build.bat

Uses `%WINDIR%\Microsoft.NET\Framework\v2.0.50727\csc.exe`, no SDK or NuGet needed.
Output: `dist\hearth.exe` plus `call\livekit_ffi.dll` (the LiveKit native SDK, shipped
separately — it is not part of this repository).

## Offline checks

    hearth.exe --selftest-app      # UI and logic checks
    hearth.exe --selftest-call     # call component and signalling checks

`--selftest-app` is expected to report 71 passed, 0 failed.

## Assets that are not in this repository

The Luna look is drawn in code. These optional files make it match Windows XP exactly and
are **deliberately not included**, because they are Microsoft or Windows Live Messenger
artwork and not ours to redistribute:

    assets/luna.pak            extracted Luna bitmaps (tools/pack-luna.py builds it)
    assets/pp.png              default display picture
    assets/border-wlm.png      display picture frame
    assets/border-wlm@2x.png   display picture frame, high DPI
    assets/nudge.wav           nudge sound

Without them the client still builds and runs: it draws a plain picture frame, a default
picture, and synthesises the nudge.

## Notes

- `STATUS.md` is the release log: what shipped, when, and what was verified rather than assumed.
- The call component is optional. Without `call\livekit_ffi.dll` the client runs as a
  messenger and hides the call UI.
