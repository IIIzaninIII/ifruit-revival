# iFruit APK analysis (Phase 1: investigation only)

Target: `binaries/ifruit-1-11-44-3-google.apk` (SHA-256 `14a114ac…bae345a0`, matches CLAUDE.md;
note the file name uses hyphens). `com.rockstargames.ifruit` 1.11.44.3, versionCode 151,
minSdk 18, targetSdk 28. No OBB is present in `binaries/`.

Nothing was patched. Decompiled output lives in `binaries/decompiled/` (git-ignored).

## Tooling

| Tool | Version | Source |
|---|---|---|
| Java | 27 | already installed |
| Python | 3.13 | already installed |
| adb (platform-tools) | 37.0.4 | `winget install Google.PlatformTools` |
| jadx | 1.5.7 | `winget install Skylot.jadx` (CLI: `java -cp …/lib/jadx-gui-1.5.7-all.jar jadx.cli.JadxCLI`) |
| apktool | 3.0.3 | GitHub release jar, `C:\Users\iiiza\tools\apktool.jar` |
| radare2 | 6.2.6 | GitHub release, `C:\Users\iiiza\tools\r2\` |

Ghidra was not needed. radare2's `aa/aar` finds no xrefs into `.rodata` on this binary
(ARM64 `adrp`+`add`/`ldr` pairs), so references were found with a small linear `adrp`-pair scanner
and then read with `pd` + `asm.emu`.

Still missing for Phase 2: `zipalign`/`apksigner` (Android build-tools), or use `uber-apk-signer`.

## Architecture

* **Java** (`classes.dex`) is a thin HAL: `com.rockstargames.hal.*` wraps views, files, prefs and
  **HTTP**. `com.rockstargames.ifruit.*` is just `StartupActivity` (permissions + OBB),
  `MainActivity` and the OBB downloader.
* **Native** `lib/arm64-v8a/libifruit.so` (C++, stripped apart from JNI exports) holds all app
  logic, URL building, XML/JSON parsing, the Chop mini-game and the Social Club client.
* Bundled libs: Apache HttpClient (own copy in the dex), Android support v4/v7, Facebook SDK 3.x,
  Google LVL + APK Expansion downloader, Amazon home widget.

### All network traffic goes through Java

Native code calls the static methods of `com.rockstargames.hal.andHttp`:

```java
HEAD(int id, String url)
GET(int id, String url, String headers)        // headers = "Name:Value\n…"
AsyncGET(int id, String url, String headers)
POST(int id, String url, String headers, byte[] body)  // Presence.asmx/WaitMessage → long-poll thread
```

Results go back through the natives `onReceivedResponse/onReceivedData/onConnectionFinished/onError`.
The client is `org.apache.http.impl.client.DefaultHttpClient` with default params:

* **No certificate pinning.** Default `SSLSocketFactory` → system trust store only (targetSdk 28,
  no `networkSecurityConfig`, so user-installed CAs are **not** trusted).
* `andHttp.log()` and `PresenceConnection.pLog()` are empty stubs (`DEFINES.HTTP_SPAM = false`);
  making them call `Log.i` gives full request/response logging in logcat.

This is the single best interception point (see Recommendation).

## Servers and URLs

URLs are assembled in native code from pieces (many as inline 8/16-byte constants, so they do not
show up as whole strings). Reconstructed:

| Purpose | URL / pattern | Notes |
|---|---|---|
| ROS game services | `http[s]://<env>.ros.rockstargames.com/<title path>/gameservices/<svc>.asmx/<Method>` | builder at `0x2d4dc0`; scheme picked by `use_https_enabled` |
| ROS cloud upload | `…ros.rockstargames.com/cloudservices/members/<plat>/<id>/…?ticket=…` | multipart, field `fileToUpload` (`0x2d8e00–0x2d9c00`) |
| Cloud CDN | `…cloud.rockstargames.com/Titles/gta5ifruit/…`, `…cloud.rockstargames.com/global/…`, `prod.cloud.rockstargames.com/crews/sc/…` | |
| App config | cloud `titles:v3_appconfig_and.xml`, local `/usercfg.json` | keys `use_https_enabled`, `long_polling_enabled` |
| Social Club web | `https://socialclub.rockstargames.com` (`/mobile/link/np`, `/mobile/link/xbl/auth`, `profile/signin`) | account linking in the browser, returns via `ifruitappaccountlink://` |
| Avatars | `%s://cdn.sc.rockstargames.com/images/avatars/%s/%s`, `media.rockstargames.com/…` | cosmetic |
| Feeds | `http://dev.bp.rockstargames.com:8080/api/feeds/` | dev only |
| Analytics | `https://ssl.google-analytics.com/collect` | can be ignored |
| Dev | `dev.sc.rockstargames.com`, `dev.cloud.rockstargames.com` | dev/staging, with hard-coded test credentials (irrelevant) |

