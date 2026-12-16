// MainForm.cs — the launcher window: server status, APK build, phone install, log.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IFruitRevival.Launcher
{
    public sealed class MainForm : Form
    {
        readonly GameLink _link;
        readonly Settings _settings = Settings.Load();
        readonly TextBox _log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = SystemColors.Window };
        readonly Label _server = new Label { AutoSize = true }, _game = new Label { AutoSize = true };
        readonly TextBox _apk = new TextBox(), _mainObb = new TextBox(), _patchObb = new TextBox();
        readonly Button _build = new Button { Text = "Build APK", AutoSize = true };
        readonly Label _buildState = new Label { AutoSize = true };
        readonly ComboBox _devices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 480 };
        readonly TextBox _serverUrl = new TextBox { Width = 260 };
        readonly TextBox _wifiAddr = new TextBox { Width = 160 }, _pairAddr = new TextBox { Width = 160 }, _pairCode = new TextBox { Width = 80 };
        readonly Button _install = new Button { Text = "Install on phone", AutoSize = true };
        readonly List<Control> _busyControls = new List<Control>();
        CancellationTokenSource _cancel;
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 1000 };

        public MainForm()
        {
            Text = "iFruit Revival";
            Width = 900; Height = 720;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _link = new GameLink(AppDomain.CurrentDomain.BaseDirectory, Log);

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, Padding = new Padding(10, 8, 10, 4) };
            var links = new FlowLayoutPanel { AutoSize = true };
            links.Controls.Add(LinkButton("Open the web viewer", () => Open("http://127.0.0.1:" + GameLink.Port)));
            links.Controls.Add(LinkButton("Open the program folder", () => Open(AppDomain.CurrentDomain.BaseDirectory)));
            links.Controls.Add(LinkButton("Project page", () => Open("https://github.com/IIIzaninIII/ifruit-revival")));
            top.Controls.Add(_server);
            top.Controls.Add(_game);
            top.Controls.Add(links);

            var tabs = new TabControl { Dock = DockStyle.Top, Height = 300 };
            tabs.TabPages.Add(BuildTab());
            tabs.TabPages.Add(PhoneTab());

            var logBox = new GroupBox { Text = "Log", Dock = DockStyle.Fill, Padding = new Padding(6) };
            logBox.Controls.Add(_log);

            Controls.Add(logBox);
            Controls.Add(tabs);
            Controls.Add(top);

            _apk.Text = _settings.Get("apk");
            _mainObb.Text = _settings.Get("mainObb");
            _patchObb.Text = _settings.Get("patchObb");
            _wifiAddr.Text = _settings.Get("wifi");
            _serverUrl.Text = GameLink.ServerUrl;

            Load += (o, e) =>
            {
                _link.Start();
                if (_link.ServerRunning) Log("Server running at " + GameLink.ServerUrl + ": keep this window open while you play.");
                UpdateStatus();
                UpdateBuildState();
                _timer.Tick += (s, a) => UpdateStatus();
                _timer.Start();
                RefreshDevices(quiet: true);
            };
            FormClosing += (o, e) =>
            {
                _cancel?.Cancel();
                SaveSettings();
                _link.Dispose();
            };
        }

        // ---------- tabs ----------

        TabPage BuildTab()
        {
            var page = new TabPage("1. Build the app") { Padding = new Padding(10) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var intro = new Label
            {
                AutoSize = true, MaximumSize = new Size(840, 0),
                Text = "Pick your own copies of the original files. Nothing from Rockstar comes with this program: " +
                       "the patched app is built on this PC from the files you choose.",
            };
            grid.Controls.Add(intro, 0, 0);
            grid.SetColumnSpan(intro, 3);
            FileRow(grid, 1, "iFruit 1.11.44.3 APK", _apk, "APK (*.apk)|*.apk|All files|*.*");
            FileRow(grid, 2, "main.98 OBB (1.10.40.4)", _mainObb, "OBB (*.obb)|*.obb|All files|*.*");
            FileRow(grid, 3, "patch.143 OBB (1.10.40.4)", _patchObb, "OBB (*.obb)|*.obb|All files|*.*");
            var row = new FlowLayoutPanel { AutoSize = true };
            row.Controls.Add(_build);
            row.Controls.Add(_buildState);
            grid.Controls.Add(row, 0, 4);
            grid.SetColumnSpan(row, 3);
            _build.Click += async (o, e) => await BuildApk();
            _busyControls.Add(_build);
            page.Controls.Add(grid);
            return page;
        }

        TabPage PhoneTab()
        {
            var page = new TabPage("2. Install on the phone") { Padding = new Padding(10) };
            var col = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            col.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(840, 0),
                Text = "Turn on USB debugging on the phone (Settings > Developer options) and plug it in, or use wireless " +
                       "debugging (Android 11+): pair once with the code the phone shows, then connect.",
            });

            var devRow = Row();
            var refresh = new Button { Text = "Refresh", AutoSize = true };
            refresh.Click += (o, e) => RefreshDevices(quiet: false);
            devRow.Controls.Add(Caption("Phone"));
            devRow.Controls.Add(_devices);
            devRow.Controls.Add(refresh);
            col.Controls.Add(devRow);

            var pairRow = Row();
            var pair = new Button { Text = "Pair", AutoSize = true };
            pair.Click += async (o, e) => await Run("Pairing", c =>
            {
                Log(PhoneInstaller.Pair(_pairAddr.Text.Trim(), _pairCode.Text.Trim(), Log) ? "Paired." : "Pairing failed: check the address and the code.");
            });
            pairRow.Controls.Add(Caption("Wi-Fi pairing"));
            pairRow.Controls.Add(Hint(_pairAddr, "IP:port"));
            pairRow.Controls.Add(Hint(_pairCode, "code"));
            pairRow.Controls.Add(pair);
            col.Controls.Add(pairRow);

            var wifiRow = Row();
            var connect = new Button { Text = "Connect", AutoSize = true };
            connect.Click += async (o, e) => await Run("Connecting", c =>
            {
                bool ok = PhoneInstaller.Connect(_wifiAddr.Text.Trim(), Log);
                Log(ok ? "Connected." : "Could not connect: check the address shown under Wireless debugging.");
                BeginInvoke((Action)(() => RefreshDevices(quiet: true)));
            });
            wifiRow.Controls.Add(Caption("Wi-Fi connect"));
            wifiRow.Controls.Add(Hint(_wifiAddr, "IP:port"));
            wifiRow.Controls.Add(connect);
            col.Controls.Add(wifiRow);

            var srvRow = Row();
            srvRow.Controls.Add(Caption("Server address"));
            srvRow.Controls.Add(_serverUrl);
            srvRow.Controls.Add(new Label { AutoSize = true, Text = "(this PC; the phone must be on the same network)", Padding = new Padding(0, 6, 0, 0) });
            col.Controls.Add(srvRow);

            var actRow = Row();
            var open = new Button { Text = "Open iFruit on the phone", AutoSize = true };
            open.Click += async (o, e) =>
            {
                var d = _devices.SelectedItem as Device;
                if (d == null) { Log("Pick a phone first."); return; }
                await Run("Opening", c => PhoneInstaller.Launch(d, Log));
            };
            _install.Click += async (o, e) => await InstallApk();
            actRow.Controls.Add(_install);
            actRow.Controls.Add(open);
            col.Controls.Add(actRow);
            _busyControls.AddRange(new Control[] { _install, open, pair, connect, refresh });

            page.Controls.Add(col);
            return page;
        }

        // ---------- actions ----------

        async Task BuildApk()
        {
            SaveSettings();
            string apk = _apk.Text.Trim(), main = _mainObb.Text.Trim(), patch = _patchObb.Text.Trim();
            if (!EnsureTools(Tools.Java, Tools.Apktool, Tools.Signer)) return;
            bool ok = false;
            await Run("Building the app", c => { ApkBuilder.Build(apk, main, patch, Log, c); ok = true; });
            UpdateBuildState();
            if (!ok) return;
            try { _link.SetPlatformKey(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ApkBuilder.PlatformKeyFile)).Trim()); }
            catch (Exception ex) { Log("Platform key: " + ex.Message); }
            Log("Next: go to \"2. Install on the phone\".");
        }

        async Task InstallApk()
        {
            SaveSettings();
            if (!ApkBuilder.Built) { Log("Build the app first (tab 1)."); return; }
            if (!EnsureTools(Tools.Adb)) return;
            var d = _devices.SelectedItem as Device;
            if (d == null) { RefreshDevices(quiet: false); d = _devices.SelectedItem as Device; }
            if (d == null) { Log("No phone found. Connect it (USB debugging or Wi-Fi) and press Refresh."); return; }
            if (d.State != "device")
            {
                Log("The phone is \"" + d.State + "\"" + (d.State == "unauthorized" ? ": accept the USB debugging prompt on the phone, then Refresh." : "."));
                return;
            }
            string url = _serverUrl.Text.Trim().TrimEnd('/');
            Func<bool> ask = () => (bool)Invoke((Func<bool>)(() => MessageBox.Show(this,
                "The phone has an iFruit app signed with another key (the original app, or a build from another PC).\n\n" +
                "Remove it and install this one? The app's own data on the phone is erased; Chop's save stays on this PC.",
                "iFruit Revival", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));
            await Run("Installing", c => PhoneInstaller.Install(d, url, ask, Log, c));
        }

        void RefreshDevices(bool quiet)
        {
            if (Tools.AdbExe() == null)
            {
                if (!quiet) EnsureTools(Tools.Adb);
                if (Tools.AdbExe() == null) return;
            }
            Task.Run(() =>
            {
                try
                {
                    var list = PhoneInstaller.Devices(Log);
                    BeginInvoke((Action)(() =>
                    {
                        string before = (_devices.SelectedItem as Device)?.Serial ?? _settings.Get("device");
                        _devices.Items.Clear();
                        foreach (var d in list) _devices.Items.Add(d);
                        var pick = list.FirstOrDefault(d => d.Serial == before) ?? list.FirstOrDefault(d => d.State == "device") ?? list.FirstOrDefault();
                        if (pick != null) _devices.SelectedItem = pick;
                        if (!quiet) Log(list.Count == 0 ? "No phone found." : list.Count + " phone(s) found.");
                    }));
                }
                catch (Exception ex) { if (!quiet) Log("adb: " + ex.Message); }
            });
        }

        /// <summary>Offers to download the tools that are missing; true when all are there.</summary>
        bool EnsureTools(params Tool[] needed)
        {
            var missing = needed.Where(t => !Tools.Have(t)).ToList();
            if (missing.Count == 0) return true;
            string list = string.Join("\n", missing.Select(t => "• " + t.Name + " (" + t.Size + ", " + t.License + ") from " + new Uri(t.Url).Host));
            if (MessageBox.Show(this, "These tools are needed and were not found on this PC:\n\n" + list +
                                "\n\nDownload them into the program's tools folder?", "iFruit Revival",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return false;
            SetBusy(true);
            _cancel = new CancellationTokenSource();
            var c = _cancel.Token;
            Task.Run(() =>
            {
                try { foreach (var t in missing) Tools.Download(t, Log, c); }
                catch (Exception ex) { Log("Download failed: " + ex.Message); }
            }).ContinueWith(_ => BeginInvoke((Action)(() =>
            {
                SetBusy(false);
                if (needed.All(Tools.Have)) Log("Tools ready: press the button again.");
                if (needed.Contains(Tools.Adb)) RefreshDevices(quiet: true);
            })));
            return false;
        }

        async Task Run(string what, Action<CancellationToken> work)
        {
            SetBusy(true);
            _cancel = new CancellationTokenSource();
            var c = _cancel.Token;
            try { await Task.Run(() => work(c)); }
            catch (OperationCanceledException ex) { Log(what + ": stopped. " + ex.Message); }
            catch (Exception ex) { Log(what + " failed: " + ex.Message); }
            finally { SetBusy(false); }
        }

        // ---------- status ----------

        void UpdateStatus()
        {
            _server.Text = _link.ServerRunning
                ? "Server: running at " + GameLink.ServerUrl
                : "Server: not running (port " + GameLink.Port + " busy? Close the other iFruit Revival program and reopen this one)";
            _server.ForeColor = _link.ServerRunning ? Color.DarkGreen : Color.DarkRed;
            _game.Text = "GTA V: " + _link.Status;
            _game.ForeColor = _link.GameConnected ? Color.DarkGreen : SystemColors.ControlText;
        }

        void UpdateBuildState()
        {
            _buildState.Text = ApkBuilder.Built ? "Built: " + Path.Combine(ApkBuilder.OutputDir, ApkBuilder.ApkName) : "Not built yet.";
            _buildState.Padding = new Padding(6, 7, 0, 0);
        }

        void SetBusy(bool busy)
        {
            if (InvokeRequired) { BeginInvoke((Action)(() => SetBusy(busy))); return; }
            foreach (var c in _busyControls) c.Enabled = !busy;
            UseWaitCursor = busy;
        }

        void Log(string m)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + m + "\r\n";
            if (!IsHandleCreated) { _log.AppendText(line); return; }
            BeginInvoke((Action)(() =>
            {
                if (_log.TextLength > 400000) _log.Text = _log.Text.Substring(_log.TextLength - 200000);
                _log.AppendText(line);
            }));
        }

        void SaveSettings()
        {
            _settings.Set("apk", _apk.Text.Trim());
            _settings.Set("mainObb", _mainObb.Text.Trim());
            _settings.Set("patchObb", _patchObb.Text.Trim());
            _settings.Set("wifi", _wifiAddr.Text.Trim());
            if (_devices.SelectedItem is Device d) _settings.Set("device", d.Serial);
            _settings.Save();
        }

        // ---------- small UI helpers ----------

        void FileRow(TableLayoutPanel grid, int row, string caption, TextBox box, string filter)
        {
            box.Dock = DockStyle.Fill;
            var browse = new Button { Text = "Browse...", AutoSize = true };
            browse.Click += (o, e) =>
            {
                using (var d = new OpenFileDialog { Filter = filter, Title = caption })
                {
                    try { if (File.Exists(box.Text)) d.InitialDirectory = Path.GetDirectoryName(box.Text); } catch { }
                    if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.FileName;
                }
            };
            grid.Controls.Add(new Label { Text = caption, AutoSize = true, Padding = new Padding(0, 7, 6, 0) }, 0, row);
            grid.Controls.Add(box, 1, row);
            grid.Controls.Add(browse, 2, row);
            _busyControls.Add(browse);
        }

        static FlowLayoutPanel Row() => new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        static Label Caption(string t) => new Label { Text = t, Width = 120, Padding = new Padding(0, 6, 0, 0) };

        static Control Hint(TextBox box, string hint)
        {
            SetCue(box, hint);
            return box;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        static void SetCue(TextBox box, string text) => box.HandleCreated += (o, e) => SendMessage(box.Handle, 0x1501, (IntPtr)1, text);

        static LinkLabel LinkButton(string text, Action click)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 2, 14, 0) };
            l.LinkClicked += (o, e) => click();
            return l;
        }

        static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }
    }

    /// <summary>launcher.ini next to the program: the paths the user picked.</summary>
    public sealed class Settings
    {
        static string PathName => System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher.ini");
        readonly Dictionary<string, string> _v = new Dictionary<string, string>();

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (File.Exists(PathName))
                    foreach (var line in File.ReadAllLines(PathName))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) s._v[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch { }
            return s;
        }

        public string Get(string k) => _v.TryGetValue(k, out var v) ? v : "";
        public void Set(string k, string v) => _v[k] = v;

        public void Save()
        {
            try { File.WriteAllLines(PathName, _v.Select(p => p.Key + "=" + p.Value)); } catch { }
        }
    }
}
