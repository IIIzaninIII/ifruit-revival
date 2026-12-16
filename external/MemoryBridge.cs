// MemoryBridge.cs — accesses Chop's app struct directly in GTA V's memory (no ScriptHookV).
//
// Each script global is 8 bytes. The app struct (SaveGlobal.f_AppBlock) has a fixed
// signature, identical in Legacy and Enhanced (main.c): slots +0, +130, +273 and +277 hold 3
// (array sizes). From its base:
//   +254 happiness (float)    +255 cleanliness (float)  +256 hunger (float)
//   +257 tricks (int)         +258 collar (int)         +259 data valid (int)
//   +263 used app (int)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IFruitRevival
{
    public sealed class MemoryBridge : IDisposable
    {
        const int PROCESS_VM_READ = 0x10, PROCESS_VM_WRITE = 0x20, PROCESS_VM_OPERATION = 0x08, PROCESS_QUERY_INFORMATION = 0x400;
        const uint MEM_COMMIT = 0x1000, MEM_PRIVATE = 0x20000;
        const uint PAGE_READWRITE = 0x04;

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public ushort PartitionId;
            public IntPtr RegionSize; public uint State, Protect, Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MEMORY_BASIC_INFORMATION mbi, IntPtr len);
        [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll")] static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);

        static readonly string[] ProcessNames = { "GTA5_Enhanced", "GTA5" };

        IntPtr _h = IntPtr.Zero;
        public Process Game { get; private set; }
        public long StructAddr { get; private set; }   // address of slot +0
        public string LastError { get; private set; }

        public bool Attached => _h != IntPtr.Zero && Game != null && !Game.HasExited;

        public bool Attach()
        {
            if (Attached) return true;
            Detach();
            bool stuck = false;
            foreach (var n in ProcessNames)
            {
                foreach (var p in Process.GetProcessesByName(n))
                {
                    // A game that hangs while closing stays listed (1 thread, no window) with its memory
                    // still mapped; scanning it finds stale data and loops forever. Skip it.
                    bool exited;
                    try { exited = p.HasExited; } catch { exited = false; }
                    if (exited) { stuck = true; continue; }
                    Game = p;
                _h = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION, false, Game.Id);
                if (_h == IntPtr.Zero)
                {
                    LastError = "No permission to open the process (error " + Marshal.GetLastWin32Error() +
                                "). Is BattlEye on? Or run this program as administrator.";
                    Game = null; return false;
                }
                return true;
                }
            }
            LastError = stuck ? "GTA V is closing but its process is stuck; end GTA5 in Task Manager, then start the game again."
                              : "GTA V is not running.";
            return false;
        }

        public void Detach()
        {
            if (_h != IntPtr.Zero) CloseHandle(_h);
            _h = IntPtr.Zero; Game = null; StructAddr = 0;
        }

        public void Dispose() => Detach();

        // ---------------- leitura/escrita ----------------
        long ReadI64(long a) { var b = new byte[8]; return ReadProcessMemory(_h, (IntPtr)a, b, (IntPtr)8, out _) ? BitConverter.ToInt64(b, 0) : long.MinValue; }
        int ReadI32(long a) { var b = new byte[4]; return ReadProcessMemory(_h, (IntPtr)a, b, (IntPtr)4, out _) ? BitConverter.ToInt32(b, 0) : int.MinValue; }
        float ReadF(long a) { var b = new byte[4]; return ReadProcessMemory(_h, (IntPtr)a, b, (IntPtr)4, out _) ? BitConverter.ToSingle(b, 0) : float.NaN; }
        bool WriteI32(long a, int v) => WriteProcessMemory(_h, (IntPtr)a, BitConverter.GetBytes(v), (IntPtr)4, out _);
        bool WriteF(long a, float v) => WriteProcessMemory(_h, (IntPtr)a, BitConverter.GetBytes(v), (IntPtr)4, out _);

        long Slot(int i) => StructAddr + i * 8L;

        static bool SigOk(Func<int, long> q) => q(0) == 3 && q(130) == 3 && q(273) == 3 && q(277) == 3;

        static bool ValuesOk(float h, int tr, int col, int valid, int used) =>
            StatOk(h) && tr >= 0 && tr <= Tricks.Max &&
            col >= 0 && col < 64 && (valid == 0 || valid == 1) && (used == 0 || used == 1);

        // 0..100 and either exactly 0 or a normal float: heap data often reads as denormals (pointer halves).
        static bool StatOk(float v) => !float.IsNaN(v) && v >= 0f && v <= 100f && (v == 0f || v >= 1.17549435e-38f);

        // Only the low 4 bytes of a slot hold an int or float; on Enhanced the high 4 bytes can hold leftovers,
        // so they are not checked. Cleanliness and hunger must be plain floats too; the game does not clamp
        // them (a real save had hunger -6), so only a loose range is required.
        static bool LooseStatOk(float v) => !float.IsNaN(v) && v >= -1000f && v <= 1000f && (v == 0f || Math.Abs(v) >= 1.17549435e-38f);
        static bool ChopSlotsOk(Func<int, long> q) =>
            LooseStatOk(BitConverter.ToSingle(BitConverter.GetBytes(q(255)), 0)) &&
            LooseStatOk(BitConverter.ToSingle(BitConverter.GetBytes(q(256)), 0));

        public bool StillValid()
        {
            if (!Attached || StructAddr == 0) return false;
            return SigOk(i => ReadI64(Slot(i))) && ChopSlotsOk(i => ReadI64(Slot(i))) &&
                   ValuesOk(ReadF(Slot(254)), ReadI32(Slot(257)), ReadI32(Slot(258)), ReadI32(Slot(259)), ReadI32(Slot(263)));
        }

        /// <summary>Scans the game's private RW memory for the signature. Returns how many candidates were found.</summary>
        public int Scan(Action<string> log)
        {
            StructAddr = 0;
            _sigOnly.Clear();
            var hits = new List<(long addr, long regionSize)>();
            long addr = 0x10000, max = 0x7FFFFFFEFFFF;
            var sw = Stopwatch.StartNew();
            long scanned = 0;
            while (addr < max)
            {
                if (VirtualQueryEx(_h, (IntPtr)addr, out var mbi, (IntPtr)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == IntPtr.Zero) break;
                long baseA = mbi.BaseAddress.ToInt64(), size = mbi.RegionSize.ToInt64();
                if (size <= 0) break;
                if (mbi.State == MEM_COMMIT && mbi.Type == MEM_PRIVATE && (mbi.Protect & 0xFF) == PAGE_READWRITE && size >= 278 * 8)
                {
                    ScanRegion(baseA, size, hits);
                    scanned += size;
                }
                addr = baseA + size;
            }
            log?.Invoke($"Scan: {scanned / (1024 * 1024)} MB in {sw.ElapsedMilliseconds} ms, {hits.Count} candidate(s).");

            // A real struct is 292 slots long: two hits closer than that are a repeating pattern in some
            // other data (seen on Enhanced: runs of hits 0x20 or 0xA0 bytes apart), never the app data.
            hits.Sort((x, y) => x.addr.CompareTo(y.addr));
            var alone = new List<(long addr, long regionSize)>();
            for (int i = 0; i < hits.Count; i++)
            {
                bool nearPrev = i > 0 && hits[i].addr - hits[i - 1].addr < 292 * 8;
                bool nearNext = i + 1 < hits.Count && hits[i + 1].addr - hits[i].addr < 292 * 8;
                if (!nearPrev && !nearNext) alone.Add(hits[i]);
            }
            // The game keeps identical copies of the save globals inside its big heap (seen on Enhanced: two
            // copies in a 640 MB allocation, which the game never updates). The live script globals sit in a
            // dedicated allocation, one block of 0x40000 slots per allocation, so the struct's offset in its
            // allocation is (global index & 0x3FFFF) * 8 and the allocation is at most a few MB.
            // On Enhanced 1.0.1158.16 that offset was 0x107E68 = slot 135117 = 114990 + 20127.
            var good = alone.FindAll(x => { AllocOf(x.addr, out long ab, out long asz); return x.addr - ab < 0x200000 && asz <= 0x400000; });
            if (good.Count == 0) good = alone;
            if (good.Count == 1) StructAddr = good[0].addr;
            else if (good.Count > 1)
            {
                // Never guess: writing to the wrong place corrupts the game's memory.
                var list = new List<string>();
                foreach (var g in good) list.Add("0x" + g.addr.ToString("X") + " (region " + RegionInfo(g.addr) + ")");
                log?.Invoke("More than one candidate (" + string.Join(", ", list) + "); not writing anything. Load your save and try 'scan' again.");
                return 0;
            }
            if (good.Count == 0)
            {
                // Diagnostics: signature matches in large blocks that the value checks turned down.
                _sigOnly.Sort();
                int shown = 0;
                for (int i = 0; i < _sigOnly.Count && shown < 6; i++)
                {
                    long a = _sigOnly[i];
                    if ((i > 0 && a - _sigOnly[i - 1] < 292 * 8) || (i + 1 < _sigOnly.Count && _sigOnly[i + 1] - a < 292 * 8)) continue;
                    var sb = new System.Text.StringBuilder("Turned down 0x" + a.ToString("X") + ":");
                    for (int k = 254; k <= 263; k++) sb.Append(' ').Append(k).Append('=').Append(ReadI64(a + k * 8L).ToString("X"));
                    log?.Invoke(sb.ToString());
                    shown++;
                }
            }
            return good.Count;
        }

        void AllocOf(long a, out long allocBase, out long allocSize)
        {
            allocBase = 0; allocSize = long.MaxValue;
            if (VirtualQueryEx(_h, (IntPtr)a, out var m, (IntPtr)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == IntPtr.Zero) return;
            allocBase = m.AllocationBase.ToInt64();
            long p = allocBase, total = 0;
            while (VirtualQueryEx(_h, (IntPtr)p, out var r, (IntPtr)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) != IntPtr.Zero &&
                   r.AllocationBase.ToInt64() == allocBase && r.RegionSize.ToInt64() > 0)
            {
                total += r.RegionSize.ToInt64(); p += r.RegionSize.ToInt64();
                if (total > 0x40000000L) break; // big heap: stop counting
            }
            allocSize = total;
        }

        /// <summary>Where the found struct sits: allocation base, size and slot index inside it (diagnostics).</summary>
        public string Where()
        {
            if (StructAddr == 0) return "-";
            AllocOf(StructAddr, out long ab, out long asz);
            return "allocation 0x" + ab.ToString("X") + " (0x" + asz.ToString("X") + " bytes), slot " + (StructAddr - ab) / 8;
        }

        string RegionInfo(long a)
        {
            if (VirtualQueryEx(_h, (IntPtr)a, out var m, (IntPtr)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == IntPtr.Zero) return "?";
            long b = m.BaseAddress.ToInt64(), ab = m.AllocationBase.ToInt64();
            return "base 0x" + b.ToString("X") + " size 0x" + m.RegionSize.ToInt64().ToString("X") +
                   " alloc 0x" + ab.ToString("X") + " +0x" + (a - ab).ToString("X");
        }

        readonly List<long> _sigOnly = new List<long>();

        void ScanRegion(long baseA, long size, List<(long, long)> hits)
        {
            const int chunk = 4 * 1024 * 1024;
            const int overlap = 278 * 8;
            var buf = new byte[chunk + overlap];
            for (long off = 0; off < size; off += chunk)
            {
                int len = (int)Math.Min(chunk + overlap, size - off);
                if (!ReadProcessMemory(_h, (IntPtr)(baseA + off), buf, (IntPtr)len, out var read)) continue;
                int n = (int)read.ToInt64();
                int limit = Math.Min(n - 278 * 8, chunk);
                for (int i = 0; i <= limit; i += 8)
                {
                    if (BitConverter.ToInt64(buf, i) != 3) continue;
                    int b = i;
                    if (!SigOk(k => BitConverter.ToInt64(buf, b + k * 8))) continue;
                    if (size >= 0x200000 && _sigOnly.Count < 64) _sigOnly.Add(baseA + off + i);
                    float h = BitConverter.ToSingle(buf, b + 254 * 8);
                    int tr = BitConverter.ToInt32(buf, b + 257 * 8), col = BitConverter.ToInt32(buf, b + 258 * 8);
                    int v = BitConverter.ToInt32(buf, b + 259 * 8), u = BitConverter.ToInt32(buf, b + 263 * 8);
                    if (!ValuesOk(h, tr, col, v, u)) continue;
                    if (!ChopSlotsOk(k => BitConverter.ToInt64(buf, b + k * 8))) continue;
                    hits.Add((baseA + off + i, size));
                }
            }
        }

        public bool Write(ChopState s)
        {
            if (!StillValid()) return false;
            return WriteF(Slot(254), s.Happiness) & WriteF(Slot(255), s.Cleanliness) & WriteF(Slot(256), s.Hunger) &
                   WriteI32(Slot(257), s.TrainingLevel) & WriteI32(Slot(258), s.Collar) &
                   WriteI32(Slot(259), 1) & WriteI32(Slot(263), 1);
        }

        /// <summary>Raw game values (to back up/restore the original state).</summary>
        public sealed class Raw
        {
            public float Happiness, Cleanliness, Hunger; public int Training, Collar, Valid, UsedApp;
            public override string ToString() =>
                string.Join(";", Happiness.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Cleanliness.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Hunger.ToString(System.Globalization.CultureInfo.InvariantCulture), Training, Collar, Valid, UsedApp);
            public static Raw Parse(string t)
            {
                var p = t.Trim().Split(';'); var ci = System.Globalization.CultureInfo.InvariantCulture;
                return new Raw { Happiness = float.Parse(p[0], ci), Cleanliness = float.Parse(p[1], ci), Hunger = float.Parse(p[2], ci),
                    Training = int.Parse(p[3]), Collar = int.Parse(p[4]), Valid = int.Parse(p[5]), UsedApp = int.Parse(p[6]) };
            }
            // State of a fresh save that never used the app (main.c): all zero, collar 4.
            public static Raw GameDefault() => new Raw { Collar = 4 };
        }

        public Raw ReadRaw() => new Raw
        {
            Happiness = ReadF(Slot(254)), Cleanliness = ReadF(Slot(255)), Hunger = ReadF(Slot(256)),
            Training = ReadI32(Slot(257)), Collar = ReadI32(Slot(258)), Valid = ReadI32(Slot(259)), UsedApp = ReadI32(Slot(263))
        };

        public bool WriteRaw(Raw r)
        {
            if (!StillValid()) return false;
            return WriteF(Slot(254), r.Happiness) & WriteF(Slot(255), r.Cleanliness) & WriteF(Slot(256), r.Hunger) &
                   WriteI32(Slot(257), r.Training) & WriteI32(Slot(258), r.Collar) &
                   WriteI32(Slot(259), r.Valid) & WriteI32(Slot(263), r.UsedApp);
        }

        // ---------------- car orders (LS Customs app), read-only for now ----------------
        // social_controller.c copies each story character's app order into the same struct:
        // slot +130 is an array of 3 (count slot, then 41 slots per character: Michael, Franklin, Trevor),
        // +273 and +277 are arrays of 3 flags. Known fields of an order (index inside the 41):
        static readonly string[] OrderFields = {
            "model", "colour1", "colour2", "colour1Group", "colour2Group", "windowTint", "smokeR", "smokeG", "smokeB",
            "engine", "brakes", "wheel", "wheelType?", "exhaust", "suspension", "armour", "horn", "xenon",
            "bulletProofTyres", "turbo", "tyreSmoke", "21", "22", "23", "24", "25", "uid", "cost",
            "plateText", "plateText+1", "plateText+2", "plateText+3", "plateBack",
            "33 pending?", "34", "35", "36", "37 checkPlate?", "38 plateRejected?", "39", "40"
        };

        string ReadText(long a, int max)
        {
            var b = new byte[max];
            if (!ReadProcessMemory(_h, (IntPtr)a, b, (IntPtr)max, out _)) return "?";
            int n = Array.IndexOf(b, (byte)0); if (n < 0) n = max;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < n; i++) sb.Append(b[i] >= 0x20 && b[i] < 0x7f ? (char)b[i] : '.');
            return sb.ToString();
        }

        /// <summary>Human-readable dump of the three story car orders and their flags (reads only).</summary>
        public string DumpCarOrders()
        {
            if (!StillValid()) return "not connected to the game's app data";
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("struct 0x" + StructAddr.ToString("X") + "  flags +273: " + Flags(273) + "  +277: " + Flags(277) +
                          "  +281: " + ReadI64(Slot(281)) + " [" + ReadI64(Slot(282)) + "," + ReadI64(Slot(283)) + "," + ReadI64(Slot(284)) + "]");
            string[] who = { "Michael", "Franklin", "Trevor" };
            for (int c = 0; c < 3; c++)
            {
                int b = 131 + c * 41;
                sb.Append(who[c]).Append(" order (slot +").Append(b).Append("): plate=\"")
                  .Append(ReadText(Slot(b + 28), 32)).Append("\" model=0x").Append(((uint)ReadI32(Slot(b))).ToString("X8")).AppendLine();
                for (int f = 0; f < 41; f++)
                {
                    long raw = ReadI64(Slot(b + f));
                    sb.Append("  f_").Append(f).Append(' ').Append(OrderFields[f]).Append(" = ").Append((int)raw);
                    if ((raw >> 32) != 0) sb.Append(" (raw 0x").Append(raw.ToString("X16")).Append(')');
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        bool WriteSlot(long a, int v) => WriteProcessMemory(_h, (IntPtr)a, BitConverter.GetBytes((long)(uint)v), (IntPtr)8, out _);

        // App order key (number from social_controller's func_24, or a plain name) -> order field.
        static readonly (string key, int field)[] OrderMap = {
            ("1", 0), ("7", 1), ("8", 2), ("67", 3), ("68", 4), ("10", 5), ("26", 6), ("27", 7), ("28", 8),
            ("12", 9), ("13", 10), ("15", 11), ("14", 13), ("32", 14), ("30", 15), ("29", 16), ("33", 17),
            ("11", 18), ("31", 19), ("25", 20), ("0", 26), ("cost", 27)
        };

        /// <summary>
        /// Puts an app order into the game in the state social_controller leaves it in after accepting it
        /// (f_33 = 0, f_36 = 1, f_35 = 0). In story mode social_controller never gets that far (it waits for
        /// APP_HAS_SYNCED_DATA("car"), which needs Rockstar's cloud), but carmod_shop.c reads this state by
        /// itself: driving an undamaged car of the same model into LS Customs offers the app order ("Process
        /// order", CMOD_MAIN_0); applying it sets the plate (f_28, f_32) and the mods (func_3004) and clears
        /// f_36. An order still waiting at LS Customs is replaced. Returns false if not connected or if the
        /// game itself is handling an order for this character (f_33).
        /// </summary>
        public bool WriteCarOrder(CarOrder order, Action<string> log)
        {
            if (!StillValid() || order == null || order.Character < 0 || order.Character > 2) return false;
            int b = 131 + order.Character * 41;
            if (ReadI32(Slot(b + 33)) != 0) { log?.Invoke("The game is handling another car order for " + order.Who + "."); return false; }
            bool ok = true;
            foreach (var (key, field) in OrderMap)
                if (order.Fields.TryGetValue(key, out var s) && int.TryParse(s, out int v)) ok &= WriteSlot(Slot(b + field), v);
            var text = new byte[32];
            var t = System.Text.Encoding.ASCII.GetBytes((order.PlateText ?? "").ToUpperInvariant());
            Array.Copy(t, text, Math.Min(t.Length, 8));
            ok &= WriteProcessMemory(_h, (IntPtr)Slot(b + 28), text, (IntPtr)32, out _);
            ok &= WriteSlot(Slot(b + 32), order.PlateBack >= 0 && order.PlateBack <= 5 ? order.PlateBack : 0);
            foreach (int f in new[] { 33, 34, 35, 37, 38, 39, 40 }) ok &= WriteSlot(Slot(b + f), 0);
            ok &= WriteSlot(Slot(b + 36), 1); // last: "accepted, waiting at LS Customs"
            return ok;
        }

        public int CarOrderUid(int character) => ReadI32(Slot(131 + character * 41 + 26));

        /// <summary>Character c's car as the game keeps it for the app: 43 slots from slot 1 + c*43 (low 32 bits).</summary>
        public int[] CarForApp(int character)
        {
            if (!StillValid() || character < 0 || character > 2) return null;
            var v = new int[43];
            for (int i = 0; i < 43; i++) v[i] = ReadI32(Slot(1 + character * 43 + i));
            return v;
        }

        /// <summary>
        /// Which story characters social_controller would offer in the app (its default-car upload): Franklin
        /// always; Michael / Trevor once the first mission is done (f_9094.f_330[0]), the character is playable
        /// (f_2370.f_539.f_2348[c]) and was not killed in the ending (f_9094.f_99.f_58[135] / [136]). Slots are
        /// relative to the app struct (save global + f_20127); null when the arrays' size slots do not match,
        /// so a different game layout never unlocks anything by mistake.
        /// </summary>
        public bool[] StoryCharacters()
        {
            if (!StillValid()) return null;
            const int playable = 5257 - 20127, missions = 9094 + 330 - 20127, flags = 9094 + 99 + 58 - 20127;
            if (ReadI32(Slot(playable)) != 3 || ReadI32(Slot(missions)) != 100 || ReadI32(Slot(flags)) != 146) return null;
            bool firstMission = ReadI32(Slot(missions + 1)) != 0;
            bool Available(int c, int deadFlag) =>
                firstMission && ReadI32(Slot(playable + 1 + c)) != 0 && ReadI32(Slot(flags + 1 + deadFlag)) == 0;
            return new[] { Available(0, 135), true, Available(2, 136) };
        }

        /// <summary>
        /// Whether social_controller would send the Premier as Michael's default car instead of the Tailgater
        /// (func_486: story flag f_9094.f_99.f_58[128] set and [131] not). False when the flags cannot be read.
        /// </summary>
        public bool MichaelDrivesPremier()
        {
            if (!StillValid()) return false;
            const int flags = 9094 + 99 + 58 - 20127;
            return ReadI32(Slot(flags)) == 146 && ReadI32(Slot(flags + 1 + 128)) != 0 && ReadI32(Slot(flags + 1 + 131)) == 0;
        }

        // Global_33961 in the decompiled chop.c (1 from the player killing Chop until it spawns again) is
        // outside the save, so its index moves between builds. Only known for Enhanced 1.0.1158.16, where the
        // app struct is at slot 135117 of the globals allocation and that global is 33978 (verified in game;
        // 33979, chop.c's Global_33962, is set while the player interacts with Chop, not when Chop dies).
        const int KnownStructSlot = 135117, ChopKilledGlobal = 33978;
        long _slotFor;
        int _structSlot;

        /// <summary>Whether the player has killed Chop and it has not spawned again; null on unknown builds.</summary>
        public bool? ChopKilledByPlayer()
        {
            if (!StillValid()) return null;
            if (_slotFor != StructAddr)
            {
                AllocOf(StructAddr, out long ab, out _);
                _structSlot = (int)((StructAddr - ab) / 8);
                _slotFor = StructAddr;
            }
            if (_structSlot != KnownStructSlot) return null;
            int v = ReadI32(Slot(ChopKilledGlobal - KnownStructSlot));
            return v == 0 || v == 1 ? v == 1 : (bool?)null;
        }

        /// <summary>
        /// The dog app's chopSafeHouse as social_controller sends it: bit 0 of safehouse 6's state
        /// (f_7236[6], func_205(6)), set once Chop lives at Franklin's Vinewood Hills house. Null when the
        /// array's size slot does not read 10.
        /// </summary>
        public int? ChopSafeHouse()
        {
            if (!StillValid()) return null;
            const int houses = 7236 - 20127;
            if (ReadI32(Slot(houses)) != 10) return null;
            return ReadI32(Slot(houses + 1 + 6)) & 1;
        }

        // LS Customs unlock ids behind each bit of the app's unlockBitset1 / unlockBitset2, in bit order
        // (social_controller func_479 / func_435); -1 = always unlocked.
        static readonly int[] UnlockBitset1 = { -1, -1, 43, 44, 45, 55, 56, 57, 58, 59, 60, -1, 47, 48, 49, 50, -1, 13, 14, 15, 16, -1, 77, -1, -1, -1, -1, -1, -1, 46 };
        static readonly int[] UnlockBitset2 = { -1, 5, 6, 7, 8, 29, 30, 31, 32, 33, -1, 81, 51, 61, -1, 34, 35, 36, 37 };

        /// <summary>
        /// The app's spUnlocks unlockBitset1 / unlockBitset2, built like social_controller from the story's
        /// LS Customs unlocks (save f_2370.f_539.f_2241, a 5-word bitset; func_436), so the app only offers the
        /// parts the game sells. Null when that array's size slot does not read 5.
        /// </summary>
        public int[] CarModUnlocks()
        {
            if (!StillValid()) return null;
            const int bits = 5150 - 20127;
            if (ReadI32(Slot(bits)) != 5) return null;
            var w = new int[5];
            for (int i = 0; i < 5; i++) w[i] = ReadI32(Slot(bits + 1 + i));
            int Pack(int[] ids)
            {
                int v = 0;
                for (int b = 0; b < ids.Length; b++)
                    if (ids[b] < 0 || ((w[ids[b] / 32] >> (ids[b] % 32)) & 1) != 0) v |= 1 << b;
                return v;
            }
            return new[] { Pack(UnlockBitset1), Pack(UnlockBitset2) };
        }

        /// <summary>
        /// App orders LS Customs applied per character: f_285[c] (slots 286..288), at least 1 once f_281[c]
        /// (slots 282..284, "first order used") is set.
        /// </summary>
        public int[] CarOrderCounts()
        {
            if (!StillValid()) return null;
            var n = new int[3];
            for (int c = 0; c < 3; c++)
            {
                n[c] = Math.Max(0, ReadI32(Slot(286 + c)));
                if (n[c] == 0 && ReadI32(Slot(282 + c)) != 0) n[c] = 1;
            }
            return n;
        }

        /// <summary>The id the game gave the car app (app struct slot 272, written with "appUID").</summary>
        public int CarAppUid() => StillValid() ? ReadI32(Slot(272)) : 0;

        /// <summary>True while an order is waiting at LS Customs for this character (f_36).</summary>
        public bool CarOrderWaiting(int character) => ReadI32(Slot(131 + character * 41 + 36)) != 0;

        string Flags(int at) => ReadI64(Slot(at)) + " [" + ReadI64(Slot(at + 1)) + "," + ReadI64(Slot(at + 2)) + "," + ReadI64(Slot(at + 3)) + "]";

        public string Debug() =>
            $"0x{StructAddr:X}: happiness={ReadF(Slot(254)):0.#} tricks={ReadI32(Slot(257))} collar={ReadI32(Slot(258))} " +
            $"valid={ReadI32(Slot(259))} usedApp={ReadI32(Slot(263))}";
    }
}
