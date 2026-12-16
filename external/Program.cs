// iFruit Revival — PC program (no ScriptHookV), console version. Runs outside the game and writes to
// GTA V's memory. The launcher (launcher/) runs the same GameLink behind a window.
using System;
using System.Threading;

namespace IFruitRevival
{
    static class Program
    {
        static readonly object ConsoleLock = new object();
        static void Log(string m) { lock (ConsoleLock) Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + m); }

        static bool Flag(string[] args, string name) => Array.Exists(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

        static int Main(string[] args)
        {
            Console.Title = "iFruit Revival";
            var link = new GameLink(AppDomain.CurrentDomain.BaseDirectory, Log)
            {
                Offline = Flag(args, "--offline"),
                ReadOnly = Flag(args, "--read-only"),
                LogCarOrders = Flag(args, "--log-car-orders"),
            };
            link.Start();
            Console.CancelKeyPress += (o, e) => link.SaveIfChanged();

            string url = GameLink.ServerUrl;
            Console.WriteLine();
            Console.WriteLine("  iFruit Revival — no ScriptHookV");
            Console.WriteLine("  Phone app: " + url + "   (on this PC: http://127.0.0.1:" + GameLink.Port + ")");
            Console.WriteLine("  Original iFruit (patched APK): server.txt = " + url + "  — log in with any e-mail and any password");
            Console.WriteLine("  Commands: max | h <0-100> | t <0-4> | c <n> | status | scan | cars");
            Console.WriteLine("            reset (restore the game's original values and pause) | reset default | resume | exit");
            Console.WriteLine();

            var sim = link.Sim;
            while (true)
            {
                string line = Console.ReadLine();
                if (line == null) { Thread.Sleep(Timeout.Infinite); }
                var p = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 0) continue;
                int.TryParse(p.Length > 1 ? p[1] : "", out int v);
                switch (p[0].ToLowerInvariant())
                {
                    case "max": sim.Set(s => { s.Happiness = 100; s.Hunger = 100; s.Cleanliness = 100; s.TrainingLevel = Tricks.Max; }); Log("Everything maxed out."); break;
                    case "h": sim.Set(s => s.Happiness = v); Log("Happiness = " + v); break;
                    case "t": sim.Set(s => s.TrainingLevel = v); Log("Tricks = " + Tricks.Names[Math.Max(0, Math.Min(4, v))]); break;
                    case "c": sim.Set(s => s.Collar = v); Log("Collar = " + v + " (shows up the next time Chop spawns)"); break;
                    case "reset": Log(link.Reset(p.Length > 1 && p[1].ToLowerInvariant().StartsWith("def"))); break;
                    case "resume": link.Resume(); Log("Writing resumed."); break;
                    case "status": Log(link.Describe()); break;
                    case "scan": link.Rescan(); Log("Searching again."); break;
                    case "cars": Log(link.DumpCarOrders()); break;
                    case "exit": case "quit": case "q": link.Dispose(); return 0;
                    default: Log("Unknown command."); break;
                }
            }
        }
    }
}
