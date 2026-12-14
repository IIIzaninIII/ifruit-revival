// MemoryBridge.cs — acessa a struct do app do Chop direto na memória do GTA V (sem ScriptHookV).
//
// Cada global de script ocupa 8 bytes. A struct do app (SaveGlobal.f_AppBlock) tem uma
// assinatura fixa, igual na Legacy e na Enhanced (main.c): os slots +0, +130, +273 e +277 valem 3
// (tamanhos de arrays). A partir dela:
//   +254 felicidade (float)  +255 limpeza (float)  +256 fome (float)
//   +257 truques (int)       +258 coleira (int)    +259 dados válidos (int)
//   +263 usou o app (int)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ChopApp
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
        public long StructAddr { get; private set; }   // endereço do slot +0
        public string LastError { get; private set; }

        public bool Attached => _h != IntPtr.Zero && Game != null && !Game.HasExited;

        public bool Attach()
        {
            if (Attached) return true;
            Detach();
            foreach (var n in ProcessNames)
            {
                var ps = Process.GetProcessesByName(n);
                if (ps.Length == 0) continue;
                Game = ps[0];
                _h = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION, false, Game.Id);
                if (_h == IntPtr.Zero)
                {
                    LastError = "Sem permissão para abrir o processo (erro " + Marshal.GetLastWin32Error() +
                                "). BattlEye ligado? Ou rode este programa como administrador.";
                    Game = null; return false;
                }
                return true;
            }
            LastError = "GTA V não está aberto.";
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
            !float.IsNaN(h) && h >= 0f && h <= 100f && tr >= 0 && tr <= Tricks.Max &&
            col >= 0 && col < 64 && (valid == 0 || valid == 1) && (used == 0 || used == 1);

        public bool StillValid()
        {
            if (!Attached || StructAddr == 0) return false;
            return SigOk(i => ReadI64(Slot(i))) &&
                   ValuesOk(ReadF(Slot(254)), ReadI32(Slot(257)), ReadI32(Slot(258)), ReadI32(Slot(259)), ReadI32(Slot(263)));
        }

        /// <summary>Varre a memória privada RW do jogo procurando a assinatura. Retorna quantos candidatos achou.</summary>
        public int Scan(Action<string> log)
        {
            StructAddr = 0;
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
            log?.Invoke($"Varredura: {scanned / (1024 * 1024)} MB em {sw.ElapsedMilliseconds} ms, {hits.Count} candidato(s).");

            // Os blocos de globais do jogo são alocações grandes (>= 2 MB); cópias temporárias em pilhas de script, não.
            var good = hits.FindAll(x => x.regionSize >= 0x200000);
            if (good.Count == 0) good = hits;
            if (good.Count >= 1)
            {
                StructAddr = good[0].addr;
                if (good.Count > 1) log?.Invoke("Aviso: mais de um candidato; usando o primeiro em 0x" + StructAddr.ToString("X"));
            }
            return good.Count;
        }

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
                    float h = BitConverter.ToSingle(buf, b + 254 * 8);
                    int tr = BitConverter.ToInt32(buf, b + 257 * 8), col = BitConverter.ToInt32(buf, b + 258 * 8);
                    int v = BitConverter.ToInt32(buf, b + 259 * 8), u = BitConverter.ToInt32(buf, b + 263 * 8);
                    if (!ValuesOk(h, tr, col, v, u)) continue;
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

        /// <summary>Valores crus do jogo (para guardar/restaurar o estado original).</summary>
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
            // Estado de um save novo sem o app (main.c): tudo zerado, coleira 4.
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

        public string Debug() =>
            $"0x{StructAddr:X}: felicidade={ReadF(Slot(254)):0.#} truques={ReadI32(Slot(257))} coleira={ReadI32(Slot(258))} " +
            $"válido={ReadI32(Slot(259))} usouApp={ReadI32(Slot(263))}";
    }
}
