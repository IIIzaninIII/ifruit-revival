// GameLink.cs — the local server plus the game link (memory reads and writes), shared by the console
// program and the launcher.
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
    public sealed class GameLink : IDisposable
    {
        public const int Port = 8765;

        /// <summary>--offline: act as if Rockstar's CDN were gone, to check the app still works without it.</summary>
        public bool Offline;
        /// <summary>--read-only: find the game's app data and log it, but never write to the game.</summary>
        public bool ReadOnly;
        /// <summary>--log-car-orders: append every change of the game's three story car orders to car-orders.txt.</summary>
        public bool LogCarOrders;

        /// <summary>Where the state, cloud files and logs live (the program's folder).</summary>
        public readonly string Dir;
        readonly Action<string> _log;
        void Log(string m) => _log(m);

        public string Status { get; private set; } = "looking for GTA V";
        public bool GameConnected => _mem.StructAddr != 0;
        public bool ServerRunning { get; private set; }
        public static string ServerUrl => "http://" + LanIp() + ":" + Port;

        readonly string _statePath, _originalPath;
        readonly ChopSim _sim;
        readonly MemoryBridge _mem = new MemoryBridge();
        MemoryBridge.Raw _original;
        ChopServer _server;
        volatile bool _paused, _running;
        Timer _saveTimer;
        Thread _worker;
        string _fromGame = "null", _chopKilledSentAt;
        long _savedRevision;
        readonly object _saveLock = new object();

        public GameLink(string dir, Action<string> log)
        {
            Dir = dir;
            _log = log;
            // Files from before the rename (ChopApp.*) are taken over once, so nothing is lost.
            foreach (var ext in new[] { ".state", ".original" })
            {
                string oldPath = Path.Combine(dir, "ChopApp" + ext), newPath = Path.Combine(dir, "IFruitRevival" + ext);
                try { if (File.Exists(oldPath) && !File.Exists(newPath)) File.Move(oldPath, newPath); } catch { }
            }
            _statePath = Path.Combine(dir, "IFruitRevival.state");
            _originalPath = Path.Combine(dir, "IFruitRevival.original");
            _sim = ChopSim.Load(_statePath);
            try { if (File.Exists(_originalPath)) _original = MemoryBridge.Raw.Parse(File.ReadAllText(_originalPath)); } catch { }
        }

        public ChopSim Sim => _sim;

        /// <summary>Starts the local server (port 8765) and the thread that looks for the game.</summary>
        public void Start()
        {
            _server = new ChopServer(_sim, () =>
                "\"game\":{\"status\":\"" + Status + "\",\"connected\":" + (GameConnected ? "true" : "false") +
                ",\"paused\":" + (_paused ? "true" : "false") + ",\"hasOriginal\":" + (_original != null ? "true" : "false") +
                ",\"fromGame\":" + (GameConnected ? _fromGame : "null") + "}");
            _server.Command = cmd =>
            {
                if (cmd == "reset") return Reset(false);
                if (cmd == "resetdefault") return Reset(true);
                if (cmd == "resume") { _paused = false; return "App resumed: the app's values are being applied to the game again."; }
                return null;
            };
            _server.Log = Log;
            _server.Ros = new RosEmulator(_sim, Dir, Log) { UseRockstarFiles = !Offline };
            if (Offline) Log("Offline mode: none of Rockstar's files are used.");
            if (ReadOnly) Log("Read-only mode: nothing is written to the game.");
            try { _server.Start(IPAddress.Any, Port); ServerRunning = true; }
            catch (Exception e) { Log("Could not open port " + Port + ": " + e.Message); }

            // Save whenever the state changed (app sync, web edit, console), independently of the
            // game: the write loop can spend minutes scanning or sit paused. Also on close.
            _savedRevision = _sim.Snapshot().Revision;
            _saveTimer = new Timer(_ => SaveIfChanged(), null, 5000, 5000);
            AppDomain.CurrentDomain.ProcessExit += (o, e) => SaveIfChanged();

            if (SteamPersona.Get() != null) Log("Social Club nickname from Steam: " + _server.Ros?.Nickname);
            else Log("Steam persona not found; nickname is " + _server.Ros?.Nickname);

            _running = true;
            _worker = new Thread(WorkLoop) { IsBackground = true, Name = "game link" };
            _worker.Start();
        }

        public void SaveIfChanged()
        {
            lock (_saveLock)
            {
                try
                {
                    var snap = _sim.Snapshot();
                    if (snap.Revision == _savedRevision) return;
                    _sim.Save(_statePath);
                    _savedRevision = snap.Revision;
                }
                catch (Exception e) { Log("Could not save IFruitRevival.state: " + e.Message); }
            }
        }

        /// <summary>Restores the game's original values (or the game defaults) and pauses writing.</summary>
        public string Reset(bool useDefault)
        {
            if (ReadOnly) return "Read-only mode: nothing is written to the game.";
            var r = useDefault || _original == null ? MemoryBridge.Raw.GameDefault() : _original;
            _paused = true;
            Thread.Sleep(1200); // let the write loop stop
            if (!_mem.WriteRaw(r)) return "Could not write right now (game loading?). Try again.";
            return (useDefault || _original == null ? "Game default values" : "Original values") +
                   " restored and app paused. Save the game to keep them.";
        }

        public void Resume() => _paused = false;
        /// <summary>Gives the running server the app's request-body key (after the launcher built the APK).</summary>
        public void SetPlatformKey(string base64) => _server?.Ros?.SetPlatformKey(base64);
        public void Rescan() => _mem.Detach();
        public string Describe() => Status + (GameConnected ? " | " + _mem.Debug() : "");
        public string DumpCarOrders() => GameConnected ? "Car orders:\n" + _mem.DumpCarOrders() : "Not connected to the game yet.";

        // ---- car orders and the game → app files ----
        string _carFile, _gameCarFile, _carOrdersPath, _lastGameData, _lastCarOrders;
        CarOrderLedger _ledger;
        readonly Dictionary<int, int> _carSaid = new Dictionary<int, int>(); // character -> uid already reported as waiting
        DateTime _carFileTime = DateTime.MinValue;
        List<CarOrder> _appOrders = new List<CarOrder>();
        long _nextCarCheck;
        bool _chopWasKilled;
        readonly Random _rng = new Random();

        void PrepareCarFiles()
        {
            // Car orders (LS Customs in the iFruit app). The app uploads them to the cloud file below; each new
            // one is written into the game, where LS Customs offers it ("Process order"). Applied orders are
            // remembered in car-orders-applied.txt so they are never delivered twice.
            _carFile = Path.Combine(Dir, "cloud", "members_sc_" + RosEmulator.RockstarId + "_GTA5_car_appsc.json");
            _ledger = new CarOrderLedger(Path.Combine(Dir, "car-orders-applied.txt"));
            _gameCarFile = Path.Combine(Dir, "cloud", "members_sc_" + RosEmulator.RockstarId + "_GTA5_car_gamesc.json");
            _carOrdersPath = Path.Combine(Dir, "car-orders.txt");
            // Until the game is found the app keeps what the game last reported (cars, unlocks, order counts),
            // so a restart does not show default cars or a free first order again. With no game data yet
            // every story character starts locked; the write loop unlocks them from the live car blocks.
            try
            {
                if (File.Exists(_gameCarFile)) _lastGameData = File.ReadAllText(_gameCarFile);
                if (_lastGameData == null || !Regex.IsMatch(_lastGameData, "\"appUID\":\"-?[1-9]"))
                {
                    _lastGameData = CarGameData.Build(0);
                    Directory.CreateDirectory(Path.GetDirectoryName(_gameCarFile));
                    File.WriteAllText(_gameCarFile, _lastGameData);
                }
            }
            catch (IOException) { }
        }

        void DeliverCarOrders()
        {
            long nowMs = Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
            if (nowMs < _nextCarCheck) return;
            _nextCarCheck = nowMs + 2000;
            try
            {
                var t = File.Exists(_carFile) ? File.GetLastWriteTimeUtc(_carFile) : DateTime.MinValue;
                if (t != _carFileTime) { _carFileTime = t; _appOrders = t == DateTime.MinValue ? new List<CarOrder>() : CarOrder.Parse(File.ReadAllText(_carFile)); }
            }
            catch (IOException) { return; } // the server is writing it; next time
            foreach (var o in _appOrders)
            {
                if (_ledger.Applied(o.Uid)) continue;
                if (_mem.CarOrderUid(o.Character) == o.Uid)
                {
                    if (_mem.CarOrderWaiting(o.Character))
                    {
                        if (!_carSaid.TryGetValue(o.Character, out int said) || said != o.Uid)
                        {
                            _carSaid[o.Character] = o.Uid;
                            Log("Car order for " + o.Who + " (plate \"" + o.PlateText + "\") is waiting at LS Customs: drive the same car in, clean and undamaged.");
                        }
                    }
                    else { _ledger.MarkApplied(o.Uid); Log("LS Customs applied the car order for " + o.Who + "."); }
                    continue;
                }
                if (_mem.WriteCarOrder(o, Log)) Log("Car order from the app sent to the game for " + o.Who + ".");
            }
            // The game's car file for the app (Michael's, Franklin's and Trevor's cars); see CarGameData.
            bool[] story = _mem.StoryCharacters();
            int[] mods = _mem.CarModUnlocks(), counts = _mem.CarOrderCounts();
            bool premier = _mem.MichaelDrivesPremier();
            string gameData = CarGameData.Build(_mem.CarAppUid(), new[] { _mem.CarForApp(0), _mem.CarForApp(1), _mem.CarForApp(2) }, counts,
                                                _appOrders.Count > 0 ? _appOrders[_appOrders.Count - 1].Character : 1,
                                                story, mods, premier);
            if (gameData != _lastGameData)
            {
                bool first = _lastGameData == null;
                try { File.WriteAllText(_gameCarFile, gameData); _lastGameData = gameData; }
                catch (IOException) { }
                if (!first && _lastGameData == gameData) _server.Ros?.NotifyCloudFileChanged("GTA5/car/gamesc.json");
            }
            var ros = _server.Ros;
            int? house = _mem.ChopSafeHouse();
            if (ros != null && house.HasValue && ros.GameChopSafeHouse != house)
            {
                ros.GameChopSafeHouse = house;
                ros.NotifyCloudFileChanged("GTA5/dog/gamesc.json");
            }
            // Like social_controller: a new random chopKilled once each time the player kills Chop.
            bool? killedNow = _mem.ChopKilledByPlayer();
            bool killed = killedNow == true;
            if (ros != null && killed && !_chopWasKilled)
            {
                int v;
                do v = _rng.Next(0, 65535); while (v == ros.ChopKilled);
                ros.ChopKilled = v;
                ros.NotifyCloudFileChanged("GTA5/dog/gamesc.json");
                Log("Chop was killed in the game; the app will be told.");
                _chopKilledSentAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            }
            _chopWasKilled = killed;
            string Bools(bool[] b) => b == null ? "null" : "[" + string.Join(",", b.Select(x => x ? "true" : "false")) + "]";
            string Ints(int[] n) => n == null ? "null" : "[" + string.Join(",", n) + "]";
            _fromGame = "{\"chopSafeHouse\":" + (house?.ToString() ?? "null") +
                        ",\"chopKilled\":" + (killedNow.HasValue ? (killedNow.Value ? "true" : "false") : "null") +
                        ",\"chopKilledSentAt\":" + (_chopKilledSentAt ?? "null") +
                        ",\"characters\":" + Bools(story) + ",\"michaelPremier\":" + (premier ? "true" : "false") +
                        ",\"modUnlocks\":" + Ints(mods) + ",\"orderCounts\":" + Ints(counts) + "}";
            if (!LogCarOrders) return;
            string dump = _mem.DumpCarOrders();
            string body = dump.Substring(dump.IndexOf('\n') + 1); // without the address line
            if (body == _lastCarOrders) return;
            _lastCarOrders = body;
            File.AppendAllText(_carOrdersPath, "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + dump);
        }

        void WorkLoop()
        {
            PrepareCarFiles();
            while (_running)
            {
                try
                {
                    if (!_mem.Attached)
                    {
                        if (_mem.Attach()) Log("Attached to process " + _mem.Game.ProcessName + " (PID " + _mem.Game.Id + ").");
                        else { Status = _mem.LastError; Thread.Sleep(3000); continue; }
                    }
                    if (_mem.StructAddr == 0 || !_mem.StillValid())
                    {
                        Status = "looking for Chop's data (load your save)";
                        int n = _mem.Scan(Log);
                        if (n == 0) { Thread.Sleep(8000); continue; }
                        Log("Found Chop's data. " + _mem.Debug() + " | " + _mem.Where());
                        if (_original == null)
                        {
                            var cur = _mem.ReadRaw();
                            if (cur.Valid == 1 && cur.UsedApp == 1)
                                Log("Current values look like they were written by iFruit Revival already; 'reset' will use the game defaults.");
                            else
                            {
                                _original = cur;
                                File.WriteAllText(_originalPath, _original.ToString());
                                Log("Original game values saved to IFruitRevival.original (use 'reset' to go back to them).");
                            }
                        }
                    }
                    if (_paused) { Status = "paused (original values restored)"; Thread.Sleep(1000); continue; }
                    if (ReadOnly) Status = "connected (read-only)";
                    else if (_mem.Write(_sim.Snapshot())) { Status = "connected"; DeliverCarOrders(); }
                    else Status = "write failed; searching again";
                }
                catch (Exception e) { Log("Error: " + e.Message); _mem.Detach(); }
                Thread.Sleep(1000);
            }
        }

        public void Dispose()
        {
            _running = false;
            _saveTimer?.Dispose();
            try { _sim.Save(_statePath); } catch { }
            _server?.Dispose();
            _mem.Dispose();
        }

        public static string LanIp()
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