Services/methods seen: `auth.asmx` (`CreateTicketSc3`, `CreateTicketSc`, `CreateAccountSc`,
`RequestResetPassword`), `socialclub.asmx` (`GetScAuthToken`, `GetLinkedAccountInfo`),
`Presence.asmx` (`WaitMessage`, `WaitMessageLongPoll`), `telemetry.asmx` (`SubmitCompressed`),
`clans.asmx` (`GetPrimaryClans`), `facebook.asmx` (`GetAppInfo`), `licenseplates.asmx`
(`Get`, `Change`, `CheckText`, `DeletePlate`, `ChangeNoInsert`).

Requests are `application/x-www-form-urlencoded`; responses are **XML** (`<Status>`, `<Error Code=…>`,
`<Result>`, `<?xml …?><PlayerAccount …>`).

### Request encoding

* User-Agent: `ros <base64>` where the payload is `e=1,t=<title>,p=<platform>,v=<ver>` XOR-ed with a
  random 4-byte key that is prefixed to the blob (`0x2dd700`). This is light obfuscation, not real
  crypto; a fake server can ignore it.
* No RC4/AES routine was found on the body path: the body is form-encoded and copied as is
  (`0x2dc1a0`). MD5/SHA-1 init constants are referenced at `0x2d7988`, `0x2de9b4`, `0x2dfea4`
  (probably hashing/signatures for a few calls). **To confirm with logcat** once logging is enabled.

## Social Club login

1. User enters e-mail + password → `auth.asmx/CreateTicketSc3` (fallback `CreateTicketSc`),
   with `platformName`.
2. Response fields: `Ticket`, `PosixTime`, `SecsUntilExpiration`, `Region`, `PlayerAccountId`,
   `RockstarId`, `Age`, `AvatarUrl`, `CountryCode`, `Email`, `Nickname`, `Privileges`.
   Errors: `AuthenticationFailed.Ticket`, `AuthenticationFailed.Password`,
   `DoesNotExist.Email`, … (`0x4c1300+`).
3. `socialclub.asmx/GetScAuthToken` (`ticket=`) → `scAuthToken` for web linking.
4. `GetLinkedAccountInfo` → `<PlayerAccount>` list (`AccountId`, `OnlineService`, `UserId`,
   `UserName`). The user then picks a platform (PS3/PS4/Xbox 360/Xbox One/PC). Without a linked
   platform the app shows "Your Social Club account is currently unlinked…".
5. The ticket is passed later as `?ticket=` on cloud calls. Login state is kept in
   `SharedPreferences("prefs")` (`andSecureData`).

Since the server is ours, the login can be emulated: accept any credentials and return a fixed
ticket and one linked PC account.

## Chop data (`dog` block)

All of these keys are in `.rodata` around `0x512c00–0x512ea0`:

```
happiness  cleanliness  hunger  trainingLevel  collar  collarsBitfield  usedApp  time_stamp
gold_collar_unlocked  food_time_stamp  drink_time_stamp  walkies_time_stamp  walking_level
walking_difficulty  currentTrainingAmount  credits  chopSafeHouse  chopKilled
```

