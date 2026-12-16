// iFruit Revival — PC program (no ScriptHookV). Runs outside the game and writes to GTA V's memory.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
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
            // --log-car-orders: append every change of the game's three story car orders to car-orders.txt.
            bool logCarOrders = Array.Exists(args, a => a.Equals("--log-car-orders", StringComparison.OrdinalIgnoreCase));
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
            string fromGame = "null", chopKilledSentAt = null; // what the app gets from the game, for the web page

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
                ",\"paused\":" + (paused ? "true" : "false") + ",\"hasOriginal\":" + (original != null ? "true" : "false") +
                ",\"fromGame\":" + (mem.StructAddr != 0 ? fromGame : "null") + "}");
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

            // Car orders (LS Customs in the iFruit app). The app uploads them to the cloud file below; each new
            // one is written into the game, where LS Customs offers it ("Process order"). Applied orders are
            // remembered in car-orders-applied.txt so they are never delivered twice.
            string carFile = Path.Combine(dir, "cloud", "members_sc_" + RosEmulator.RockstarId + "_GTA5_car_appsc.json");
            var ledger = new CarOrderLedger(Path.Combine(dir, "car-orders-applied.txt"));
            var carSaid = new Dictionary<int, int>(); // character -> uid already reported as waiting
            DateTime carFileTime = DateTime.MinValue;
            string gameCarFile = Path.Combine(dir, "cloud", "members_sc_" + RosEmulator.RockstarId + "_GTA5_car_gamesc.json");
            // Until the game is found the app keeps what the game last reported (cars, unlocks, order counts),
            // so a restart does not show default cars or a free first order again. With no game data yet
            // every story character starts locked; the write loop unlocks them from the live car blocks.
            string lastGameData = null;
            try
            {
                if (File.Exists(gameCarFile)) lastGameData = File.ReadAllText(gameCarFile);
                if (lastGameData == null || !Regex.IsMatch(lastGameData, "\"appUID\":\"-?[1-9]"))
                {
                    lastGameData = CarGameData.Build(0);
                    Directory.CreateDirectory(Path.GetDirectoryName(gameCarFile));
                    File.WriteAllText(gameCarFile, lastGameData);
                }
            }
            catch (IOException) { }
            if (SteamPersona.Get() != null) Log("Social Club nickname from Steam: " + server.Ros?.Nickname);
            else Log("Steam persona not found; nickname is " + server.Ros?.Nickname);
            List<CarOrder> appOrders = new List<CarOrder>();
            long nextCarCheck = 0;
            string carOrdersPath = Path.Combine(dir, "car-orders.txt");
            string lastCarOrders = null;
            bool chopWasKilled = false;
            var rng = new Random();
            Action deliverCarOrders = () =>
            {
                long nowMs = Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
                if (nowMs < nextCarCheck) return;
                nextCarCheck = nowMs + 2000;
                try
                {
                    var t = File.Exists(carFile) ? File.GetLastWriteTimeUtc(carFile) : DateTime.MinValue;
                    if (t != carFileTime) { carFileTime = t; appOrders = t == DateTime.MinValue ? new List<CarOrder>() : CarOrder.Parse(File.ReadAllText(carFile)); }
                }
                catch (IOException) { return; } // the server is writing it; next time
                foreach (var o in appOrders)
                {
                    if (ledger.Applied(o.Uid)) continue;
                    if (mem.CarOrderUid(o.Character) == o.Uid)
                    {
                        if (mem.CarOrderWaiting(o.Character))
                        {
                            if (!carSaid.TryGetValue(o.Character, out int said) || said != o.Uid)
                            {
                                carSaid[o.Character] = o.Uid;
                                Log("Car order for " + o.Who + " (plate \"" + o.PlateText + "\") is waiting at LS Customs: drive the same car in, clean and undamaged.");
                            }
                        }
                        else { ledger.MarkApplied(o.Uid); Log("LS Customs applied the car order for " + o.Who + "."); }
                        continue;
                    }
                    if (mem.WriteCarOrder(o, Log)) Log("Car order from the app sent to the game for " + o.Who + ".");
                }
                // The game's car file for the app (Michael's, Franklin's and Trevor's cars); see CarGameData.
                bool[] story = mem.StoryCharacters();
                int[] mods = mem.CarModUnlocks(), counts = mem.CarOrderCounts();
                bool premier = mem.MichaelDrivesPremier();
                string gameData = CarGameData.Build(mem.CarAppUid(), new[] { mem.CarForApp(0), mem.CarForApp(1), mem.CarForApp(2) }, counts,
                                                    appOrders.Count > 0 ? appOrders[appOrders.Count - 1].Character : 1,
                                                    story, mods, premier);
                if (gameData != lastGameData)
                {
                    bool first = lastGameData == null;
                    try { File.WriteAllText(gameCarFile, gameData); lastGameData = gameData; }
                    catch (IOException) { }
                    if (!first && lastGameData == gameData) server.Ros?.NotifyCloudFileChanged("GTA5/car/gamesc.json");
                }
                var ros = server.Ros;
                int? house = mem.ChopSafeHouse();
                if (ros != null && house.HasValue && ros.GameChopSafeHouse != house)
                {
                    ros.GameChopSafeHouse = house;
                    ros.NotifyCloudFileChanged("GTA5/dog/gamesc.json");
                }
                // Like social_controller: a new random chopKilled once each time the player kills Chop.
                bool killed = mem.ChopKilledByPlayer() == true;
                if (ros != null && killed && !chopWasKilled)
                {
                    int v;
                    do v = rng.Next(0, 65535); while (v == ros.ChopKilled);
                    ros.ChopKilled = v;
                    ros.NotifyCloudFileChanged("GTA5/dog/gamesc.json");
                    Log("Chop was killed in the game; the app will be told.");
                    chopKilledSentAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                }
                chopWasKilled = killed;
                string Bools(bool[] b) => b == null ? "null" : "[" + string.Join(",", b.Select(x => x ? "true" : "false")) + "]";
                string Ints(int[] n) => n == null ? "null" : "[" + string.Join(",", n) + "]";
                bool? killedNow = mem.ChopKilledByPlayer();
                fromGame = "{\"chopSafeHouse\":" + (house?.ToString() ?? "null") +
                           ",\"chopKilled\":" + (killedNow.HasValue ? (killedNow.Value ? "true" : "false") : "null") +
                           ",\"chopKilledSentAt\":" + (chopKilledSentAt ?? "null") +
                           ",\"characters\":" + Bools(story) + ",\"michaelPremier\":" + (premier ? "true" : "false") +
                           ",\"modUnlocks\":" + Ints(mods) + ",\"orderCounts\":" + Ints(counts) + "}";
                if (!logCarOrders) return;
                string dump = mem.DumpCarOrders();
                string body = dump.Substring(dump.IndexOf('\n') + 1); // without the address line
                if (body == lastCarOrders) return;
                lastCarOrders = body;
                File.AppendAllText(carOrdersPath, "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + dump);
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
                        if (readOnly) status = "connected (read-only)";
                        else if (mem.Write(sim.Snapshot())) { status = "connected"; deliverCarOrders(); }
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
