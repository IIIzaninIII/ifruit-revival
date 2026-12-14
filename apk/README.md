# Patched iFruit APK (original app → local server)

Option A from [docs/apk-analysis.md](../docs/apk-analysis.md): iFruit 1.11.44.3 (arm64) with the main
OBB from 1.10.40.4, redirected to the Chop Revival server on the PC.

Nothing from the APK/OBB is committed. `build.py` patches the user's own copy in `binaries/`.

## What the patch changes

| File | Change |
|---|---|
| `com/rockstargames/hal/andHttp` | `GET`, `AsyncGET`, `HEAD`, `POST` pass the URL through `Redirect.rewrite` |
| `com/rockstargames/hal/andHttp.log`, `PresenceConnection.pLog` | empty stubs now log to logcat (tag `ChopRevival`) |
| `com/rockstargames/hal/andFile` | expected `patch.145` size 170282 → 192 (the placeholder we have) |
| `com/rockstargames/ifruit/StartupActivity` | storage-permission result forced to "granted" |
| `AndroidManifest.xml` | `usesCleartextTraffic="true"`, `debuggable="true"` |
| new `com/choprevival/Redirect` ([smali](smali/com/choprevival/Redirect.smali)) | reads `server.txt`, rewrites `http(s)://X.rockstargames.com/...` → `<server>/X.rockstargames.com/...` |

The app is re-signed with a local key (`binaries/chop-revival.keystore`, created on the first build;
keep it, or later builds cannot be installed over the first one).

## Build

Needs Java, `~/tools/apktool.jar` (3.0.3) and `~/tools/uber-apk-signer.jar` (1.3.0); override the
paths with `APKTOOL_JAR` / `UBER_SIGNER_JAR`.

```powershell
python apk/build.py
```

Output in `binaries/out/`: `ifruit-chop-revival.apk`, `main.145…obb`, `patch.145…obb`.

## Install on the phone

USB debugging on, phone connected (`adb devices` lists it). Uninstall any older iFruit first
(different signature).

```powershell
adb install -r binaries/out/ifruit-chop-revival.apk
```

```powershell
adb shell mkdir -p /sdcard/Android/obb/com.rockstargames.ifruit
```

```powershell
adb push binaries/out/main.145.com.rockstargames.ifruit.obb binaries/out/patch.145.com.rockstargames.ifruit.obb /sdcard/Android/obb/com.rockstargames.ifruit/
```

Open iFruit once and close it (so Android creates the app's own `files` folder), then point the app
at the PC (the external program prints the exact address at start-up):

```powershell
adb shell "echo http://192.168.0.10:8765 > /sdcard/Android/data/com.rockstargames.ifruit/files/server.txt"
```

If `adb shell` cannot write there on your Android version, use the debuggable build instead:

```powershell
adb shell "run-as com.rockstargames.ifruit sh -c 'echo http://192.168.0.10:8765 > /sdcard/Android/data/com.rockstargames.ifruit/files/server.txt'"
```

## Use

1. Start `ChopAppExternal.exe` on the PC (port 8765; allow it through the Windows firewall on private
   networks).
2. Open iFruit, log in to "Social Club" with any e-mail and the **PIN** shown by the program as the
   password.
3. Everything the app sends is in `ros-log.txt` next to the program; uploaded cloud files are in
   `cloud/`.

## Debug

```powershell
adb logcat -s ChopRevival:I StartupActivity:I andFile:I HAL:E AndroidRuntime:E
```

First-run checklist: `server = http://…` appears (server.txt read); `URL https://… -> http://…`
lines appear; the PC console shows `iFruit POST …/auth.asmx/CreateTicketSc3 -> 200`. Anything
answered with 404 in `ros-log.txt` is a route still to implement.
