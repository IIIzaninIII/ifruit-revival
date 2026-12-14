"""Patch libifruit.so for Android 17 (Scudo) compatibility.

Login-screen crash: Scudo "invalid chunk state" while addSubview runs
(removeFromSuperview / Release / destroy on a view whose heap chunk is already
freed). Old allocators ignored the second free; Scudo aborts.

Patch: make the intrusive Release at 0x2085a0 never report "hit zero"
(cset eq → mov wzr). Callers then skip the destructor. Views leak, which is
acceptable for this short-lived companion app and avoids the double-free.

Usage: python apk/patch_libifruit.py <path-to-libifruit.so>
"""
from __future__ import print_function
import struct
import sys

# Release (vtable+0x18): after subs x9, x8, #1 the original does
#   cset w8, eq     ; w8 = 1 if old refcount was 1
# Replace with:
#   mov w8, wzr     ; never request destroy
RELEASE_CSET = 0x2085A8
ORIG = 0x1A9F17E8  # cset w8, eq
NEW = 0x2A1F03E8   # mov w8, wzr


def patch(path):
    with open(path, "rb") as f:
        data = bytearray(f.read())
    got = struct.unpack_from("<I", data, RELEASE_CSET)[0]
    if got == NEW:
        print("already patched:", path)
        return True
    if got != ORIG:
        sys.exit("unexpected word at %#x: got %#x want %#x" % (RELEASE_CSET, got, ORIG))
    struct.pack_into("<I", data, RELEASE_CSET, NEW)
    with open(path, "wb") as f:
        f.write(data)
    print("patched Release at %#x (never destroy) in %s" % (RELEASE_CSET, path))
    return True


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("usage: patch_libifruit.py <libifruit.so>")
    patch(sys.argv[1])
