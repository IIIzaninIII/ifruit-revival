// NativePatches.cs — patches for lib/arm64-v8a/libifruit.so of iFruit 1.11.44.3.
//
// 1) Android 17 Scudo: the login screen's password field (hal::PasswordInput) is released once too
//    often, and Scudo aborts on the second free. Its vtable's Release slot now points to a copy of
//    Release that never reports "hit zero", so that one object is never destroyed. Every other object
//    is still destroyed: never destroying anything (an earlier fix) left the old garden's Chop, bowls
//    and poop alive after a minigame, fighting the new ones.
// 2) Kill switch: after reading appconfig key "kill_switch", the app compares to 1 and shows the
//    Dec 2022 sunset dialog. The conditional branch becomes an unconditional jump past that UI.
// 3) Cloud file key: the app decrypts its cloud config (v3_appconfig_*.xml, AES-256-ECB) with a key
//    stored in the library. It is replaced with our own key (RosEmulator.CloudKey), so the server can
//    write its own config. The original key is only checked by its SHA-1; it is not in this repository.
// 4) Portuguese plate counter: the Portuguese text table has no "PlateCounterAndMaximumKey", so the
//    Plates tab showed the key name as its title. The Portuguese entry for "FacebookUploadFailedKey"
//    (Facebook sharing no longer works) becomes that key, and its text slot gets "%d/%d placas".
// 5) Missing images: signed in as a PC player, the app asks for "*_PC" images and for
//    ADDPLATE_BUTTON, BIN_BUTTON and NODELETE_BUTTON, none of which the OBB has. PC takes the default
//    ("*_DEF") images, and the plate buttons use the grey plus, the cross and the lock.
// 6) Chop's yard: 1.11 always builds the Vinewood Hills scene ("Apartment", SafeHouse type 1); the
//    Forum Drive one ("Garden", type 0) is still in the library but never built. 1.10 picked it from
//    the game's chopSafeHouse. The scene builder's constructor call goes to a few instructions in the
//    unused bytes after the code segment (which grows to cover them) that build the Garden at 0.
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace IFruitRevival.Launcher
{
    public static class NativePatches
    {
        public const string LibPath = "lib/arm64-v8a/libifruit.so";

        // (file offset, original word, new word, name). File offsets equal addresses in this library.
        static readonly (int Off, uint Orig, uint New, string Name)[] Words =
        {
            // kill_switch: b.ne 0x2b9c80 → b 0x2b9c80 (always skip sunset UI)
            (0x2B9A48, 0x540011C1, 0x1400008E, "skip kill_switch UI"),
            // Portuguese table entry key: adrp x1, 0x4be000 / add x1, #0xc2b ("FacebookUploadFailedKey")
            // → adrp x1, 0x4bf000 / add x1, #0x64b ("PlateCounterAndMaximumKey")
            (0x159E44, 0xB0001B21, 0xD0001B21, "pt plate counter key (page)"),
            (0x159E48, 0x9130AC21, 0x91192C21, "pt plate counter key (offset)"),
            // Image for platform 3 (PC): b.ne default → b default, in both image pickers.
            (0x245058, 0x54000101, 0x14000008, "PC images use defaults"),
            (0x24BF54, 0x54000181, 0x1400000C, "PC header uses default"),
            // ADDPLATE_BUTTON / BIN_BUTTON lookups → the freed "*_PC" name slots, renamed below.
            (0x283B84, 0x910D2021, 0x9119EC21, "add plate button image"),
            (0x283BD4, 0x910D6021, 0x91199421, "delete plate button image"),
            // Scene builder (0x3df5a0): bl Apartment::Apartment (0x3e5aec) → bl YardCode.
            (0x3DF600, 0x9400193B, 0x94063984, "Chop's yard from chopSafeHouse"),
        };

        // Called with x20 = the new 0x40-byte scene object; ends in a tail call to the chosen constructor.
        const int YardCodeOffset = 0x56DC10;
        static readonly uint[] YardCode =
        {
            0xA9BD7BFD, // stp x29, x30, [sp, #-0x30]!
            0x910003FD, // mov x29, sp
            0x97F4AD0A, // bl 0x299040 (app save data)
            0xF90017E0, // str x0, [sp, #0x28]
            0xB0FFFD21, // adrp x1, 0x512000
            0x9131C021, // add x1, x1, #0xc70 ("chopSafeHouse")
            0x910043E0, // add x0, sp, #0x10
            0x97F15E65, // bl 0x1c55c0 (std::string from the key)
            0xF94017E0, // ldr x0, [sp, #0x28]
            0x910043E1, // add x1, sp, #0x10
            0x97F4B1D2, // bl 0x29a380 (get int)
            0xB9002BE0, // str w0, [sp, #0x28]
            0x394043E8, // ldrb w8, [sp, #0x10]
            0x36000068, // tbz w8, #0, +12 (short string)
            0xF94013E0, // ldr x0, [sp, #0x20]
            0x97EC0C75, // bl 0x70e20 (free)
            0xB9402BE8, // ldr w8, [sp, #0x28]
            0xAA1403E0, // mov x0, x20
            0xA8C37BFD, // ldp x29, x30, [sp], #0x30
            0x34000048, // cbz w8, +8
            0x17F9DFA3, // b 0x3e5aec (Apartment: Vinewood Hills)
            0x17F9DE94, // b 0x3e56b4 (Garden: Forum Drive)
        };
        // Right after it: Release without destroy (0x2085a0 with "hit zero" always false).
        static readonly int KeepReleaseOffset = YardCodeOffset + 4 * YardCode.Length;
        static readonly uint[] KeepRelease =
        {
            0xF9400408, // ldr x8, [x0, #8]
            0xD1000508, // sub x8, x8, #1
            0xF9000408, // str x8, [x0, #8]
            0x2A1F03E0, // mov w0, wzr
            0xD65F03C0, // ret
        };
        // R_AARCH64_RELATIVE for hal::PasswordInput's vtable (0x570bc8) slot 3 (Release, 0x2085a0).
        const int PasswordReleaseRela = 0x32AF0;
        const long PasswordReleaseSlot = 0x570BC8 + 0x18;
        const long Release = 0x2085A0;
        const int CodeSegmentPhdr = 1;       // PT_LOAD r-x, file and memory size 0x56dc04 in 1.11
        const long CodeSegmentSize = 0x56DC04;
        const long CodeSegmentNext = 0x56DF28; // file offset of the next segment

        // Image names: (offset, original name, new name). Each slot keeps its size; the new name must fit.
        static readonly (int Off, string Orig, string New)[] Names =
        {
            (0x4BF303, "NODELETE_BUTTON", "PLATES_LOCK"),
            (0x4BF665, "ALWAYS_USED_HEADER_PC", "ALWAYS_USED_NO_ICON"),
            (0x4BF67B, "ALWAYS_USED_STAT_BAR_FILL_PC", "PLATES_ADD_COLOUR_ICON"),
        };

        const int CloudKeyOffset = 0x58704C;
        const string RockstarKeySha1 = "0d4b530aff4b7447dec207f3e033ac92a5054d76";
        // The Portuguese text slot the plate counter entry points to (28 bytes, only used there).
        const int PtCounterOffset = 0x4F8E3D, PtCounterSize = 28;
        const string PtCounterSha1 = "8b98a6910d5f8f74de06699ff19f4b9e030e4722";
        const string PtCounterText = "%d/%d placas";

        // Base64 "platform key": [version 11][32 RC4 key][16 XOR key][16 hash key]. The app encrypts
        // game-service request bodies with it (RosEmulator.DecryptBody).
        const int PlatformKeyOffset = 0x4BF7D1;

        /// <summary>Applies every patch in place. Throws when the library is not the expected one.</summary>
        public static void Apply(byte[] data, Action<string> log)
        {
            foreach (var w in Words)
            {
                uint got = BitConverter.ToUInt32(data, w.Off);
                if (got == w.New) { log("already patched " + w.Name); continue; }
                if (got != w.Orig) throw new InvalidOperationException($"unexpected word at 0x{w.Off:x} ({w.Name}): different app version?");
                Put32(data, w.Off, w.New);
                log("patched " + w.Name);
            }

            byte[] cloudKey = RosEmulator.CloudKey;
            byte[] key = data.Skip(CloudKeyOffset).Take(32).ToArray();
            if (key.SequenceEqual(cloudKey)) log("already patched cloud key");
            else if (Sha1(key) != RockstarKeySha1) throw new InvalidOperationException("unexpected cloud key: different app version?");
            else { Array.Copy(cloudKey, 0, data, CloudKeyOffset, 32); log("patched cloud key"); }

            byte[] slot = data.Skip(PtCounterOffset).Take(PtCounterSize).ToArray();
            byte[] newSlot = Padded(PtCounterText, PtCounterSize);
            if (slot.SequenceEqual(newSlot)) log("already patched pt plate counter text");
            else if (Sha1(slot) != PtCounterSha1) throw new InvalidOperationException("unexpected pt plate counter text: different app version?");
            else { Array.Copy(newSlot, 0, data, PtCounterOffset, PtCounterSize); log("patched pt plate counter text"); }

            foreach (var n in Names)
            {
                int size = n.Orig.Length + 1;
                byte[] cur = data.Skip(n.Off).Take(size).ToArray();
                byte[] want = Padded(n.New, size);
                if (cur.SequenceEqual(want)) { log("already patched image name " + n.New); continue; }
                if (!cur.SequenceEqual(Padded(n.Orig, size))) throw new InvalidOperationException($"unexpected name at 0x{n.Off:x}: different app version?");
                Array.Copy(want, 0, data, n.Off, size);
                log("patched image name " + n.Orig + " -> " + n.New);
            }

            uint[] words = YardCode.Concat(KeepRelease).ToArray();
            int end = YardCodeOffset + 4 * words.Length;
            long ph = BitConverter.ToInt64(data, 0x20) + CodeSegmentPhdr * BitConverter.ToUInt16(data, 0x36);
            uint segType = BitConverter.ToUInt32(data, (int)ph), segFlags = BitConverter.ToUInt32(data, (int)ph + 4);
            long segOff = BitConverter.ToInt64(data, (int)ph + 8), segVa = BitConverter.ToInt64(data, (int)ph + 16);
            long segFile = BitConverter.ToInt64(data, (int)ph + 0x20), segMem = BitConverter.ToInt64(data, (int)ph + 0x28);
            if (segType != 1 || segFlags != 5 || segOff != 0 || segVa != 0)
                throw new InvalidOperationException("unexpected program header: different app version?");
            bool codeThere = true;
            for (int i = 0; i < words.Length; i++) codeThere &= BitConverter.ToUInt32(data, YardCodeOffset + 4 * i) == words[i];
            if (codeThere && segFile == end) log("already patched Chop's yard code");
            else if (segFile != CodeSegmentSize || segMem != CodeSegmentSize || end > CodeSegmentNext ||
                     data.Skip((int)CodeSegmentSize).Take(end - (int)CodeSegmentSize).Any(b => b != 0))
                throw new InvalidOperationException("unexpected code segment end: different app version?");
            else
            {
                for (int i = 0; i < words.Length; i++) Put32(data, YardCodeOffset + 4 * i, words[i]);
                Put64(data, (int)ph + 0x20, end);
                Put64(data, (int)ph + 0x28, end);
                log("patched Chop's yard code");
            }

            long rOff = BitConverter.ToInt64(data, PasswordReleaseRela), rInfo = BitConverter.ToInt64(data, PasswordReleaseRela + 8);
            long rAdd = BitConverter.ToInt64(data, PasswordReleaseRela + 16);
            if (rOff != PasswordReleaseSlot || rInfo != 0x403 || (rAdd != Release && rAdd != KeepReleaseOffset))
                throw new InvalidOperationException("unexpected relocation: different app version?");
            if (rAdd == KeepReleaseOffset) log("already patched PasswordInput Release");
            else { Put64(data, PasswordReleaseRela + 16, KeepReleaseOffset); log("patched PasswordInput Release"); }
        }

        /// <summary>The app's request-body key (base64 text), read from the original library.</summary>
        public static string PlatformKey(byte[] data)
        {
            int end = Array.IndexOf(data, (byte)0, PlatformKeyOffset);
            string text = Encoding.ASCII.GetString(data, PlatformKeyOffset, end - PlatformKeyOffset);
            byte[] key = Convert.FromBase64String(text);
            if (key.Length != 65 || key[0] != 11) throw new InvalidOperationException("platform key not found");
            return text;
        }

        static byte[] Padded(string s, int size)
        {
            var b = new byte[size];
            Encoding.ASCII.GetBytes(s, 0, s.Length, b, 0);
            return b;
        }

        static void Put32(byte[] d, int off, uint v) => Array.Copy(BitConverter.GetBytes(v), 0, d, off, 4);
        static void Put64(byte[] d, int off, long v) => Array.Copy(BitConverter.GetBytes(v), 0, d, off, 8);

        static string Sha1(byte[] b)
        {
            using (var h = SHA1.Create()) return string.Concat(h.ComputeHash(b).Select(x => x.ToString("x2")));
        }
    }
}
