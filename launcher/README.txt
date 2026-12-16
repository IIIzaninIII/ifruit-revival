iFruit Revival
==============

Brings back Rockstar's iFruit companion app for GTA V (PC, story mode only). Unofficial fan project,
not affiliated with or endorsed by Rockstar Games. https://github.com/IIIzaninIII/ifruit-revival

Unzip this folder anywhere you can write to (not Program Files) and run iFruitRevival.exe.
The server and the link to the game start as soon as it opens: keep the window open while you play.
Allow it through the Windows firewall on private networks when Windows asks.

You need your own copies of:
  - iFruit 1.11.44.3 APK (Google Play, Dec 2019)
    SHA-256 14a114acb81b11c33c737ac13f6e327223a39d4ac394120cdce78c06bae345a0
  - main.98.com.rockstargames.ifruit.obb from iFruit 1.10.40.4 (131 418 876 bytes)
  - patch.143.com.rockstargames.ifruit.obb from iFruit 1.10.40.4 (192 bytes)

1. Build the app: pick the three files and press "Build APK". The first time, the launcher offers to
   download Java, Apktool and uber-apk-signer into its tools folder.
2. Install on the phone: turn on USB debugging (or wireless debugging), pick the phone and press
   "Install on phone". The first time, it offers to download adb.
3. Open iFruit on the phone and sign in to "Social Club" with any e-mail and any password. On the
   "online policies" screen open both texts, tap the agree button, and pick "Social Club (PC)".
4. Start GTA V (BattlEye off) and load a story mode save. After a minute or two the window shows
   "GTA V: connected". Save the game after using the app so the changes stay.

Files the launcher keeps next to iFruitRevival.exe:
  IFruitRevival.state, IFruitRevival.original, cloud\, licenseplates.txt ...  Chop's save and the app's data
  ifruit-revival.keystore   the key the app is signed with: keep it, or later builds cannot be
                            installed over the first one (the phone would have to uninstall it)
  output\                   the built APK and OBB files
  tools\                    the downloaded tools

The web viewer (link at the top of the window) shows Chop's values and what the PC reads from the
game. Anyone on your home network can open it: only run this on a network you trust.

License: MIT (LICENSE.txt), for this project's own code only. GTA V, the iFruit app and its files
belong to Rockstar Games / Take-Two Interactive.
