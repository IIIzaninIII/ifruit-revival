# iFruit Revival

Brings back Rockstar's iFruit companion app for GTA V (PC, story mode only) after its servers were
shut down on 12 December 2022. The original Android app runs against a server on your PC, and what it
syncs (Chop the Dog, LS Customs orders) is written straight into the game's memory.

Unofficial fan project, not affiliated with or endorsed by Rockstar Games. You need your own copy of
the game and of the iFruit APK/OBB; none of Rockstar's files are in this repository. Nothing here
touches GTA Online.

## Tested versions

| Part | Version |
|---|---|
| Game | GTA V Enhanced 1.0.1158.16 (Steam), story mode, BattlEye off |
| Phone | Android 17, arm64 |
| iFruit APK | 1.11.44.3 (Google Play, Dec 2019, versionCode 151), SHA-256 `14a114acb81b11c33c737ac13f6e327223a39d4ac394120cdce78c06bae345a0` |
| iFruit OBB | `main.98.com.rockstargames.ifruit.obb` from 1.10.40.4 (131 418 876 bytes, SHA-256 `2939d44c04d8d3f7a01fc519cc436cf903c7f896d8417527069d532fafd39996`) and the 192-byte placeholder `patch.143.com.rockstargames.ifruit.obb` |
| PC | Windows 10/11 with .NET Framework 4.8 |

The PC program finds the game's data by a signature instead of fixed addresses, so other builds
(Legacy, earlier Enhanced) should work too, but only the build above is tested. A few extras (the
"Chop was killed" notice) are only read on 1.0.1158.16.

Tools to build everything (versions used):

| Tool | Version | Used for |
|---|---|---|
| .NET SDK | 8.0 | building `IFruitRevival.exe` (targets .NET Framework 4.8, x64) |
| Python | 3.13 | `apk/build.py` |
| Java (JDK) | 11 | apktool, signer, keytool |
| apktool | 3.0.3, at `~/tools/apktool.jar` | unpacking and rebuilding the APK |
| uber-apk-signer | 1.3.0, at `~/tools/uber-apk-signer.jar` | zipalign and signing |
| adb (Android platform-tools) | 37.0.4 | installing on the phone |

## Installation, step by step

### 1. Get the files

Put these in `binaries/` (not tracked by Git):
- `ifruit-1-11-44-3-google.apk` (the SHA-256 above is checked by the build);
- `main.98.com.rockstargames.ifruit.obb` and `patch.143.com.rockstargames.ifruit.obb` from 1.10.40.4
  (sizes are checked by the build).

### 2. Build the PC program

```powershell
dotnet build -c Release external/IFruitRevival.csproj
```

The program ends up in `external/bin/Release/net48/IFruitRevival.exe`.

### 3. Build the patched APK

```powershell
python apk/build.py
```

Output in `binaries/out/`: `ifruit-revival.apk`, `main.145.com.rockstargames.ifruit.obb` and
`patch.145.com.rockstargames.ifruit.obb`. The first build creates the signing key
`binaries/ifruit-revival.keystore`: keep it, or later builds cannot be installed over the first one.
The build also copies `ifruit-platform-key.txt` (read from your APK) next to `IFruitRevival.exe`;
the PC needs it to read LS Customs plate requests, so build the PC program first.

### 4. Install on the phone

Turn on USB debugging, connect the phone and check that `adb devices` lists it.

```powershell
adb uninstall com.rockstargames.ifruit
adb install binaries/out/ifruit-revival.apk
adb shell "run-as com.rockstargames.ifruit mkdir -p /sdcard/Android/obb/com.rockstargames.ifruit"
adb push binaries/out/main.145.com.rockstargames.ifruit.obb binaries/out/patch.145.com.rockstargames.ifruit.obb /sdcard/Android/obb/com.rockstargames.ifruit/
adb shell "run-as com.rockstargames.ifruit sh -c 'chmod 666 /sdcard/Android/obb/com.rockstargames.ifruit/*'"
```

The OBB folder must be created through `run-as` as shown (Android 11+), or the app cannot read the
files. On Android 17 the `chmod` may print "Operation not permitted"; that can be ignored. Uninstall
only on the first install or when the signing key changed; to update, `adb install -r` is enough and
keeps the app's data.

### 5. Point the app at the PC

Start `IFruitRevival.exe`; it prints its address (example `http://192.168.15.100:8765`). Allow it
through the Windows firewall on private networks. Then tell the app that address:

```powershell
adb shell "run-as com.rockstargames.ifruit sh -c 'mkdir -p /sdcard/Android/data/com.rockstargames.ifruit/files && echo http://192.168.15.100:8765 > /sdcard/Android/data/com.rockstargames.ifruit/files/server.txt'"
```

### 6. First login

Open iFruit and sign in to "Social Club" with any e-mail and any password (there is a single local
account). On the "online policies" screen open both texts, then tap the agree button (closing it with
X cancels the login), and pick "Social Club (PC)".

### 7. Play

1. Start GTA V (BattlEye off) and load a story mode save.
2. Run `IFruitRevival.exe`. Finding the game's data takes a minute or two after the game loads; the
   console then shows "connected".
