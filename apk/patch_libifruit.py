"""Patch libifruit.so for iFruit Revival.

1) Android 17 Scudo: Release (0x2085a8) never reports "hit zero", so callers
   skip destroy and avoid the login-screen double-free abort.

2) Kill switch: after reading appconfig key "kill_switch", the app compares
   to 1 and shows the Dec 2022 sunset dialog. Replace the conditional branch
   with an unconditional jump past that UI so login can proceed.

Usage: python apk/patch_libifruit.py <path-to-libifruit.so>
"""
from __future__ import print_function
import struct
import sys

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
    if changed:
        with open(path, "wb") as f:
            f.write(data)
    return True


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("usage: patch_libifruit.py <libifruit.so>")
    patch(sys.argv[1])
