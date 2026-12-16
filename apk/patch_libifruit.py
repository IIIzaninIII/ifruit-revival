"""Patch libifruit.so for iFruit Revival.

1) Android 17 Scudo: the login screen's password field (hal::PasswordInput) is released once too
   often, and Scudo aborts on the second free. Its vtable's Release slot now points to a copy of
   Release that never reports "hit zero", so that one object is never destroyed. Every other object
   is still destroyed: never destroying anything (the earlier fix) left the old garden's Chop, bowls
   and poop alive after a minigame, fighting the new ones.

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

6) Chop's yard: 1.11 always builds the Vinewood Hills scene ("Apartment", SafeHouse type 1); the
   Forum Drive one ("Garden", type 0) is still in the library but never built. 1.10 picked it from
   the game's chopSafeHouse. The scene builder's constructor call now goes to a few instructions in
   the unused bytes after the code segment (which grows to cover them) that read chopSafeHouse and
   build the Garden when it is 0.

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
    # Scene builder (0x3df5a0): bl Apartment::Apartment (0x3e5aec) → bl YARD_CODE.
    (0x3DF600, 0x9400193B, 0x94063984, "Chop's yard from chopSafeHouse"),
]

# Called with x20 = the new 0x40-byte scene object; ends in a tail call to the chosen constructor.
YARD_CODE_OFFSET = 0x56DC10
YARD_CODE = [
    0xA9BD7BFD,  # stp x29, x30, [sp, #-0x30]!
    0x910003FD,  # mov x29, sp
    0x97F4AD0A,  # bl 0x299040 (app save data)
    0xF90017E0,  # str x0, [sp, #0x28]
    0xB0FFFD21,  # adrp x1, 0x512000
    0x9131C021,  # add x1, x1, #0xc70 ("chopSafeHouse")
    0x910043E0,  # add x0, sp, #0x10
    0x97F15E65,  # bl 0x1c55c0 (std::string from the key)
    0xF94017E0,  # ldr x0, [sp, #0x28]
    0x910043E1,  # add x1, sp, #0x10
    0x97F4B1D2,  # bl 0x29a380 (get int)
    0xB9002BE0,  # str w0, [sp, #0x28]
    0x394043E8,  # ldrb w8, [sp, #0x10]
    0x36000068,  # tbz w8, #0, +12 (short string)
    0xF94013E0,  # ldr x0, [sp, #0x20]
    0x97EC0C75,  # bl 0x70e20 (free)
    0xB9402BE8,  # ldr w8, [sp, #0x28]
    0xAA1403E0,  # mov x0, x20
    0xA8C37BFD,  # ldp x29, x30, [sp], #0x30
    0x34000048,  # cbz w8, +8
    0x17F9DFA3,  # b 0x3e5aec (Apartment: Vinewood Hills)
    0x17F9DE94,  # b 0x3e56b4 (Garden: Forum Drive)
]
# Right after it: Release without destroy (0x2085a0 with "hit zero" always false).
KEEP_RELEASE_OFFSET = YARD_CODE_OFFSET + 4 * len(YARD_CODE)
KEEP_RELEASE = [
    0xF9400408,  # ldr x8, [x0, #8]
    0xD1000508,  # sub x8, x8, #1
    0xF9000408,  # str x8, [x0, #8]
    0x2A1F03E0,  # mov w0, wzr
    0xD65F03C0,  # ret
]
# R_AARCH64_RELATIVE for hal::PasswordInput's vtable (0x570bc8) slot 3 (Release, 0x2085a0).
PASSWORD_RELEASE_RELA = 0x32AF0
PASSWORD_RELEASE_SLOT = 0x570BC8 + 0x18
RELEASE = 0x2085A0
CODE_SEGMENT_PHDR = 1           # PT_LOAD r-x, file and memory size 0x56dc04 in 1.11
CODE_SEGMENT_SIZE = 0x56DC04
CODE_SEGMENT_NEXT = 0x56DF28    # file offset of the next segment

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
    code = b"".join(struct.pack("<I", w) for w in YARD_CODE + KEEP_RELEASE)
    end = YARD_CODE_OFFSET + len(code)
    ph = struct.unpack_from("<Q", data, 0x20)[0] + CODE_SEGMENT_PHDR * struct.unpack_from("<H", data, 0x36)[0]
    seg_type, seg_flags, seg_off, seg_va = struct.unpack_from("<IIQQ", data, ph)
    seg_filesz, seg_memsz = struct.unpack_from("<QQ", data, ph + 0x20)
    if seg_type != 1 or seg_flags != 5 or seg_off != 0 or seg_va != 0:
        sys.exit("unexpected program header %d (different app version?)" % CODE_SEGMENT_PHDR)
    if bytes(data[YARD_CODE_OFFSET:end]) == code and seg_filesz == end:
        print("already patched Chop's yard code at %#x" % YARD_CODE_OFFSET)
    elif seg_filesz != CODE_SEGMENT_SIZE or seg_memsz != CODE_SEGMENT_SIZE or end > CODE_SEGMENT_NEXT or \
            any(data[CODE_SEGMENT_SIZE:end]):
        sys.exit("unexpected code segment end (different app version?)")
    else:
        data[YARD_CODE_OFFSET:end] = code
        struct.pack_into("<QQ", data, ph + 0x20, end, end)
        print("patched Chop's yard code at %#x" % YARD_CODE_OFFSET)
        changed += 1
    r_off, r_info, r_add = struct.unpack_from("<QQq", data, PASSWORD_RELEASE_RELA)
    if r_off != PASSWORD_RELEASE_SLOT or r_info != 0x403 or r_add not in (RELEASE, KEEP_RELEASE_OFFSET):
        sys.exit("unexpected relocation at %#x (different app version?)" % PASSWORD_RELEASE_RELA)
    if r_add == KEEP_RELEASE_OFFSET:
        print("already patched PasswordInput Release")
    else:
        struct.pack_into("<q", data, PASSWORD_RELEASE_RELA + 16, KEEP_RELEASE_OFFSET)
        print("patched PasswordInput Release -> %#x" % KEEP_RELEASE_OFFSET)
        changed += 1
    if changed:
        with open(path, "wb") as f:
            f.write(data)
    return True


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("usage: patch_libifruit.py <libifruit.so>")
    patch(sys.argv[1])
