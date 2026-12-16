# Patched iFruit APK (original app → local server)

Option A from [docs/apk-analysis.md](../docs/apk-analysis.md): iFruit 1.11.44.3 (arm64) with the main
OBB from 1.10.40.4, redirected to the iFruit Revival server on the PC.

Nothing from the APK/OBB is committed. The launcher ([`launcher/ApkBuilder.cs`](../launcher/ApkBuilder.cs)) patches the
user's own copy.

## What the patch changes

| File | Change |
|---|---|
| `com/rockstargames/hal/andHttp` | `GET`, `AsyncGET`, `HEAD`, `POST` pass the URL through `Redirect.rewrite` |
| `com/rockstargames/hal/andHttp.log`, `PresenceConnection.pLog` | empty stubs now log to logcat (tag `IFruitRevival`) |
| `com/rockstargames/hal/andFile` | expected `patch.145` size 170282 → 192 (the placeholder we have) |
| `com/rockstargames/ifruit/StartupActivity` | storage-permission result forced to "granted" |
| `AndroidManifest.xml`, `res/values*/styles.xml` | `usesCleartextTraffic`, `debuggable`, `allowNativeHeapPointerTagging=false`; main screen may draw beside the camera cut-out |
| `com/rockstargames/hal/andLabel` | auto-sized labels measure the advance width (`measureText`), not the ink bounds |
| `com/rockstargames/hal/andLabel$andLabelImpl` | `onDraw` calls `LabelFit.fit` and redraws when it changed the scale |
| `lib/arm64-v8a/libifruit.so` | see [`launcher/NativePatches.cs`](../launcher/NativePatches.cs): only `hal::PasswordInput` is never destroyed (Android 17 Scudo double free on login); skip Rockstar `kill_switch` sunset dialog; our own cloud config key; Portuguese plate counter text; PC players use the default images; Chop's yard picked from `chopSafeHouse` (Forum Drive garden at 0, as in 1.10) |
| new `com/ifruitrevival/Redirect` ([smali](smali/com/ifruitrevival/Redirect.smali)) | reads `server.txt`, rewrites `http(s)://X.rockstargames.com/...` → `<server>/X.rockstargames.com/...` |
| new `com/ifruitrevival/LabelFit` ([smali](smali/com/ifruitrevival/LabelFit.smali)) | narrows the letters of a one-line label that is up to 40% too wide for its fixed width |

An earlier build made every native object's Release never destroy it. That stopped the login crash
but left the old yard's objects alive after each minigame (Chop walked off, poop, ball, food and water
stopped working); only the password field is exempt now.

The app is re-signed with a local key (`ifruit-revival.keystore` next to the launcher, created on the first build;
keep it, or later builds cannot be installed over the first one).

## Build and install

Use the launcher (see the main README), or from a console:

```powershell
iFruitRevival.exe --build <apk> <main.98 obb> <patch.143 obb>
iFruitRevival.exe --install
```

Output in `output\` next to the launcher: `ifruit-revival.apk`, `main.145…obb`, `patch.145…obb`.

It also writes `ifruit-platform-key.txt`, read from your copy of the APK, next to the launcher. The app
encrypts game-service request bodies (LS Customs plates) with this key: RC4 with a per-request key, see
`DecryptBody` in `shared/RosEmulator.cs`. Without the file the plates still work in the app, but the
PC cannot read or keep them. The key is Rockstar's, so it is never committed. To write only the key:
`iFruitRevival.exe --key-only <apk>`.

What `--install` does by hand (USB debugging on; `run-as` works because the build sets
`android:debuggable="true"`):

```powershell
adb install -r output/ifruit-revival.apk
adb shell "run-as com.rockstargames.ifruit mkdir -p /sdcard/Android/obb/com.rockstargames.ifruit"
adb push output/main.145.com.rockstargames.ifruit.obb output/patch.145.com.rockstargames.ifruit.obb /sdcard/Android/obb/com.rockstargames.ifruit/
adb shell "run-as com.rockstargames.ifruit sh -c 'chmod 666 /sdcard/Android/obb/com.rockstargames.ifruit/*'"
adb shell "run-as com.rockstargames.ifruit sh -c 'mkdir -p /sdcard/Android/data/com.rockstargames.ifruit/files && echo http://192.168.15.100:8765 > /sdcard/Android/data/com.rockstargames.ifruit/files/server.txt'"
```

On Android 11+ the OBB folder must be created by the app itself (`run-as`): created as `shell`, the
files are unreadable and the app deletes or ignores them. On Android 17 the `chmod` may print
"Operation not permitted"; the pushed files are already readable, so it can be ignored. When the
phone has a copy signed with another key, `adb install -r` fails: uninstall it first.

## Use

1. Start the launcher on the PC (port 8765; allow it through the Windows firewall on private
   networks).
2. Open iFruit, log in to "Social Club" with any e-mail and any password (there is a single
   local account). On the first login, open both texts on the "online policies" screen, then tap the
   agree button (closing that screen with X cancels the login), and pick "Social Club (PC)".
3. Everything the app sends is in `ros-log.txt` next to the program; uploaded cloud files are in
   `cloud/`. Nothing here depends on Rockstar's servers:
   - `v3_appconfig_and.xml` (start-up config, required for login) is written by the server and
     encrypted with our own key; the build puts that key into `libifruit.so` in place of Rockstar's.
   - Country list (required for login): Rockstar's if its CDN still has it, otherwise built from
     Windows' region data.
   - Terms and privacy policy: Rockstar's originals if the CDN has them (cached in `ros-static/` next
     to the program), otherwise a short local notice.
   - Localisation override: an empty one of our own (the app keeps its built-in texts; a fresh
     install will not log in without the file). The DLC list is empty.
   Start the program with `--offline` to check the app without anything from Rockstar.
   An APK built before this change still has Rockstar's key: rebuild and reinstall it.
4. Chop sync: the app uploads its save as `GTA5/dog/appsc.json` (values go into the simulation,
   clamped to 0..100 / training 0..4) and reads `GTA5/dog/gamesc.json`, which the server builds from
   the current simulation, i.e. what the game side has.

### Home screen

The server's start-up config lists the same 15 items as Rockstar's last one, in two pages. Tested
on Android 17 in December 2026:

| Item | What it does | State |
|---|---|---|
| Chop The Dog, Settings | Run inside the app | Work |
| GTA LCS, GTA III, Vice City, San Andreas, GTA CTW, GTAV Manual | Open the game's Play Store page (or the game itself if installed) | Work; all pages still exist |
| Store | Opens the Rockstar Store in the browser | Works |
| GTA V | Opens the GTA V page on rockstargames.com (address built into the app) | Works |
| Social Club, Snapmatic, Lifeinvader | Open the browser; the old pages are gone and Rockstar redirects to its home or games page | Open a generic page |
| LS Customs | Runs inside the app; cars and unlocks come from the game, orders are delivered to it | Works |

- GTA LCS and GTA CTW show a generic beach image: their icons are not in the 1.10 OBB we use.
- The web links depend on Rockstar's sites. If they go away, those items open an error page;
  the rest of the app is not affected.

## Debug

```powershell
adb logcat -s IFruitRevival:I StartupActivity:I andFile:I HAL:E AndroidRuntime:E DEBUG:F
```

First-run checklist: `server = http://…` appears (server.txt read); `URL https://… -> http://…`
lines appear; the PC console shows `iFruit … -> 200` for Titles and later
`CreateTicketSc3 -> 200`. Anything answered with 404 in `ros-log.txt` is a route still to implement.