3. Use the app on the phone. The web viewer at the program's address shows Chop's values and what the
   PC reads from the game.
4. Save the game afterwards so the changes persist.

There is no PIN or password: anyone on your home network can open the viewer and the server, so only
run it on a network you trust.

Console commands: `max` | `h <0-100>` | `t <0-4>` | `c <n>` | `status` | `scan` |
`reset` (restore original values and pause) | `reset default` | `resume` | `cars` | `exit`.
`IFruitRevival.exe --offline` ignores Rockstar's servers completely; `--read-only` never writes Chop.

## What works

Tested on the setup above in December 2026.

| Feature | State |
|---|---|
| App start, login, home screen (both pages) | Works, without any Rockstar server |
| Chop the Dog: feeding, water, cleaning, ball, tricks, collars, minigames | Works |
| Chop's happiness, cleanliness, hunger, training and collar in the game | Works: written into the game, Chop obeys and wears the collar |
| Chop's yard (Forum Drive garden or Franklin's Vinewood Hills house) | Follows where Chop lives in the game |
| Chop killed by the player in the game | The app shows Chop died (game 1.0.1158.16 only) |
| LS Customs: cars of Franklin, Michael and Trevor | Each character's current car from the game; Michael and Trevor unlock as in the story |
| LS Customs: parts and paints for sale | Only parts the story has unlocked; all paints |
| LS Customs: orders | Delivered to the game: drive the same car, undamaged, into LS Customs and pick "Process order". Franklin's first order is free, as in the game |
| LS Customs: license plates | Saved on the PC (`licenseplates.txt`) |
| Social Club name in the app | Your Steam nickname |
| Game store links (GTA III, Vice City, San Andreas, LCS, CTW, GTA V, manual), Store | Open their pages |
| Social Club, Snapmatic, Lifeinvader | Open a generic Rockstar page; the old pages are gone |
| ScriptHookV mod (`mod/`) | Builds, but ScriptHookV does not support 1.0.1158.16 yet; the PC program replaces it |

Known gaps:
- The GTA LCS and GTA CTW icons are a generic beach image: they are not in the 1.10 OBB.
- The real `patch.145` OBB is lost; whatever it added (probably cosmetic) is missing.
- Changes in the game reach the app only while `IFruitRevival.exe` runs.

## What differs from the original app

The APK is Rockstar's 1.11.44.3 with these changes (details in `apk/README.md`):

| Where | Change | Why |
|---|---|---|
| Signature | Re-signed with a local key | Rockstar's key is not available |
| OBB | 1.10.40.4's main OBB under 1.11's name; the app accepts the 192-byte placeholder patch OBB | 1.11's own OBB is lost |
| Network (`andHttp`) | Every Rockstar address goes to the PC from `server.txt` | Rockstar's servers are gone |
| Manifest | Cleartext HTTP, `debuggable` (for `run-as`), heap pointer tagging off, drawing beside the camera cut-out | Android 12+ and the local HTTP server |
| Start-up | Storage permission no longer blocks start-up | Not needed to read the OBB |
| Labels | Width measured like current Android draws it; one-line texts that are slightly too wide get narrower letters | Ends of texts were cut ("PESO" showed as "PESC") |
| `libifruit.so`: sunset | The December 2022 shutdown dialog is skipped | Otherwise the app stops there |
| `libifruit.so`: cloud key | The app's config is decrypted with our own key | The PC writes its own config |
| `libifruit.so`: login crash | The login password field is never freed | It is freed twice, and Android 17 closes the app |
| `libifruit.so`: Portuguese | The Plates tab title shows "n/n placas" | The Portuguese table lacked that text |
| `libifruit.so`: images | PC players get the default tab icons; the plate buttons use images the OBB has | The PC images are not in the OBB |
| `libifruit.so`: Chop's yard | The yard follows where Chop lives, as in 1.10 | 1.11 always showed Vinewood Hills |

The game itself is not modified on disk: the PC program only reads and writes its memory while it runs.

## Repository

- `external/`: the PC program (`IFruitRevival.exe`): Social Club emulator for the app, web viewer, and
  the bridge that writes into the game's memory (no ScriptHookV needed).
- `apk/`: builds the patched iFruit APK (see `apk/README.md`).
- `shared/`: Chop rules, the local HTTP server (port 8765), the Social Club emulator, LS Customs data.
- `web/`: the viewer, with an opt-in manual edit mode.
- `mod/`: the same bridge as a ScriptHookVDotNet mod (F7 menu), for when ScriptHookV supports your build.
- `tests/`: logic and server tests (`dotnet run --project tests/Tests.csproj`).
- `docs/`: analysis of the original APK.
- `binaries/`: original APK/OBB and build output (not tracked).

Full context: `CLAUDE.md`. Data from versions named ChopApp (`ChopApp.state`, `.original`) is picked
up automatically.

## License

The code in this repository is under the [MIT License](LICENSE). It covers only this project's own
code and documents: GTA V, the iFruit app, its OBB files and every name, image and text in them
belong to Rockstar Games / Take-Two Interactive and are not included here.