* Cloud file name: `GTA5/dog/game<platform>.json` (`GTA5/dog/gamenps4.json` for PS4). This is the
  per-member cloud file the game's `APP_*` natives read (`APP_SET_APP("dog")`,
  `APP_SET_BLOCK("saveData")`).
* The app's own save: `/savedata.json`, wrapped as
  `{"version":1, "ownerID":"%s", "saveData":<json>}` with `saveTime`, `save_data_delay`, and
  "Force override – scheduling an upload in %f seconds".
* The `chopSafeHouse` value the game writes back is read through `ApartmentCloudGetter`.
* Upload: multipart POST (`fileToUpload`) to `cloudservices/members/…?ticket=`; download: GET of the
  same member path (via `ros` or the `cloud` CDN).
* `happinessDecrement`/`happinessTimer` are **not** in the app; the game uses its own defaults.

Exact JSON layout and the exact paths are inferences; capture them with logging enabled.

## Google Play licensing (CHECK_LICENSE)

LVL (`com.google.android.vending.licensing`) is **only** used by the APK Expansion downloader
(`ObbDownloaderService`) to get OBB download URLs. Nothing gates app start on a license. Nothing to
bypass; the downloader just has to never be needed (OBB already on the device).

## OBB (blocker)

`andFile.checkObbFiles()` requires **both**:

* `/sdcard/Android/obb/com.rockstargames.ifruit/main.145.com.rockstargames.ifruit.obb`, **131 418 876 bytes**
* `/sdcard/Android/obb/com.rockstargames.ifruit/patch.145.com.rockstargames.ifruit.obb`, **170 282 bytes**

Otherwise it starts the Play downloader, which will fail (app delisted, re-signed APK).
**Warning:** a `main`/`patch` file with the wrong version or size is **deleted** by the app. Keep a
copy elsewhere. The OBB holds the UI/art; the app cannot run without it.

### OBB we actually have (from 1.10.40.4)

Files in `binaries/` (not in Git):

| File | Size | SHA-256 |
|---|---|---|
| `iFruit_1.10.40.4.apk` | 22 762 194 | `50113cf5a13d600511dd3643ab025341a64dbd725f919105cfa7f72f68113875` |
| `main.98.com.rockstargames.ifruit.obb` | 131 418 876 | `2939d44c04d8d3f7a01fc519cc436cf903c7f896d8417527069d532fafd39996` |
| `patch.143.com.rockstargames.ifruit.obb` | 192 | `9de016887970f50f410d8ae6a72751a4e4fae14df2f122dc4f378fe8481a03c9` (placeholder: one `PlaceHolder.txt`) |

Findings:

* **`main.98` has exactly the size 1.11.44.3 expects for `main.145` (131 418 876 bytes).** The
  1.10.40.4 version table (`DEFINES.OBBS`) shows the main OBB was re-published several times with
  the same size; the 98 → 145 bump looks like a re-upload of the same archive. Renamed to
  `main.145.com.rockstargames.ifruit.obb` it passes the 1.11 size check.
* It is a plain (uncompressed-index) ZIP: 2 585 files, `assets/audio` (1 515), `assets/images`
  (1 019), `assets/json` (37), fonts and XML.
* `patch.143` is a 192-byte placeholder. 1.11.44.3 wants a real `patch.145` of 170 282 bytes whose
  content is unknown. Both versions' native libraries reference the same asset manifests
  (`packedAssetList`, `iFruitAssets`, `socialClubAssets`, `chopImages`, plus `images.json`/`audio.json`
  which are in neither OBB), and no asset name exists only in 1.11. So the patch most likely holds a
  few updated images/JSON; missing them should give cosmetic gaps at worst. Unconfirmed until it runs.
* **1.10.40.4 itself** matches this OBB perfectly but is **32-bit only** (`armeabi`, `armeabi-v7a`),
  targetSdk 21, signed 2015. Many current arm64 phones no longer run 32-bit apps at all, and
  Android 14+ refuses targetSdk < 23 unless installed with `adb install --bypass-low-target-sdk-block`.

