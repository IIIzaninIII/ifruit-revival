"""Patch libifruit.so for iFruit Revival.

1) Android 17 Scudo: Release (0x2085a8) never reports "hit zero", so callers
   skip destroy and avoid the login-screen double-free abort.

2) Kill switch: after reading appconfig key "kill_switch", the app compares
   to 1 and shows the Dec 2022 sunset dialog. Replace the conditional branch
   with an unconditional jump past that UI so login can proceed.

3) Cloud file key: the app decrypts its cloud config (v3_appconfig_*.xml, AES-256-ECB over the
   whole 16-byte blocks) with a key stored in the library. It is replaced with our own key, so the
   server can write its own config and the app keeps working if Rockstar's CDN goes away. The
   original key is only checked by its SHA-1; it is not in this repository.

4) Portuguese plate counter: the Portuguese text table has no "PlateCounterAndMaximumKey", so the
   Plates tab showed the key name as its title. The Portuguese entry for "FacebookUploadFailedKey"
   (Facebook sharing no longer works) is turned into that key, and its text slot gets our own
   "%d/%d placas". The original text is only checked by its SHA-1.

5) Missing images: signed in as a PC player, the app asks for "*_PC" versions of the tab icons,
   header, stat bars and order button, and for ADDPLATE_BUTTON, BIN_BUTTON and NODELETE_BUTTON on
   the Plates tab. The OBB we have holds none of them, so those spots were empty or wrong. PC now
   takes the default ("*_DEF") images, like a player with no console, and the plate buttons use
   images the OBB has: the grey plus, the cross and the lock.

Usage: python apk/patch_libifruit.py <path-to-libifruit.so>
"""
from __future__ import print_function
import hashlib
import struct
import sys

# Same value as RosEmulator.CloudKey: SHA-256 of this text.
CLOUD_KEY_TEXT = b"iFruit Revival cloud key v1"
CLOUD_KEY = hashlib.sha256(CLOUD_KEY_TEXT).digest()
CLOUD_KEY_OFFSET = 0x58704C
ROCKSTAR_KEY_SHA1 = "0d4b530aff4b7447dec207f3e033ac92a5054d76"

PATCHES = [
    # Release: cset w8, eq → mov w8, wzr
    (0x2085A8, 0x1A9F17E8, 0x2A1F03E8, "Release never-destroy"),
    # kill_switch: b.ne 0x2b9c80 → b 0x2b9c80 (always skip sunset UI)
    # at 0x2b9a48, imm = (0x2b9c80 - 0x2b9a48) / 4 = 0x8e
    (0x2B9A48, 0x540011C1, 0x1400008E, "skip kill_switch UI"),
    # Portuguese table entry key: adrp x1, 0x4be000 / add x1, #0xc2b ("FacebookUploadFailedKey")
    # → adrp x1, 0x4bf000 / add x1, #0x64b ("PlateCounterAndMaximumKey")
    (0x159E44, 0xB0001B21, 0xD0001B21, "pt plate counter key (page)"),
    (0x159E48, 0x9130AC21, 0x91192C21, "pt plate counter key (offset)"),
    # Image for platform 3 (PC): b.ne default → b default, in both image pickers, so PC is not
    # sent to the "*_PC" names (0x28e6a8 and 0x28e5dc) the OBB does not have.
    (0x245058, 0x54000101, 0x14000008, "PC images use defaults"),
    (0x24BF54, 0x54000181, 0x1400000C, "PC header uses default"),
    # ADDPLATE_BUTTON / BIN_BUTTON lookups → the freed "*_PC" name slots, renamed below.
    (0x283B84, 0x910D2021, 0x9119EC21, "add plate button image"),
    (0x283BD4, 0x910D6021, 0x91199421, "delete plate button image"),
]

# Image names: (offset, original name, new name). Each slot keeps its size; the new name must fit.
# The two "*_PC" slots are unused once PC takes the default images.
NAMES = [
    (0x4BF303, b"NODELETE_BUTTON", b"PLATES_LOCK"),
    (0x4BF665, b"ALWAYS_USED_HEADER_PC", b"ALWAYS_USED_NO_ICON"),
    (0x4BF67B, b"ALWAYS_USED_STAT_BAR_FILL_PC", b"PLATES_ADD_COLOUR_ICON"),
]

# The text slot that entry points to (28 bytes, only used there).
PT_COUNTER_OFFSET = 0x4F8E3D
PT_COUNTER_SIZE = 28
PT_COUNTER_SHA1 = "8b98a6910d5f8f74de06699ff19f4b9e030e4722"
PT_COUNTER_TEXT = b"%d/%d placas"


def patch(path):
    with open(path, "rb") as f:
        data = bytearray(f.read())
    changed = 0
    for off, orig, new, name in PATCHES:
        got = struct.unpack_from("<I", data, off)[0]
        if got == new:
            print("already patched %s at %#x" % (name, off))
            continue
        if got != orig:
            sys.exit("unexpected word at %#x (%s): got %#x want %#x" % (off, name, got, orig))
        struct.pack_into("<I", data, off, new)
        print("patched %s at %#x" % (name, off))
        changed += 1
    key = bytes(data[CLOUD_KEY_OFFSET:CLOUD_KEY_OFFSET + 32])
    if key == CLOUD_KEY:
        print("already patched cloud key at %#x" % CLOUD_KEY_OFFSET)
    elif hashlib.sha1(key).hexdigest() != ROCKSTAR_KEY_SHA1:
        sys.exit("unexpected cloud key at %#x (different app version?)" % CLOUD_KEY_OFFSET)
    else:
        data[CLOUD_KEY_OFFSET:CLOUD_KEY_OFFSET + 32] = CLOUD_KEY
        print("patched cloud key at %#x" % CLOUD_KEY_OFFSET)
        changed += 1
    slot = bytes(data[PT_COUNTER_OFFSET:PT_COUNTER_OFFSET + PT_COUNTER_SIZE])
    new_slot = PT_COUNTER_TEXT.ljust(PT_COUNTER_SIZE, b"\0")
    if slot == new_slot:
        print("already patched pt plate counter text at %#x" % PT_COUNTER_OFFSET)
    elif hashlib.sha1(slot).hexdigest() != PT_COUNTER_SHA1:
        sys.exit("unexpected text at %#x (different app version?)" % PT_COUNTER_OFFSET)
    else:
        data[PT_COUNTER_OFFSET:PT_COUNTER_OFFSET + PT_COUNTER_SIZE] = new_slot
        print("patched pt plate counter text at %#x" % PT_COUNTER_OFFSET)
        changed += 1
    for off, orig, new in NAMES:
        size = len(orig) + 1
        slot = bytes(data[off:off + size])
        new_slot = new.ljust(size, b"\0")
        if slot == new_slot:
            print("already patched image name %s at %#x" % (new.decode(), off))
        elif slot != orig + b"\0":
            sys.exit("unexpected name at %#x (different app version?)" % off)
        else:
            data[off:off + size] = new_slot
            print("patched image name %s -> %s at %#x" % (orig.decode(), new.decode(), off))
            changed += 1
    if changed:
        with open(path, "wb") as f:
            f.write(data)
    return True


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("usage: patch_libifruit.py <libifruit.so>")
    patch(sys.argv[1])
