// IFruitRevivalScript.cs — ScriptHookVDotNet 3 script: connects the "app" to the game.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Forms;
using GTA;
using GTA.UI;
using LemonUI;
using LemonUI.Menus;

namespace IFruitRevival
{
    public class IFruitRevivalScript : Script
    {
        private readonly ChopGlobals _g = new ChopGlobals();
        private readonly ChopBridge _bridge;
        private readonly ChopSim _sim;
        private readonly ChopServer _server;
        private readonly string _statePath;
        private readonly string _pin;
        private readonly int _port;
        private readonly string _url;
        private readonly Keys _menuKey;

        private bool _validated, _warned;
        private int _nextWrite, _nextSave, _nextChopScan;
        private long _appliedRevision = -1;
        private int _appliedCollar = -1;
        private bool _chopWasDead;
        private bool _refreshing;
        private string _status = "waiting for the game to load";

        private readonly ObjectPool _pool = new ObjectPool();
        private NativeMenu _menu;
        private NativeSliderItem _happy;
        private NativeListItem<string> _tricks;
        private NativeListItem<int> _collar;
        private NativeItem _info, _diag;

        public IFruitRevivalScript()
        {
            // ---- configuration (IFruitRevival.ini next to the .dll) ----
            _g.SaveGlobal = Settings.GetValue("Globals", "SaveGlobal", _g.SaveGlobal);
            _g.AppBlock = Settings.GetValue("Globals", "AppBlock", _g.AppBlock);
            _g.DogData = Settings.GetValue("Globals", "DogData", _g.DogData);
            _g.UsedAppFlag = Settings.GetValue("Globals", "UsedAppFlag", _g.UsedAppFlag);
            _port = Settings.GetValue("Server", "Port", 8765);
            bool lan = Settings.GetValue("Server", "AllowLan", true);
            _menuKey = Settings.GetValue("Keys", "Menu", Keys.F7);
            _pin = Settings.GetValue("Server", "Pin", "");
            if (string.IsNullOrEmpty(_pin) || _pin.Length < 4)
            {
                _pin = new Random().Next(1000, 9999).ToString();
                Settings.SetValue("Server", "Pin", _pin);
                Settings.Save();
            }

            _bridge = new ChopBridge(_g);
            _statePath = Path.Combine(BaseDirectory, "IFruitRevival.state");
            _sim = ChopSim.Load(_statePath);

            _server = new ChopServer(_sim, _pin, GameInfoJson);
            try
            {
                _server.Start(lan ? IPAddress.Any : IPAddress.Loopback, _port);
                _url = "http://" + (lan ? LanIp() : "127.0.0.1") + ":" + _port;
            }
            catch (Exception e) { _url = "erro: " + e.Message; }

            BuildMenu();
            Tick += OnTick;
            KeyUp += (s, e) => { if (e.KeyCode == _menuKey) _menu.Visible = !_menu.Visible; };
            Aborted += (s, e) => { SaveState(); _server.Dispose(); };
        }

        // ------------------------------------------------------------------ loop
        private void OnTick(object sender, EventArgs e)
        {
            _pool.Process();
            if (Game.IsLoading) { _validated = false; return; }
            int now = Game.GameTime;

            if (!_validated)
            {
                if (_bridge.LooksValid())
                {
                    _validated = true; _warned = false; _appliedRevision = -1;
                    _status = "connected";
                    Notification.Show("~g~iFruit Revival~s~ connected.~n~Open on your phone: ~b~" + _url + "~s~~n~PIN: ~y~" + _pin);
                }
                else
                {
                    _status = "invalid offsets";
                    if (!_warned)
                    {
                        _warned = true;
                        Notification.Show("~r~iFruit Revival:~s~ struct address does not match this game build. Open the menu (" + _menuKey + ") > Find address.");
                    }
                    return;
                }
            }

            // Always rewrite (cheap) — covers "load save", "new game" and app changes.
            if (now >= _nextWrite)
            {
                _nextWrite = now + 1000;
                var s = _sim.Snapshot();
                _bridge.Write(s);
                if (s.Revision != _appliedRevision) { _appliedRevision = s.Revision; RefreshMenu(s); }
            }

            if (now >= _nextChopScan) { _nextChopScan = now + 750; HandleChopPed(); }
            if (now >= _nextSave) { _nextSave = now + 30000; SaveState(); }
        }