### Options

| Option | What is needed | Risk |
|---|---|---|
| **A. 1.11.44.3 + `main.98` renamed to `main.145`** (recommended) | smali: make `andFile.checkObbFiles()` accept a missing patch (or the 192-byte placeholder renamed `patch.145`, by changing `170282` → `192`) | Whatever `patch.145` added is missing (likely cosmetic) |
| B. 1.10.40.4 with its own OBB | Phone must list `armeabi-v7a` in `ro.product.cpu.abilist`; `--bypass-low-target-sdk-block`; same network patch in its `andHttp` | Phone may not run 32-bit; older Social Club protocol version |

Check the phone first: `adb shell getprop ro.product.cpu.abilist` and `adb shell getconf PAGE_SIZE`.

## Android 17 compatibility notes

* targetSdk 28 should still install (the hard floor is lower), possibly with an "old app" warning.
* `StartupActivity` asks for `WRITE_EXTERNAL_STORAGE` and quits if denied. On recent Android the
  grant is unreliable; patching that check out is cheap (reading the app's own OBB dir needs no
  permission).
* `libifruit.so` LOAD segments are **4 KB-aligned**. On a 16 KB-page device it relies on the OS's
  page-size compat mode. Check with `adb shell getconf PAGE_SIZE`.
* Cleartext HTTP: the bundled Apache client uses raw sockets, but adding
  `android:usesCleartextTraffic="true"` on re-sign is free insurance.
* Setting `android:debuggable="true"` allows `adb shell run-as` (logs, writing `usercfg.json`).

## Recommendation

**Patch the Java `andHttp` class (smali), not the native library.**

1. In `andHttp.GET/AsyncGET/POST/HEAD` (and `PresenceConnection`), rewrite any
   `http(s)://*.rockstargames.com/…` URL to `http://<PC-IP>:8765/<original-host>/<path>` before the
   request is built. The target IP is read from a small text file or a SharedPreferences key so it
   does not need a rebuild. Keeping the original host in the path lets the server route ROS, cloud
   and CDN calls.
2. Make `andHttp.log`/`pLog` call `android.util.Log.i` to capture the real protocol on the first run.
3. Manifest: `usesCleartextTraffic`, `debuggable`; skip the storage-permission gate in
   `StartupActivity`.
4. In `shared/` add the ROS emulation: `CreateTicketSc3` (any password → fixed ticket),
   `GetScAuthToken`, `GetLinkedAccountInfo` (one PC account), `v3_appconfig_and.xml`, Presence
   (200 + idle), telemetry (200), cloud GET/POST for `GTA5/dog/game<plat>.json` mapped to
   `ChopState`; everything else returns an empty XML or 404.

Why: one small Java patch covers every host and removes TLS from the picture. Native string
patching is fragile (hosts are built from inline fragments across many functions), and a
DNS + own-CA setup needs a trusted system CA (root on Android 14+) plus a re-signed APK anyway.

### Risks

| Risk | Impact | Mitigation |
|---|---|---|
| OBB is from 1.10.40.4 (`main.98`, placeholder patch) | Possible missing `patch.145` assets | Option A below; real `patch.145` still welcome if found |
| Wrong OBB gets deleted by the app | Data loss | Keep a copy; verify sizes before pushing |
| Protocol details inferred from strings | Iteration on the server | Logging patch first, then implement routes from real traffic |
| Unconfirmed body hashing/signing (MD5/SHA-1 refs) | Server may need to accept/ignore extra fields | Observe in logs; we control the server, so no validation is needed |
| 16 KB page size | `.so` may not load | Check `PAGE_SIZE`; compat mode on Android 16+ |
| Storage permission dialog | App quits at start | Smali patch in `StartupActivity` |
| Old Facebook SDK / Apache client on Android 17 | Crashes on some paths | Bundled copies; avoid Facebook features |
| Legal | – | Personal use only; never redistribute the APK/OBB or decompiled output |
