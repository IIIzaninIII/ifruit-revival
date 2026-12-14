# Chop Revival

Recreates the "Chop the Dog" part of the iFruit app for GTA V (PC, story mode).

- `external/` — program that writes Chop's data straight into the game's memory (no ScriptHookV needed).
- `mod/` — the same idea as a ScriptHookVDotNet mod (F7 menu), for when ScriptHookV supports your build.
- `shared/` — Tamagotchi rules and the local HTTP server (phone app, port 8765, PIN).
- `web/` — companion app served from the PC.
- `tests/` — logic and server tests.
- `binaries/` — original APK/OBB (not tracked).

Full context and next steps: `CLAUDE.md`.

## Using the external program
1. Start GTA V (BattlEye off) and load your story mode save.
2. Run `ChopApp.exe`. It shows the phone app address and PIN.
3. Console commands: `max` | `h <0-100>` | `t <0-4>` | `c <n>` | `status` | `scan` |
   `reset` (restore original values and pause) | `reset default` | `resume` | `exit`.
4. Save the game afterwards to persist the values.

## Build
```
dotnet build -c Release external/ChopAppExternal.csproj
dotnet run --project tests/Tests.csproj
```
