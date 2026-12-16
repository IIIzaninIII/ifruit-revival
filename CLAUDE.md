# iFruit Revival — project context

Bring back the GTA iFruit app (servers shut down on 2022-12-12), starting with "Chop the Dog", for
GTA V on PC, story mode only. Formerly "Chop Revival" (program ChopApp). Owner: Zanin (developer). The repository is in English;
Zanin usually chats in Brazilian Portuguese, so reply in Portuguese unless asked otherwise.

## Current state

| Part | Folder | Status |
|---|---|---|
| Tamagotchi logic + local HTTP server | `shared/` | Done, tested (`tests/`) |
| Web viewer with opt-in manual edit | `web/index.html` | Done, embedded in both binaries |
| ScriptHookVDotNet mod (F7 menu) | `mod/` | Builds; **blocked**: no ScriptHookV for Zanin's game build |
| PC program `IFruitRevival.exe` (writes to process memory) | `external/` (console; `GameLink.cs` is the shared core) | **Working** on Zanin's PC ("connected") |
| Launcher `iFruitRevival.exe` (window: server + game link, APK build, adb install) | `launcher/` | Builds a byte-identical APK to the old Python build; installs over adb |
| Original iFruit APK talking to the local server | `apk/` + `shared/RosEmulator.cs` | Login, Chop and save sync work on the phone |

Zanin's setup: Windows, GTA V **Enhanced 1.0.1158.16** (Steam,
`C:\Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V Enhanced`), BattlEye off.
ScriptHookV only supports up to 1158.13, so the mod does not load. Phone runs **Android 17**.

## How the game consumes the app data (decompiled scripts)