        private void HandleChopPed()
        {
            Ped chop = World.GetNearbyPeds(Game.Player.Character, 120f)
                            .FirstOrDefault(p => p.Model == new Model(PedHash.Chop));
            if (chop == null) { _appliedCollar = -1; return; }

            int textures = ChopBridge.CollarTextureCount(chop);
            if (textures > 0 && textures != _sim.CollarCount) { _sim.CollarCount = textures; RebuildCollarList(); }

            int collar = _sim.Snapshot().Collar;
            if (collar != _appliedCollar) { ChopBridge.ApplyCollarLive(chop, collar); _appliedCollar = collar; }

            bool dead = chop.IsDead;
            if (dead && !_chopWasDead) _sim.Do("chopkilled");
            _chopWasDead = dead;
        }

        private void SaveState()
        {
            try { _sim.Save(_statePath); } catch (Exception ex) { _status = "save error: " + ex.Message; }
        }

        private string GameInfoJson() =>
            "\"game\":{\"status\":\"" + _status + "\",\"connected\":" + (_validated ? "true" : "false") + "}";

        // ------------------------------------------------------------------ menu
        private void BuildMenu()
        {
            _menu = new NativeMenu("Chop", "iFruit app (recreated)");
            _pool.Add(_menu);

            _info = new NativeItem("Phone app", _url + "  PIN " + _pin);
            _menu.Add(_info);

            _happy = new NativeSliderItem("Happiness", "Above 66% he obeys and performs tricks.", 100, 50);
            _happy.ValueChanged += (s, e) => { if (!_refreshing) _sim.Set(st => st.Happiness = _happy.Value); };
            _menu.Add(_happy);

            _tricks = new NativeListItem<string>("Tricks learned", Tricks.Names);
            _tricks.ItemChanged += (s, e) => { if (!_refreshing) _sim.Set(st => st.TrainingLevel = _tricks.SelectedIndex); };
            _menu.Add(_tricks);

            _collar = new NativeListItem<int>("Collar", Enumerable.Range(0, _sim.CollarCount).ToArray());
            _collar.ItemChanged += (s, e) => { if (!_refreshing) _sim.Set(st => st.Collar = _collar.SelectedItem); };
            _menu.Add(_collar);

            var full = new NativeItem("Max everything", "Happiness 100, every trick, fed and clean.");
            full.Activated += (s, e) => _sim.Set(st => { st.Happiness = 100; st.Hunger = 100; st.Cleanliness = 100; st.TrainingLevel = Tricks.Max; });
            _menu.Add(full);

            var scan = new NativeItem("Find address automatically",
                "Use this if the invalid offsets message appears (different game build). Save your game first.");
            scan.Activated += (s, e) => AutoScan();
            _menu.Add(scan);

            _diag = new NativeItem("Diagnostics", "Shows the current values in the globals.");
            _diag.Activated += (s, e) => Notification.Show(_validated ? _bridge.Debug() : (_bridge.LastError ?? _status));
            _menu.Add(_diag);
        }

        private void RefreshMenu(ChopState s)
        {
            _refreshing = true;
            try
            {
                _happy.Value = (int)Math.Round(s.Happiness);
                _tricks.SelectedIndex = s.TrainingLevel;
                if (s.Collar < _collar.Items.Count) _collar.SelectedIndex = s.Collar;
            }
            finally { _refreshing = false; }
        }

        private void RebuildCollarList()
        {
            _collar.Items = Enumerable.Range(0, _sim.CollarCount).ToList();
        }

        private void AutoScan()
        {
            int from = Settings.GetValue("Scan", "From", 100000);
            int to = Settings.GetValue("Scan", "To", 200000);
            int found = ChopBridge.Scan(from, to);
            if (found < 0) { Notification.Show("~r~Not found~s~ (or more than one match). See the README to find it in the decompiled scripts."); return; }
            _g.AppBlock = found - _g.SaveGlobal;
            Settings.SetValue("Globals", "AppBlock", _g.AppBlock);
            Settings.Save();
            _validated = false; _warned = false;
            Notification.Show("~g~Found~s~ the struct at Global_" + found + ". Saved to IFruitRevival.ini.");
        }

        private static string LanIp()
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue; // skip virtual adapters
                foreach (var a in ni.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork) return a.Address.ToString();
            }
            return "127.0.0.1";
        }
    }
}
