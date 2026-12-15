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
]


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
    if changed:
        with open(path, "wb") as f:
            f.write(data)
    return True


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("usage: patch_libifruit.py <libifruit.so>")
    patch(sys.argv[1])