`social_controller.ysc`, when `APP_DATA_VALID()` is true:
```c
APP_SET_APP("dog"); APP_SET_BLOCK("saveData");
// keys read: happinessDecrement, happinessTimer(?), time_stamp, happiness, cleanliness,
//            hunger, trainingLevel, collar, usedApp
happiness = clamp(APP_GET_INT("happiness") - ((cloudTime - time_stamp) / timer) * decrement, 0, 100);
SAVE.f_APP.f_254     = happiness (float)      // f_254.f_1 cleanliness, f_254.f_2 hunger (float)
SAVE.f_APP.f_254.f_3 = trainingLevel (0..4)   // 1 sit, 2 paw, 3 beg, 4 pet
SAVE.f_APP.f_254.f_4 = collar                 // texture of Chop ped component 3; default 4
SAVE.f_APP.f_254.f_5 = 1                      // "data valid"
SAVE.f_APP.f_263     = usedApp != 0           // without it chop.c ignores the collar
// also: STAT_SET_BOOL("CHOP_APP_USED"); and the game SENDS "chopSafeHouse" (0/1) back (APP_SAVE_DATA)
```
No notification is shown on sync, even in the original game.
The game → app dog file `GTA5/dog/gamesc.json` is built by `RosEmulator.GameDogJson`. `chopSafeHouse` is
bit 0 of save f_7236[6] (func_205(6); array size 10, read by `MemoryBridge.ChopSafeHouse`): 1 = Chop at
Franklin's Vinewood Hills house. App 1.11 always built the Vinewood Hills scene (only the ambience
followed the value); `launcher/NativePatches.cs` restores 1.10's choice (Forum Drive garden at 0). `chopKilled`: while Global_33961 (set by
chop.c when the player kills Chop) is on, the game sends a new random int; libifruit, on a value different
from the stored one, sets happiness 0 and `ChopTutorialDead` = 1. That global is outside the save; on
Enhanced 1.0.1158.16 it is Global_33978 (+17, verified by killing Chop in game: 1 from the kill until
Chop respawns; 33979 is chop.c's Global_33962, on while the player interacts with Chop). `MemoryBridge.ChopKilledByPlayer` reads it only when the app struct sits at slot 135117
of its allocation, and the program sets a new `RosEmulator.ChopKilled` on each 0 → 1.
Without valid data, `chop.c` (func_43) treats Chop as unhappy (returns 2) and refuses tricks.
Ranges: >66 happy (does tricks), 33–66 obeys, <=33 refuses.

Addresses (each global = 8 bytes):

| Build | SaveGlobal | AppBlock |
|---|---|---|
| Legacy b3407 | 114135 | 20122 |
| Enhanced (earlier) | 114931 | 20125 |
| Enhanced 1.73 | 114990 | 20127 |

**Stable signature** of the app struct (main.c, `struct<292>`): slots +0, +130, +273, +277 hold 3.
`external/MemoryBridge.cs` scans the process's private RW memory for this signature, so it works on
any build without an address table. It keeps the game's own values in `IFruitRevival.original` for `reset`.
The game also keeps identical **copies** of the save globals in its big heap (a 640 MB allocation on
Enhanced) that it never updates; writing there has no effect. The live struct sits in a small allocation
of its own, at slot `(global index & 0x3FFFF)` (Enhanced 1.0.1158.16: slot 135117 = 114990 + 20127), and
the scan picks that one. With several candidates left it writes nothing. `--read-only` never writes Chop.

**Car orders (app → LS Customs), verified in game:** the app's order is `GTA5/car/appsc.json`
(`sp0/1/2_order`). Order c lives in the app struct at slot 131 + c×41 (model, colours, mods, plate text
at f_28, plate back f_32...). social_controller's own processing needs Rockstar's cloud and never runs,
so `MemoryBridge.WriteCarOrder` writes the order already accepted (`f_36` = 1). carmod_shop then offers
"Process order" when that character drives in with the same model **and the car needs no repair**,
applies it and clears `f_36`. `external/Program.cs` does this automatically: each new order in the app's
cloud file is written into the game (`shared/CarOrder.cs` parses it); applied order uids go to
`car-orders-applied.txt` so they are never delivered twice. Verified in game. `cars` dumps the orders;
`--log-car-orders` records every change in `car-orders.txt`. The game → app car file
`GTA5/car/gamesc.json` is built by `shared/CarGameData.cs` and written to `cloud/` by the program; without
it the app only shows Franklin. On start the program keeps the last file built from the game (appUID set),
so restarts do not reset cars or order counts. Characters start locked (`carUnlocked=0`) until the game is
read; then they unlock like social_controller's default-car upload (`MemoryBridge.StoryCharacters`, verified
in game): Franklin always, Michael / Trevor once the first mission is done (save f_9094.f_330[0]), the
character is playable (f_2370.f_539.f_2348[c]) and not killed in the ending (f_9094.f_99.f_58[135]/[136]).
Those slots are read relative to the app struct and only trusted when the arrays' size slots read 3/100/146.
Per character it sends the car the game keeps for the app (slots 1 + c×43, 43 fields, updated by LS Customs;
mapped like social_controller's upload), or the default car from func_210 when that block is empty.
Michael's default is the Premier instead of the Tailgater while story flag f_58[128] is set and [131] is not
(func_486); func_210 has no values for it, so only carUnlocked/carModel/tyre smoke keys are sent.
`spUnlocks`: unlockBitset1/2 are built like func_479/func_435 from the story's LS Customs unlock bitset
(save f_2370.f_539.f_2241, 5 words; `MemoryBridge.CarModUnlocks`), so the app only sells parts the game
sells; paints (carColoursUnlocked0..5) are all unlocked, as in story mode. `appdata` carries the game's appUID (slot 272) and
`orderCount_sp0..2` = orders LS Customs applied (f_285, slots 286..288): the app shows Franklin's order
"on the house" only while his count is 0, matching the game's free first order. The app's price and
summary are computed against this car, so they match what LS Customs charges. Verified in game and app.
When that file changes, the server answers the app's open `Presence.asmx/WaitMessage` with the line
`{"ros.cloud.file.changed":"/members/sc/<RockstarId>/GTA5/car/gamesc.json"}` (libifruit checks the id and the
watched path); the app downloads the car files again at once, so applied lines leave its order sheet.
The only other Presence message the app knows is `ros.presence.kicked` (signs the app out; unused).

## Original APK (in progress; see docs/apk-analysis.md and apk/README.md)

In `binaries/` (not in Git): `ifruit-1-11-44-3-google.apk`, the last release (Dec 2019), plus
`iFruit_1.10.40.4.apk` and its OBBs `main.98` (same size as the `main.145` that 1.11 wants) and the
192-byte placeholder `patch.143`. The launcher (`launcher/`, `iFruitRevival.exe`) builds the patched APK from them
(window, or `iFruitRevival.exe --build <apk> <main obb> <patch obb>` into `output/` next to the exe).
- SHA-256 `14a114acb81b11c33c737ac13f6e327223a39d4ac394120cdce78c06bae345a0`
- Rockstar v1 signature (CN=Rockstar Games, OU=Publisher) **valid**, all 630 files intact.
- `com.rockstargames.ifruit`, versionCode 151, minSdk 18, **targetSdk 28**.
- ABIs: `arm64-v8a` and `armeabi-v7a`. Main logic is in **`lib/arm64-v8a/libifruit.so` (native C++, 5.8 MB)**;
  the Java side is small (`classes.dex`, packages `com.rockstargames.ifruit`, `com.rockstargames.hal`).
- Needs an OBB (cache) in `/Android/obb/com.rockstargames.ifruit/`.
- Permissions include CHECK_LICENSE (Google Play licensing; may need to be bypassed).

### Goal
1. Install and launch on Android 17 (re-sign with our own key; fix whatever the OS rejects).
2. Skip or emulate the Social Club login.
3. Redirect the `dog/saveData` sync to the local server (`shared/ChopServer.cs`), implementing the
   routes/format the app expects. That server already runs on the PC (port 8765) inside
   `external/`, which writes to the game's memory.
4. End result: original app on the phone → server on the PC → game.

### Suggested plan
1. Decompile: `apktool d`, `jadx` on the dex; Ghidra/radare2 on `libifruit.so` (arm64).
2. Map: URL/host strings (look for `rockstargames`, `ros.`, `scs`, `cloud`, `prod.`), the keys above,
   login/ticket routines, TLS (pinning?), and where the Chop block is serialized.
3. Pick a redirect method: patch hosts/URLs in the binary (same length or shorter) and/or
   accept HTTP/our own certificate; alternatively a local proxy/DNS.
4. Implement the discovered protocol routes in `shared/ChopServer.cs` (or a new module),
   mapping them to `ChopState`.
5. Loop: `apktool b` → `zipalign` → `apksigner` → `adb install` → `adb logcat`.

## Conventions
- Code, comments, UI text and docs in English.
- Never commit the APK/OBB or anything extracted from them.
- Build: `dotnet build -c Release launcher/IFruitRevival.Launcher.csproj` (the launcher, net48 x64) or
  `external/IFruitRevival.csproj` (console version); tests: `dotnet run --project tests/Tests.csproj`.
- Releases: `launcher/package.ps1` builds `iFruitRevival-<version>.zip`; it holds only our own code.
- Story mode only; nothing that touches GTA Online.
