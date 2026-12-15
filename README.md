# iFruit Revival

Brings back Rockstar's iFruit companion app for GTA V (PC, story mode only) after its servers were
shut down in December 2022. The original Android app runs against a server on your PC, and the
"Chop the Dog" data it syncs is written straight into the game.

Unofficial fan project, not affiliated with or endorsed by Rockstar Games. You need your own copy of
the game and of the iFruit APK/OBB; none of Rockstar's files are in this repository.

- `external/` — the PC program (`IFruitRevival.exe`): fake Social Club server for the app, web viewer,
  and the bridge that writes Chop's data into the game's memory (no ScriptHookV needed).
- `apk/` — builds the patched iFruit APK that talks to the PC instead of Rockstar (see `apk/README.md`).
- `shared/` — Chop rules, the local HTTP server (port 8765) and the Social Club emulator.
- `web/` — viewer for Chop's values, with an opt-in manual edit mode.
- `mod/` — the same bridge as a ScriptHookVDotNet mod (F7 menu), for when ScriptHookV supports your build.
- `tests/` — logic and server tests.
- `binaries/` — original APK/OBB (not tracked).

Full context and next steps: `CLAUDE.md`.

## Using it
1. Start GTA V (BattlEye off) and load your story mode save.
2. Run `IFruitRevival.exe`. It shows the address for the phone. There is no PIN or
   password: anyone on your home network can open the viewer, so only run it on a network you trust.
3. On the phone, use the patched iFruit app (see `apk/README.md`), or open the address in a browser
   to see Chop's values.
4. Console commands: `max` | `h <0-100>` | `t <0-4>` | `c <n>` | `status` | `scan` |
   `reset` (restore original values and pause) | `reset default` | `resume` | `exit`.
5. Save the game afterwards to persist the values.

`IFruitRevival.exe --offline` ignores Rockstar's servers completely (to check that the app still works
if they go away).

Data from versions named ChopApp (`ChopApp.state`, `.original`) is picked up automatically.

## Build
```
dotnet build -c Release external/IFruitRevival.csproj
dotnet run --project tests/Tests.csproj
```
