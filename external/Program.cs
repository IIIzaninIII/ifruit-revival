// iFruit Revival — PC program (no ScriptHookV). Runs outside the game and writes to GTA V's memory.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;

namespace IFruitRevival
{
    static class Program
    {
        static readonly object ConsoleLock = new object();
        static void Log(string m) { lock (ConsoleLock) Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + m); }

        static int Main(string[] args)
        {
            // --offline: act as if Rockstar's CDN were gone, to check the app still works without it.
            bool offline = Array.Exists(args, a => a.Equals("--offline", StringComparison.OrdinalIgnoreCase));
            // --read-only: find the game's app data and log it, but never write to the game.
            bool readOnly = Array.Exists(args, a => a.Equals("--read-only", StringComparison.OrdinalIgnoreCase));
            // --write-car-order: EXPERIMENT, put the last LS Customs app order (cloud/..._GTA5_car_appsc.json)
            // into the game once, as if the game had read it from the app.
            bool writeCarOrder = Array.Exists(args, a => a.Equals("--write-car-order", StringComparison.OrdinalIgnoreCase));
            Console.Title = "iFruit Revival";
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            // Files from before the rename (ChopApp.*) are taken over once, so nothing is lost.
            foreach (var ext in new[] { ".state", ".original" })
            {
                string oldPath = Path.Combine(dir, "ChopApp" + ext), newPath = Path.Combine(dir, "IFruitRevival" + ext);
                try { if (File.Exists(oldPath) && !File.Exists(newPath)) File.Move(oldPath, newPath); } catch { }
            }
            string statePath = Path.Combine(dir, "IFruitRevival.state");
            int port = 8765;

            var sim = ChopSim.Load(statePath);
            string originalPath = Path.Combine(dir, "IFruitRevival.original");
            MemoryBridge.Raw original = null;
            try { if (File.Exists(originalPath)) original = MemoryBridge.Raw.Parse(File.ReadAllText(originalPath)); } catch { }
            bool paused = false;
            Func<bool, string> doReset = null;
            var mem = new MemoryBridge();
            string status = "looking for GTA V";

            doReset = useDefault =>
            {
                if (readOnly) return "Read-only mode: nothing is written to the game.";
                var r = useDefault || original == null ? MemoryBridge.Raw.GameDefault() : original;
                paused = true;
                Thread.Sleep(1200); // let the write loop stop
                if (!mem.WriteRaw(r)) return "Could not write right now (game loading?). Try again.";
                return (useDefault || original == null ? "Game default values" : "Original values") +
                       " restored and app paused. Save the game to keep them.";
            };

            var server = new ChopServer(sim, () =>
                "\"game\":{\"status\":\"" + status + "\",\"connected\":" + (mem.StructAddr != 0 ? "true" : "false") +
                ",\"paused\":" + (paused ? "true" : "false") + ",\"hasOriginal\":" + (original != null ? "true" : "false") + "}");
            server.Command = cmd =>
            {
                if (cmd == "reset") return doReset(false);
                if (cmd == "resetdefault") return doReset(true);
                if (cmd == "resume") { paused = false; return "App resumed: the app's values are being applied to the game again."; }
                return null;
            };
            server.Log = Log;
            server.Ros = new RosEmulator(sim, dir, Log) { UseRockstarFiles = !offline };
            if (offline) Log("Offline mode: none of Rockstar's files are used.");
            if (readOnly) Log("Read-only mode: nothing is written to the game.");
            try { server.Start(IPAddress.Any, port); }
            catch (Exception e) { Log("Could not open port " + port + ": " + e.Message); }

            Console.WriteLine();
            Console.WriteLine("  iFruit Revival — no ScriptHookV");
            Console.WriteLine("  Phone app: http://" + LanIp() + ":" + port + "   (on this PC: http://127.0.0.1:" + port + ")");
            Console.WriteLine("  Original iFruit (patched APK): server.txt = http://" + LanIp() + ":" + port + "  — log in with any e-mail and any password");
            Console.WriteLine("  Commands: max | h <0-100> | t <0-4> | c <n> | status | scan | cars");
            Console.WriteLine("            reset (restore the game's original values and pause) | reset default | resume | exit");
            Console.WriteLine();

            // Save whenever the state changed (app sync, web edit, console), independently of the
            // game: the write loop below can spend minutes scanning or sit paused. Also on close.
            long savedRevision = sim.Snapshot().Revision;
            object saveLock = new object();
            Action saveIfChanged = () =>
            {
                lock (saveLock)
                {
                    try
                    {
                        var snap = sim.Snapshot();
                        if (snap.Revision == savedRevision) return;
                        sim.Save(statePath);
                        savedRevision = snap.Revision;
                    }
                    catch (Exception e) { Log("Could not save IFruitRevival.state: " + e.Message); }
                }
            };
            var saveTimer = new Timer(_ => saveIfChanged(), null, 5000, 5000);
            Console.CancelKeyPress += (o, e) => saveIfChanged();
            AppDomain.CurrentDomain.ProcessExit += (o, e) => saveIfChanged();

            // Car orders (LS Customs app): read-only research. Every change of the three story orders is
            // appended to car-orders.txt so it can be compared with what the app sent.
            string carOrdersPath = Path.Combine(dir, "car-orders.txt");
            string lastCarOrders = null;
            long nextCarCheck = 0;
            Action checkCarOrders = () =>
            {
                if ((long)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000)) < nextCarCheck) return;
                nextCarCheck = (long)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000)) + (writeCarOrder ? 1000 : 5000);
                string dump = mem.DumpCarOrders();
                string body = dump.Substring(dump.IndexOf('\n') + 1); // without the address line
                if (body == lastCarOrders) return;
                bool first = lastCarOrders == null;
                lastCarOrders = body;
                File.AppendAllText(carOrdersPath, "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + dump);
                Log(first ? "Car orders saved to car-orders.txt." : "Car orders changed in the game (see car-orders.txt).");
            };

            int orderTries = 0, orderChar = -1, orderUid = 0;
            long orderCheckUntil = 0;
            Action carOrderExperiment = () =>
            {
                if (!writeCarOrder || orderTries >= 5) return;
                long nowMs = (long)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000));
                if (orderChar >= 0)
                {
                    if (mem.CarOrderUid(orderChar) == orderUid) { if (nowMs > orderCheckUntil) { Log("Car order is still in the game after 30 s."); orderTries = 5; } return; }
                    Log("The game replaced the car order (uid " + mem.CarOrderUid(orderChar) + "); writing it again.");
                }
                string file = Path.Combine(dir, "cloud", "members_sc_" + RosEmulator.RockstarId + "_GTA5_car_appsc.json");
                if (!File.Exists(file)) { Log("No car order from the app yet (" + Path.GetFileName(file) + ")."); orderTries = 5; return; }
                string json = File.ReadAllText(file);
                var m = System.Text.RegularExpressions.Regex.Match(json, "\"sp([0-2])_order\"\\s*:\\s*\\{([^}]*)\\}");
                if (!m.Success) { Log("The app's car file has no story-mode order."); orderTries = 5; return; }
                var order = new System.Collections.Generic.Dictionary<string, string>();
                foreach (System.Text.RegularExpressions.Match kv in System.Text.RegularExpressions.Regex.Matches(m.Groups[2].Value, "\"([^\"]+)\"\\s*:\\s*\"([^\"]*)\""))
                    order[kv.Groups[1].Value] = kv.Groups[2].Value;
                var pm = System.Text.RegularExpressions.Regex.Match(json, "\"plate\"\\s*:\\s*\\{([^}]*)\\}");
                string plate = null; int back = 0;
                if (pm.Success)
                {
                    var t = System.Text.RegularExpressions.Regex.Match(pm.Groups[1].Value, "\"carPlateText\"\\s*:\\s*\"([^\"]*)\"");
                    if (t.Success) plate = t.Groups[1].Value;
                    var bk = System.Text.RegularExpressions.Regex.Match(pm.Groups[1].Value, "\"9\"\\s*:\\s*\"(\\d+)\"");
                    if (bk.Success) back = int.Parse(bk.Groups[1].Value);
                }
                int c = int.Parse(m.Groups[1].Value);
                orderTries++;
                if (mem.WriteCarOrder(c, order, plate, back, Log))
                {
                    orderChar = c; orderUid = mem.CarOrderUid(c); orderCheckUntil = nowMs + 30000;
                    Log("Car order written for " + new[] { "Michael", "Franklin", "Trevor" }[c] + ": model " + order["1"] + ", plate \"" + plate + "\" (try " + orderTries + ").");
                }
            };

            bool running = true;
            var worker = new Thread(() =>
            {
                while (running)
                {
                    try
                    {
                        if (!mem.Attached)
                        {
                            if (mem.Attach()) Log("Attached to process " + mem.Game.ProcessName + " (PID " + mem.Game.Id + ").");
                            else { status = mem.LastError; Thread.Sleep(3000); continue; }
                        }
                        if (mem.StructAddr == 0 || !mem.StillValid())
                        {
                            status = "looking for Chop's data (load your save)";
                            int n = mem.Scan(Log);
                            if (n == 0) { Thread.Sleep(8000); continue; }
                            Log("Found Chop's data. " + mem.Debug() + " | " + mem.Where());
                            if (original == null)
                            {
                                var cur = mem.ReadRaw();
                                if (cur.Valid == 1 && cur.UsedApp == 1)
                                    Log("Current values look like they were written by iFruit Revival already; 'reset' will use the game defaults.");
                                else
                                {
                                    original = cur;
                                    File.WriteAllText(originalPath, original.ToString());
                                    Log("Original game values saved to IFruitRevival.original (use 'reset' to go back to them).");
                                }
                            }
                        }
                        if (paused) { status = "paused (original values restored)"; Thread.Sleep(1000); continue; }
                        if (readOnly) { status = "connected (read-only)"; carOrderExperiment(); checkCarOrders(); }
                        else if (mem.Write(sim.Snapshot())) { status = "connected"; carOrderExperiment(); checkCarOrders(); }
                        else status = "write failed; searching again";
                    }
                    catch (Exception e) { Log("Error: " + e.Message); mem.Detach(); }
                    Thread.Sleep(1000);
                }
            }) { IsBackground = true };
            worker.Start();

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
                    case "reset": Log(doReset(p.Length > 1 && p[1].ToLowerInvariant().StartsWith("def"))); break;
                    case "resume": paused = false; Log("Writing resumed."); break;
                    case "status": Log(status + (mem.StructAddr != 0 ? " | " + mem.Debug() : "")); break;
                    case "scan": mem.Detach(); Log("Searching again."); break;
                    case "cars": Log(mem.StructAddr != 0 ? "Car orders:\n" + mem.DumpCarOrders() : "Not connected to the game yet."); break;
                    case "exit": case "quit": case "q":
                        running = false; saveTimer.Dispose(); sim.Save(statePath); server.Dispose(); mem.Dispose(); return 0;
                    default: Log("Unknown command."); break;
                }
            }
        }

        static string LanIp()
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue;
                foreach (var a in ni.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork) return a.Address.ToString();
            }
            return "127.0.0.1";
        }
    }
}
