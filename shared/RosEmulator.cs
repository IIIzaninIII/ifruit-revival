// RosEmulator.cs — fake Rockstar Online Services (ROS) endpoints for the original iFruit app.
//
// The patched APK (launcher/ApkBuilder.cs) rewrites  https://<host>.rockstargames.com/<path>
// to                                       http://<pc>:8765/<host>.rockstargames.com/<path>
// ChopServer hands those requests here. The protocol is inferred from strings in libifruit.so
// (see docs/apk-analysis.md), so every request and response is written to ros-log.txt to refine it.
//
// Login: any e-mail and any password (the real APK obfuscates the body, so the server cannot
// check them anyway).
// Cloud writes need a ticket we issued.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace IFruitRevival
{
    public sealed class RosRequest
    {
        public string Method = "GET";
        public string Host = "";   // e.g. prod.ros.rockstargames.com
        public string Path = "/";  // path after the host, starts with '/'
        public string Query = "";  // without '?'
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];
    }

    public sealed class RosResponse
    {
        public int Code = 200;
        public string ContentType = "text/xml; charset=utf-8";
        public byte[] Body = new byte[0];
        public static RosResponse Xml(string inner, int code = 200) => new RosResponse
        {
            Code = code,
            Body = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Response xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" " +
                                          "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" + inner + "</Response>")
        };
        public static RosResponse Ok(string inner = "") => Xml("<Status>1</Status>" + inner);
        public static RosResponse Error(string code, string codeEx = null, int http = 200) =>
            Xml("<Status>0</Status><Error Code=\"" + code + "\"" + (codeEx != null ? " CodeEx=\"" + codeEx + "\"" : "") + " />", http);
    }

    public sealed class RosEmulator
    {
        private readonly ChopSim _sim;
        private readonly string _dir;
        private readonly Action<string> _log;
        private readonly object _lock = new object();
        private readonly HashSet<string> _tickets = new HashSet<string>();
        private readonly string _ticketsPath;
        private readonly Func<long> _now;

        public const long RockstarId = 100000001;
        // Social Club nickname (app settings, Plates tab title) and the ownerID inside every save the app
        // writes. Taken from the local Steam persona so the whole app shows the player's name. Saves
        // written under an earlier name are handed back to the app with the current one (OwnerFix).
        public string Nickname = SteamPersona.Get() ?? "IFruitRevival";
        /// <summary>Linked platform account name (invoice "Profile Name"); the nickname unless set.</summary>
        public string PlatformUserName;
        private static readonly Regex AnyOwner = new Regex("\"ownerID\"\\s*:\\s*\"(?:[^\"\\\\]|\\\\.)*\"");
        private string OwnerFix(string json) => AnyOwner.Replace(json, _ => "\"ownerID\":\"" + JsonEscape(Nickname) + "\"");
        /// <summary>
        /// Platform reported as linked (OnlineService). libifruit maps the save's PlatformID through
        /// { "Unknown", "np", "xbl", "sc" }; PC is 3, so the order invoice's "Profile Name" only shows the
        /// UserName of an account whose OnlineService is "sc".
        /// </summary>
        public string LinkedPlatform = "sc";
        string LinkedUserName => !string.IsNullOrEmpty(PlatformUserName) ? PlatformUserName : Nickname;
        /// <summary>How long a Presence WaitMessage long-poll is held before an empty reply.</summary>
        public int PresenceHoldMs = 25000;
        private readonly List<string> presenceMessages = new List<string>();

        /// <summary>
        /// Tells the app, through its open Presence WaitMessage, that one of its cloud files changed, so it
        /// fetches it again. libifruit matches a line {"ros.cloud.file.changed":"/members/sc/&lt;id&gt;/&lt;path&gt;"}
        /// against the files it watches; <paramref name="path"/> is the member path, such as GTA5/car/gamesc.json.
        /// </summary>
        public void NotifyCloudFileChanged(string path)
        {
            lock (presenceMessages)
            {
                presenceMessages.Add("{\"ros.cloud.file.changed\":\"/members/sc/" + RockstarId + "/" + path + "\"}");
                Monitor.PulseAll(presenceMessages);
            }
        }

        /// <summary>Waits up to <paramref name="ms"/> for Presence messages and takes them (one per line).</summary>
        public string TakePresenceMessages(int ms)
        {
            lock (presenceMessages)
            {
                if (presenceMessages.Count == 0) Monitor.Wait(presenceMessages, ms);
                if (presenceMessages.Count == 0) return "";
                string text = string.Join("\n", presenceMessages) + "\n";
                presenceMessages.Clear();
                return text;
            }
        }
        // Minimal valid empty ZIP (EOCD only) for stubbed DLC packages.
        private static readonly byte[] EmptyZip = {
            0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        };

        public RosEmulator(ChopSim sim, string dataDir, Action<string> log = null, Func<long> now = null)
        {
            _sim = sim; _dir = dataDir; _log = log ?? (_ => { });
            _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Directory.CreateDirectory(Path.Combine(_dir, "cloud"));
            _ticketsPath = Path.Combine(_dir, "ros-tickets.txt");
            if (File.Exists(_ticketsPath))
                foreach (var t in File.ReadAllLines(_ticketsPath)) if (t.Trim().Length > 0) _tickets.Add(t.Trim());
            LoadAppSave();
            LoadPlatformKey();
        }

        // ---------- Encrypted request bodies ----------
        // The app encrypts game-service form bodies (licenseplates.asmx, ...) with the "platform key"
        // built into libifruit.so: base64 of [version][32-byte RC4 key][16-byte XOR key][16-byte hash key].
        // Body = 16-byte header + RC4(form) + 20-byte SHA-1. The per-request RC4 key is
        // header XOR (first 16 RC4 keystream bytes of the RC4 key, XOR the XOR key).
        // The key is Rockstar's, so it is not in this repository: the launcher reads it from the user's
        // own APK into ifruit-platform-key.txt next to the program. Without it those bodies stay unreadable.
        private byte[] _bodyMask;

        private void LoadPlatformKey()
        {
            string file = Path.Combine(_dir, "ifruit-platform-key.txt");
            if (!File.Exists(file)) { _log("no ifruit-platform-key.txt: encrypted requests (license plates) cannot be read"); return; }
            try { SetPlatformKey(File.ReadAllText(file).Trim()); }
            catch (Exception e) { _log("ifruit-platform-key.txt is not valid: " + e.Message); }
        }

        /// <summary>Base64 platform key (see above); throws if it is malformed.</summary>
        public void SetPlatformKey(string base64)
        {
            byte[] k = Convert.FromBase64String(base64);
            if (k.Length != 65) throw new FormatException("expected 65 bytes, got " + k.Length);
            var rc4Key = new byte[32]; Array.Copy(k, 1, rc4Key, 0, 32);
            byte[] mask = Rc4(rc4Key, new byte[16]);
            for (int i = 0; i < 16; i++) mask[i] ^= k[33 + i];
            _bodyMask = mask;
        }

        /// <summary>Plain form text of an encrypted body, or null if there is no key or it does not decode.</summary>
        public string DecryptBody(byte[] body)
        {
            if (_bodyMask == null || body.Length < 16 + 20 + 1) return null;
            var key = new byte[16];
            for (int i = 0; i < 16; i++) key[i] = (byte)(body[i] ^ _bodyMask[i]);
            var data = new byte[body.Length - 36];
            Array.Copy(body, 16, data, 0, data.Length);
            byte[] plain = Rc4(key, data);
            foreach (byte b in plain) if (b < 0x20 || b > 0x7e) return null; // url-encoded form text only
            string text = Encoding.ASCII.GetString(plain);
            return text.IndexOf('=') > 0 ? text : null;
        }

        private static bool LooksPlain(byte[] body)
        {
            foreach (byte b in body) if ((b < 0x20 || b > 0x7e) && b != '\r' && b != '\n' && b != '\t') return false;
            return true;
        }

        private static byte[] Rc4(byte[] key, byte[] data)
        {
            var s = new byte[256];
            for (int i = 0; i < 256; i++) s[i] = (byte)i;
            for (int i = 0, j = 0; i < 256; i++)
            {
                j = (j + s[i] + key[i % key.Length]) & 255;
                byte t = s[i]; s[i] = s[j]; s[j] = t;
            }
            var o = new byte[data.Length];
            for (int n = 0, i = 0, j = 0; n < data.Length; n++)
            {
                i = (i + 1) & 255; j = (j + s[i]) & 255;
                byte t = s[i]; s[i] = s[j]; s[j] = t;
                o[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 255]);
            }
            return o;
        }

        // ---------- Last save the iFruit app sent (read-only view for the web page) ----------
        private Dictionary<string, string> _appSave;
        private long _appSaveAt;

        /// <summary>The app's restore point (ifruit/savedata.json) is always its latest full save.</summary>
        private void LoadAppSave()
        {
            try
            {
                FileInfo newest = null;
                foreach (var f in new DirectoryInfo(Path.Combine(_dir, "cloud")).GetFiles("*_GTA5_ifruit_savedata.json"))
                    if (newest == null || f.LastWriteTimeUtc > newest.LastWriteTimeUtc) newest = f;
                if (newest == null) return;
                string json = File.ReadAllText(newest.FullName, Encoding.UTF8);
                if (IsAppSave(json)) RememberAppSave(json, new DateTimeOffset(newest.LastWriteTimeUtc).ToUnixTimeSeconds());
            }
            catch (Exception e) { _log("could not read the last app save: " + e.Message); }
        }

        private void RememberAppSave(string json, long at)
        {
            int i = json.IndexOf("\"saveData\"", StringComparison.Ordinal);
            if (i < 0) return;
            var d = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(json.Substring(i), "\"([^\"\\\\]+)\"\\s*:\\s*\"([^\"\\\\]*)\""))
                d[m.Groups[1].Value] = m.Groups[2].Value;
            lock (_lock) { _appSave = d; _appSaveAt = at; }
        }

        /// <summary>JSON member "app":{...} with every key of the app's last save, or null if none yet.</summary>
        public string AppSaveJson()
        {
            Dictionary<string, string> d; long at;
            lock (_lock) { d = _appSave; at = _appSaveAt; }
            if (d == null) return null;
            var sb = new StringBuilder("\"app\":{\"receivedAt\":").Append(at).Append(",\"data\":{");
            bool first = true;
            foreach (var kv in d)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(JsonEscape(kv.Key)).Append("\":\"").Append(JsonEscape(kv.Value)).Append('"');
            }
            return sb.Append("}}").ToString();
        }

        private static string JsonEscape(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public static bool IsRosHost(string host) =>
            host.EndsWith(".rockstargames.com", StringComparison.OrdinalIgnoreCase);

        public RosResponse Handle(RosRequest r)
        {
            RosResponse resp;
            bool decrypted = false;
            if (r.Body.Length > 0 && !LooksPlain(r.Body))
            {
                string plain = DecryptBody(r.Body);
                if (plain != null) { r.Body = Encoding.ASCII.GetBytes(plain); decrypted = true; }
            }
            try { resp = Route(r); }
            catch (Exception e) { resp = RosResponse.Error("InternalError", e.GetType().Name, 500); }
            Trace(r, resp, decrypted);
            return resp;
        }

        private RosResponse Route(RosRequest r)
        {
            string p = r.Path;
            string pl = p.ToLowerInvariant();
            var form = ParseForm(r);

            // ---- auth.asmx ----
            if (pl.EndsWith("/auth.asmx/createticketsc3") || pl.EndsWith("/auth.asmx/createticketsc"))
            {
                // Any e-mail and password: there is a single local account.
                string email = Get(form, "email") ?? Get(form, "login");
                if (string.IsNullOrWhiteSpace(email)) email = LinkedUserName + "@local";
                return RosResponse.Ok(TicketXml(IssueTicket(), email));
            }
            if (pl.EndsWith("/auth.asmx/createaccountsc") || pl.EndsWith("/auth.asmx/requestresetpassword"))
                return RosResponse.Error("NotAllowed", "AnyPasswordWorks");

            // ---- socialclub.asmx ----
            if (pl.EndsWith("/socialclub.asmx/getscauthtoken"))
                return RosResponse.Ok("<Result>" + NewToken() + "</Result>");
            if (pl.EndsWith("/getlinkedaccountinfo"))
                return RosResponse.Ok("<PlayerAccounts Count=\"1\"><PlayerAccount AccountId=\"" + RockstarId +
                                      "\" OnlineService=\"" + LinkedPlatform + "\" UserId=\"" + RockstarId +
                                      "\" UserName=\"" + WebUtility.HtmlEncode(LinkedUserName) +
                                      "\"></PlayerAccount></PlayerAccounts>");

            // ---- presence / telemetry / misc services ----
            if (pl.Contains("/presence.asmx/waitmessage"))
            {
                string msgs = TakePresenceMessages(PresenceHoldMs);
                if (msgs.Length > 0) _log("Presence: told the app " + msgs.Trim().Replace("\n", " "));
                return new RosResponse { ContentType = "text/plain", Body = Encoding.UTF8.GetBytes(msgs) };
            }
            if (pl.Contains("/presence.asmx/") || pl.Contains("/telemetry.asmx/"))
                return RosResponse.Ok();
            if (pl.Contains("/clans.asmx/"))
                return RosResponse.Ok("<Clans Count=\"0\" />");
            if (pl.Contains("/facebook.asmx/"))
                return RosResponse.Ok("<Result />");
            if (pl.Contains("/licenseplates.asmx/"))
                return LicensePlates(pl.Substring(pl.LastIndexOf('/') + 1), form);

            // DLC package ZIPs are gone from Rockstar's CDN (HTTP 500). Chop does not need
            // vehicle-horn packs — serve an empty list and empty ZIP stubs so download succeeds.
            if (pl.EndsWith("/v3_dlc_packages.json") || pl.EndsWith("/dlc_packages.json"))
                return new RosResponse
                {
                    ContentType = "application/json",
                    Body = Encoding.UTF8.GetBytes("{\"packages\":[]}")
                };
            if (pl.Contains("/packages/") && pl.EndsWith(".zip"))
                return new RosResponse { ContentType = "application/zip", Body = EmptyZip };

            // ---- cloud static assets (Titles/…, global/sc/countries/…) ----
            if (pl.Contains("/titles/") || pl.Contains("/global/"))
                return CloudStatic(r);

            // ---- cloud files (members/...) ----
            if (pl.Contains("/members/"))
                return Cloud(r, form);

            return RosResponse.Error("DoesNotExist", null, 404);
        }

        /// <summary>Serves Rockstar's CDN files (app config, localisation, country lists, terms):
        /// downloaded from the real CDN the first time and cached under dataDir/ros-static. None of
        /// Rockstar's files are shipped in this repository; the only embedded ones are our own
        /// fallback notices for the legal texts.</summary>
        private RosResponse CloudStatic(RosRequest r)
        {
            string path = r.Path.Replace('\\', '/');
            int titles = path.IndexOf("/Titles/", StringComparison.OrdinalIgnoreCase);
            int global = path.IndexOf("/global/", StringComparison.OrdinalIgnoreCase);
            int idx = titles >= 0 ? titles : global;
            if (idx < 0) return RosResponse.Error("DoesNotExist", null, 404);
            string rel = path.Substring(idx + 1).TrimStart('/'); // Titles/... or global/...
            if (rel.Contains("..") || rel.IndexOf(':') >= 0) return RosResponse.Error("DoesNotExist", null, 404);

            string disk = Path.Combine(_dir, "ros-static", rel.Replace('/', Path.DirectorySeparatorChar));
            byte[] data;
            // The patched app decrypts title files with our key (launcher/NativePatches.cs), so Rockstar's
            // encrypted ones are useless to it: the config is always ours, and so is the localisation
            // override, an empty one (the app keeps its built-in texts, but a fresh install refuses to
            // log in when the file is missing: "Failed to get cloud data").
            if (IsAppConfig(rel))
                data = EncryptCloudFile(Encoding.UTF8.GetBytes(AppConfigXml()));
            else if (IsLocalisation(rel))
                data = EncryptCloudFile(Encoding.UTF8.GetBytes("{}"));
            else if (!UseRockstarFiles)
                data = IsLegal(rel) ? LegalFallback(rel) : LoadEmbeddedStatic(rel) ?? OwnFallback(rel);
            else if (IsLegal(rel))
            {
                // Legal texts: the originals from Rockstar's CDN (cached), a short local notice only
                // when the CDN cannot be reached.
                data = File.Exists(disk) ? File.ReadAllBytes(disk) : null;
                if (data == null) data = FetchAndCacheCloud(rel, disk);
                if (data == null) data = LegalFallback(rel);
            }
            else
            {
                data = LoadEmbeddedStatic(rel);
                if (data == null && File.Exists(disk)) data = File.ReadAllBytes(disk);
                if (data == null) data = FetchAndCacheCloud(rel, disk);
                if (data == null) data = OwnFallback(rel);
            }
            if (data == null) return RosResponse.Error("DoesNotExist", null, 404);

            string ct = rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? "text/xml" :
                        rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" :
                        "application/octet-stream";
            return new RosResponse { Code = 200, ContentType = ct, Body = data };
        }

        private static bool IsAppConfig(string rel) =>
            Regex.IsMatch(rel.Replace('\\', '/'), @"/v3_appconfig_[a-z]+\.xml$", RegexOptions.IgnoreCase);
        private static bool IsLocalisation(string rel) =>
            rel.Replace('\\', '/').IndexOf("/localisation/", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Key the patched app uses for cloud title files: SHA-256 of a fixed text, our own
        /// (launcher/NativePatches.cs puts the same key into libifruit.so).</summary>
        public static readonly byte[] CloudKey =
            System.Security.Cryptography.SHA256.Create().ComputeHash(Encoding.ASCII.GetBytes("iFruit Revival cloud key v1"));

        /// <summary>Cloud title file encryption as the app expects it: AES-256-ECB over the whole
        /// 16-byte blocks, the remaining tail bytes left as they are.</summary>
        public static byte[] EncryptCloudFile(byte[] plain) => CloudCrypt(plain, true);
        public static byte[] DecryptCloudFile(byte[] data) => CloudCrypt(data, false);

        private static byte[] CloudCrypt(byte[] input, bool encrypt)
        {
            var output = (byte[])input.Clone();
            int whole = input.Length / 16 * 16;
            if (whole == 0) return output;
            using (var aes = System.Security.Cryptography.Aes.Create())
            {
                aes.Mode = System.Security.Cryptography.CipherMode.ECB;
                aes.Padding = System.Security.Cryptography.PaddingMode.None;
                aes.Key = CloudKey;
                using (var t = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor())
                    t.TransformBlock(input, 0, whole, output, 0);
            }
            return output;
        }

        /// <summary>The app's start-up config (v3_appconfig_and.xml), written for iFruit Revival:
        /// home screen with every original item, no sunset dialog. Background and icon names
        /// refer to images inside the app.</summary>
        public static string AppConfigXml()
        {
            var sb = new StringBuilder();
            sb.Append("<appconfig>\n")
              .Append("<ifruit_version>0.0.10.0</ifruit_version>\n")
              // Seconds between a change and the app uploading its save (Rockstar used 120). The PC is
              // on the same network, so a short delay keeps the game and the web page current.
              .Append("<save_data_delay>10</save_data_delay>\n")
              .Append("<sign_in_delay>30</sign_in_delay>\n")
              .Append("<manual_app_enabled>1</manual_app_enabled>\n")
              .Append("<snapmatic_app_enabled>1</snapmatic_app_enabled>\n")
              .Append("<long_polling_enabled>0</long_polling_enabled>\n")
              .Append("<use_new_auth_method>1</use_new_auth_method>\n")
              .Append("<use_https_enabled>1</use_https_enabled>\n")
              .Append("<appbackgrounds>\n");
            for (int i = 1; i <= 5; i++) sb.Append("  <background>CELL_BACKGROUND").Append(i).Append("</background>\n");
            sb.Append("</appbackgrounds>\n<appicons>\n");
            Action<int, string, string, string, int, string> icon = (id, label, size, image, fit, link) =>
                sb.Append("  <icon>\n    <id>").Append(id).Append("</id>\n    <label>").Append(label)
                  .Append("</label>\n    <size>").Append(size).Append("</size>\n    <image>").Append(image)
                  .Append("</image>\n    <fitToBounds>").Append(fit).Append("</fitToBounds>\n    <enabled>1</enabled>\n")
                  .Append(link == null ? "" : "    " + link + "\n").Append("  </icon>\n");
            Func<string, string> url = u => "<link type=\"url\" value=\"" + u + "\" />";
            Func<string, string> play = pkg => "<link type=\"app\" src=\"PLAY\" alt=\"" + pkg + "\" value=\"" + pkg + "\" />";
            icon(0, "LSCustomsKey", "30.0", "CELL_CELL_BUTTON_LS", 1, null);
            icon(1, "ChopTheDogKey", "30.0", "CELL_CELL_BUTTON_CHOP", 1, null);
            icon(5, "SettingsTitleKey", "30.0", "CELL_CELL_BUTTON_SETTINGS", 0, null);
            // Shortcuts: web pages and the other games' Play Store pages (nothing served by us).
            icon(3, "SocialClubSettingsKey", "22.5", "CELL_CELL_BUTTON_SC", 0, url("https://socialclub.rockstargames.com/"));
            icon(2, "Store", "22.5", "CELL_CELL_BUTTON_RS", 0, url("https://www.rockstarwarehouse.com/"));
            icon(14, "GTA LCS", "22.5", "CELL_BUTTON_GTALCS", 0, play("com.rockstargames.gtalcs"));
            icon(7, "GTA III", "22.5", "CELL_CELL_BUTTON_GTA3", 0, play("com.rockstar.gta3"));
            icon(8, "Vice City", "22.5", "CELL_CELL_BUTTON_GTAVICE", 0, play("com.rockstargames.gtavc"));
            icon(11, "San Andreas", "22.5", "CELL_CELL_BUTTON_GTASA", 0, play("com.rockstargames.gtasa"));
            icon(13, "GTA CTW", "22.5", "CELL_BUTTON_CTW", 0, play("com.rockstargames.gtactw"));
            icon(4, "GTA V", "22.5", "CELL_CELL_BUTTON_V", 0, null);
            icon(10, "GTAV Manual", "22.5", "CELL_CELL_BUTTON_MANUAL", 0, play("com.rockstargames.gtavmanual"));
            icon(9, "Snapmatic", "22.5", "CELL_CELL_BUTTON_MEDIA", 0, url("https://socialclub.rockstargames.com/games/gtav/snapmatic/"));
            icon(6, "Lifeinvader", "22.5", "CELL_CELL_BUTTON_LIFEINVADER", 0, url("https://www.lifeinvader.com/"));
            return sb.Append("</appicons>\n<kill_switch>0</kill_switch>\n</appconfig>\n").ToString();
        }

        /// <summary>Our own replacement for a CDN file the app cannot work without, or null.</summary>
        private static byte[] OwnFallback(string rel)
        {
            // global/sc/countries/<lang>.xml: without it the login screen stops with
            // "failed to get the country list". Built from Windows' own region data.
            var m = Regex.Match(rel.Replace('\\', '/'), @"^global/sc/countries/([A-Za-z-]+)\.xml$", RegexOptions.IgnoreCase);
            if (m.Success) return Encoding.UTF8.GetBytes(CountriesXml(m.Groups[1].Value));
            return null;
        }

        /// <summary>Country list in the format of Social Club's GetCountries (Code = ISO 3166 alpha-2).
        /// Names: English for "en", otherwise the Windows display language's names.</summary>
        public static string CountriesXml(string lang)
        {
            var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
            {
                RegionInfo r;
                try { r = new RegionInfo(c.Name); } catch { continue; }
                string code = r.TwoLetterISORegionName;
                if (code.Length != 2 || !char.IsLetter(code[0]) || !char.IsLetter(code[1]) || names.ContainsKey(code)) continue;
                names[code] = lang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? r.EnglishName : r.DisplayName;
            }
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n")
              .Append("<Response xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" ms=\"0\" xmlns=\"GetCountriesResponse\">\n")
              .Append("  <Status>1</Status>\n  <Countries>\n");
            foreach (var kv in names)
                sb.Append("    <Country Code=\"").Append(kv.Key).Append("\" Name=\"").Append(System.Security.SecurityElement.Escape(kv.Value)).Append("\" />\n");
            return sb.Append("  </Countries>\n</Response>\n").ToString();
        }

        private static bool IsLegal(string rel) => rel.IndexOf("/legal/", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Local notice for a legal file: the embedded one for that document and language
        /// (any platform folder), else the English one.</summary>
        private static byte[] LegalFallback(string rel)
        {
            string[] parts = rel.Replace('\\', '/').Split('/');
            if (parts.Length < 2) return null;
            string doc = parts[parts.Length - 2], file = parts[parts.Length - 1];
            return LoadEmbeddedStatic("Titles/gta5ifruit/ios/legal/" + doc + "/" + file)
                ?? LoadEmbeddedStatic("Titles/gta5ifruit/ios/legal/" + doc + "/" + doc + "_en.xml");
        }

        /// <summary>False: behave as if Rockstar's CDN were gone (no download, no cached copies).</summary>
        public bool UseRockstarFiles = true;

        /// <summary>Downloads a file from Rockstar's CDN; null when unavailable. Replaceable for tests.</summary>
        public Func<string, byte[]> CdnFetch = DownloadFromCdn;
        private readonly Dictionary<string, DateTime> _cdnMisses = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan CdnMissMemory = TimeSpan.FromMinutes(10);

        private byte[] FetchAndCacheCloud(string rel, string diskPath)
        {
            // A miss is remembered for a while, so a file the CDN does not have (or a CDN that is
            // down) does not stall every request from the phone.
            lock (_cdnMisses)
                if (_cdnMisses.TryGetValue(rel, out var at) && DateTime.UtcNow - at < CdnMissMemory) return null;
            byte[] data = null;
            try { data = CdnFetch?.Invoke(rel); }
            catch (Exception e) { _log("cdn miss " + rel + ": " + e.GetType().Name); }
            if (data == null || data.Length == 0)
            {
                lock (_cdnMisses) _cdnMisses[rel] = DateTime.UtcNow;
                return null;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(diskPath));
                lock (_lock) File.WriteAllBytes(diskPath, data);
            }
            catch { /* cache is best-effort */ }
            _log("cdn cached " + rel + " (" + data.Length + " bytes)");
            return data;
        }

        private static byte[] DownloadFromCdn(string rel)
        {
            // Short timeout so a dead CDN cannot stall login on the phone.
            var req = (HttpWebRequest)WebRequest.Create("https://prod.cloud.rockstargames.com/" + rel.Replace('\\', '/'));
            req.Method = "GET";
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.UserAgent = "ros";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var st = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                if (st == null) return null;
                st.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static byte[] LoadEmbeddedStatic(string rel)
        {
            string logical = "ros-static/" + rel.Replace('\\', '/');
            var asm = Assembly.GetExecutingAssembly();
            foreach (var name in asm.GetManifestResourceNames())
            {
                if (!name.EndsWith(logical, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(name, logical, StringComparison.OrdinalIgnoreCase))
                    continue;
                using (var st = asm.GetManifestResourceStream(name))
                {
                    if (st == null) return null;
                    using (var ms = new MemoryStream()) { st.CopyTo(ms); return ms.ToArray(); }
                }
            }
            return null;
        }

        // ---------- cloud ----------
        private RosResponse Cloud(RosRequest r, Dictionary<string, string> form)
        {
            string rel = r.Path.Substring(r.Path.ToLowerInvariant().IndexOf("/members/", StringComparison.Ordinal) + 1);
            bool isDog = rel.IndexOf("/dog/", StringComparison.OrdinalIgnoreCase) >= 0;
            string ticket = QueryValue(r.Query, "ticket") ?? Get(form, "ticket");
            bool write = r.Method == "POST" || r.Method == "PUT";

            // The app uploads to the folder (".../GTA5/dog/") and names the file in the multipart
            // part (filename="appsc.json"); store it under that name so it can be read back.
            if (write && rel.EndsWith("/"))
            {
                string name = UploadFileName(r);
                if (!string.IsNullOrEmpty(name)) rel += name;
            }
            string file = Path.Combine(_dir, "cloud", Sanitize(rel));

            if (write)
            {
                if (!TicketValid(ticket)) return RosResponse.Error("AuthenticationFailed", "Ticket", 401);
                byte[] content = ExtractUpload(r);
                string upload = Encoding.UTF8.GetString(content);
                lock (_lock)
                {
                    // Until the app has restarted and read a manual edit back, its uploads still carry
                    // the old values: keep the edited ones.
                    if (_pendingEdit != null && IsAppSave(upload))
                    {
                        upload = SetKeys(upload, _pendingEdit);
                        content = Encoding.UTF8.GetBytes(upload);
                    }
                    File.WriteAllBytes(file, content);
                    // At start-up the app restores from GTA5/ifruit/savedata.json when that file is
                    // newer than its local save (a fresh install has none). Its dog upload is a dump
                    // of that same save, newer than the copy it put under ifruit/, so keep the
                    // restore point current.
                    if (isDog && !IsGameDogFile(rel) && IsAppSave(upload))
                    {
                        string saveRel = rel.Substring(0, rel.IndexOf("/dog/", StringComparison.OrdinalIgnoreCase)) + "/ifruit/savedata.json";
                        File.WriteAllBytes(Path.Combine(_dir, "cloud", Sanitize(saveRel)), content);
                    }
                }
                if (isDog && !IsGameDogFile(rel) && IsAppSave(upload)) RememberAppSave(upload, _now());
                if (isDog) ApplyDog(upload);
                return RosResponse.Ok();
            }

            // GTA5/dog/game<platform>.json is the file the game itself would have written. The game
            // never uploads here (IFruitRevival writes its memory instead), so build it from the simulation.
            if (isDog && IsGameDogFile(rel))
                return new RosResponse { ContentType = "application/json", Body = Encoding.UTF8.GetBytes(GameDogJson()) };

            if (!File.Exists(file)) return RosResponse.Error("DoesNotExist", null, 404);
            string text;
            lock (_lock)
            {
                text = OwnerFix(File.ReadAllText(file, Encoding.UTF8));
                // The restore file read at start-up: a pending manual edit must look newer than the
                // app's own save, or the app keeps its own.
                if (_pendingEdit != null && r.Method == "GET" && IsAppSave(text) &&
                    rel.EndsWith("/ifruit/savedata.json", StringComparison.OrdinalIgnoreCase))
                {
                    text = BumpSaveTime(text, File.GetLastWriteTimeUtc(file));
                    _pendingEdit = null;
                    _log("manual edit handed to the app");
                }
            }
            if (isDog) text = PatchDog(text);
            return new RosResponse { ContentType = "application/json", Body = Encoding.UTF8.GetBytes(text) };
        }

        private static bool IsAppSave(string json) =>
            json.IndexOf("\"saveData\"", StringComparison.Ordinal) >= 0 &&
            json.IndexOf("\"ConsoleID\"", StringComparison.Ordinal) >= 0;

        private static bool IsGameDogFile(string rel)
        {
            string name = rel.Substring(rel.LastIndexOf('/') + 1);
            return name.StartsWith("game", StringComparison.OrdinalIgnoreCase) &&
                   name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The game-side dog file, in the app's own wrapper and string-valued style.</summary>
        // Where Chop lives in the game (the app picks the yard from it): GameChopSafeHouse once IFruitRevival
        // has read it from the game, else the value the app last sent; 0 until then.
        private string _chopSafeHouse = "0";
        public int? GameChopSafeHouse;
        // The game sends a new random chopKilled each time the player kills Chop; when the app sees a value
        // different from the one it stored it empties Chop's happiness and shows its "Chop died" tutorial.
        // Null (key left out) until IFruitRevival sees Chop killed.
        public int? ChopKilled;

        public string GameDogJson()
        {
            var s = _sim.Snapshot();
            var ci = CultureInfo.InvariantCulture;
            Func<float, string> pct = f => ((int)Math.Round(f)).ToString(ci);
            return "{\"version\":1, \"ownerID\":\"" + JsonEscape(Nickname) + "\", \"saveData\":{" +
                   "\"happiness\":\"" + pct(s.Happiness) + "\"," +
                   "\"hunger\":\"" + pct(s.Hunger) + "\"," +
                   "\"cleanliness\":\"" + pct(s.Cleanliness) + "\"," +
                   "\"trainingLevel\":\"" + s.TrainingLevel.ToString(ci) + "\"," +
                   "\"collar\":\"" + s.Collar.ToString(ci) + "\"," +
                   "\"usedApp\":\"1\"," +
                   "\"chopSafeHouse\":\"" + (GameChopSafeHouse?.ToString(ci) ?? _chopSafeHouse) + "\"," +
                   (ChopKilled.HasValue ? "\"chopKilled\":\"" + ChopKilled.Value.ToString(ci) + "\"," : "") +
                   "\"time_stamp\":\"" + _now().ToString(ci) + "\"}}";
        }

        private static readonly string[] DogKeys = { "happiness", "hunger", "cleanliness", "trainingLevel", "collar", "credits" };

        /// <summary>Copies the app's values (any nesting level) into the simulation.</summary>
        public void ApplyDog(string json)
        {
            var v = new Dictionary<string, double>();
            foreach (var k in DogKeys)
            {
                var m = Regex.Match(json, "\"" + k + "\"\\s*:\\s*\"?(-?[0-9]+(?:\\.[0-9]+)?)\"?");
                if (m.Success) v[k] = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            var house = Regex.Match(json, "\"chopSafeHouse\"\\s*:\\s*\"?([0-9]+)\"?");
            if (house.Success) _chopSafeHouse = house.Groups[1].Value;
            if (v.Count == 0) { _log("dog upload had none of the known keys"); return; }
            // The app lets its meters run below 0 (e.g. "hunger":"-6" when Chop needs food) and
            // has no upper bound check; the game and ChopSim use 0..100, training 0..4.
            var clamped = new List<string>();
            Action<string, double, double> clamp = (k, lo, hi) =>
            {
                double x;
                if (!v.TryGetValue(k, out x)) return;
                double c = Math.Max(lo, Math.Min(hi, x));
                if (c != x) { clamped.Add(k + " " + x.ToString(CultureInfo.InvariantCulture) + "->" + c.ToString(CultureInfo.InvariantCulture)); v[k] = c; }
            };
            clamp("happiness", 0, 100); clamp("hunger", 0, 100); clamp("cleanliness", 0, 100);
            clamp("trainingLevel", 0, 4); clamp("collar", 0, 1000); clamp("credits", 0, int.MaxValue);
            if (clamped.Count > 0) _log("dog values out of range, clamped: " + string.Join(", ", clamped));
            _sim.Set(s =>
            {
                double x;
                if (v.TryGetValue("happiness", out x)) s.Happiness = (float)x;
                if (v.TryGetValue("hunger", out x)) s.Hunger = (float)x;
                if (v.TryGetValue("cleanliness", out x)) s.Cleanliness = (float)x;
                if (v.TryGetValue("trainingLevel", out x)) s.TrainingLevel = (int)x;
                if (v.TryGetValue("collar", out x)) s.Collar = (int)x;
                if (v.TryGetValue("credits", out x)) s.Credits = (int)x;
            });
            _log("dog data from iFruit applied (" + string.Join(", ", v.Keys) + ")");
        }

        /// <summary>Overwrites the known keys in the stored document with the current simulation values.</summary>
        public string PatchDog(string json)
        {
            var s = _sim.Snapshot();
            var ci = CultureInfo.InvariantCulture;
            var values = new Dictionary<string, string>
            {
                { "happiness", ((int)Math.Round(s.Happiness)).ToString(ci) },
                { "hunger", ((int)Math.Round(s.Hunger)).ToString(ci) },
                { "cleanliness", ((int)Math.Round(s.Cleanliness)).ToString(ci) },
                { "trainingLevel", s.TrainingLevel.ToString(ci) },
                { "collar", s.Collar.ToString(ci) },
                { "time_stamp", _now().ToString(ci) },
                { "usedApp", "1" },
            };
            foreach (var kv in values)
                json = Regex.Replace(json, "(\"" + kv.Key + "\"\\s*:\\s*\"?)-?[0-9]+(?:\\.[0-9]+)?", "${1}" + kv.Value);
            return json;
        }

        /// <summary>
        /// A manual edit from the web page. The app owns Chop's values: it keeps its own save and only
        /// takes GTA5/ifruit/savedata.json at start-up when that file's saveTime is newer than its own,
        /// and it uploads its copy after every change, which would undo the edit. So the edited keys (app
        /// names: happiness, hunger, cleanliness, trainingLevel, collar, credits) are written into the
        /// stored app files, kept in every upload until the app has restarted and read them back, and the
        /// restore file is served with a newer saveTime. The app shows them after it is restarted.
        /// Returns false when there is no app save yet.
        /// </summary>
        public bool ApplyManualEdit(IDictionary<string, string> values)
        {
            bool any = false;
            lock (_lock)
            {
                if (_pendingEdit == null) _pendingEdit = new Dictionary<string, string>();
                foreach (var kv in values) _pendingEdit[kv.Key] = kv.Value;
                if (values.ContainsKey("trainingLevel")) { _pendingEdit["training"] = "0"; _pendingEdit["currentTrainingAmount"] = "0"; }
                foreach (var f in new DirectoryInfo(Path.Combine(_dir, "cloud")).GetFiles("*.json"))
                {
                    bool save = f.Name.EndsWith("_GTA5_ifruit_savedata.json", StringComparison.OrdinalIgnoreCase);
                    bool dog = f.Name.IndexOf("_GTA5_dog_app", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!save && !dog) continue;
                    string json = File.ReadAllText(f.FullName, Encoding.UTF8);
                    if (!IsAppSave(json)) continue;
                    json = SetKeys(json, _pendingEdit);
                    File.WriteAllText(f.FullName, json, new UTF8Encoding(false));
                    if (save) { RememberAppSave(json, _now()); any = true; }
                }
            }
            return any;
        }

        // Keys of a manual edit the app has not read back yet (see ApplyManualEdit).
        private Dictionary<string, string> _pendingEdit;

        private static string SetKeys(string json, IDictionary<string, string> values)
        {
            foreach (var kv in values)
                json = Regex.Replace(json, "(\"" + Regex.Escape(kv.Key) + "\"\\s*:\\s*\"?)-?[0-9]+(?:\\.[0-9]+)?", "${1}" + kv.Value);
            return json;
        }

        /// <summary>
        /// The app's saveTime and time_stamp use its own clock (not plain UTC), so "now" on that clock is
        /// the stored saveTime plus the time since that file was written. The app also saves locally
        /// between uploads, so saveTime is put a day ahead to be sure it beats the local save; time_stamp
        /// (Chop's decay starts from it) gets "now". The app stamps its own time again on its next save.
        /// </summary>
        private static string BumpSaveTime(string json, DateTime writtenUtc)
        {
            var m = Regex.Match(json, "\"saveTime\"\\s*:\\s*\"?([0-9]+)");
            if (!m.Success) return json;
            long now = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) +
                       Math.Max(0, (long)(DateTime.UtcNow - writtenUtc).TotalSeconds);
            return SetKeys(json, new Dictionary<string, string>
            {
                ["saveTime"] = (now + 86400).ToString(CultureInfo.InvariantCulture),
                ["time_stamp"] = now.ToString(CultureInfo.InvariantCulture),
            });
        }

        // ---------- tickets ----------
        private string IssueTicket()
        {
            string t = NewToken();
            lock (_lock) { _tickets.Add(t); File.AppendAllText(_ticketsPath, t + Environment.NewLine); }
            return t;
        }

        public bool TicketValid(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            lock (_lock) return _tickets.Contains(t);
        }

        // ---- licenseplates.asmx (LS Customs) ----
        // The app reads a list of <LicensePlateInfo> elements, each with RockstarId, PlateText (up to
        // 15 chars), PlateIndex and PlateData. The first one's PlateData holds
        // modCount="n",selectedPlate="n"; an empty list crashes the app (out_of_range), so there is
        // always at least one plate. Plates live in licenseplates.txt next to the program:
        // first line "modCount selectedPlate", then one plate text per line.
        private const string DefaultPlate = "00000000";

        private RosResponse LicensePlates(string op, Dictionary<string, string> form)
        {
            lock (_lock)
            {
                int modCount, selected;
                var plates = LoadPlates(out modCount, out selected);
                switch (op)
                {
                    case "get":
                        var sb = new StringBuilder();
                        for (int i = 0; i < plates.Count; i++)
                            sb.Append("<LicensePlateInfo><RockstarId>").Append(RockstarId)
                              .Append("</RockstarId><PlateText>").Append(WebUtility.HtmlEncode(plates[i]))
                              .Append("</PlateText><PlateIndex>").Append(i)
                              .Append("</PlateIndex><PlateData>")
                              // Raw quotes: the app finds the values with strstr, it does not decode entities.
                              .Append(i == 0 ? "modCount=\"" + modCount + "\",selectedPlate=\"" + selected + "\"" : "SPPlate")
                              .Append("</PlateData></LicensePlateInfo>");
                        return RosResponse.Ok(sb.ToString());
                    case "isvalid":   // what the Plates tab calls (form: plateText)
                    case "checktext": // form: text
                        // Without the platform key the body is unreadable: then accept the text
                        // (the app already checks length and characters itself).
                        string asked = Get(form, "plateText") ?? Get(form, "text");
                        bool ok = asked == null || PlateTextValid(asked.Trim());
                        return RosResponse.Ok("<IsValid>" + (ok ? "true" : "false") + "</IsValid><IsProfane>false</IsProfane>" +
                                              "<IsReserved>false</IsReserved><IsMalformed>" + (ok ? "false" : "true") + "</IsMalformed>");
                    case "change":
                    {
                        if (Get(form, "plateText") == null) { _log("plate change: body unreadable (no platform key?)"); return RosResponse.Ok(); }
                        string text = Get(form, "plateText").Trim().ToUpperInvariant();
                        if (!PlateTextValid(text)) return RosResponse.Error("InvalidArgument", "licensePlateText");
                        if (plates.Contains(text)) return RosResponse.Error("AlreadyExists", "PLATE_ALREADY_EXISTS");
                        plates.Add(text);
                        PlateDataInto(form, ref modCount, ref selected);
                        SavePlates(plates, modCount, Math.Min(selected, plates.Count - 1));
                        _log("plate added: " + text);
                        return RosResponse.Ok();
                    }
                    case "changenoinsert":
                    {
                        if (Get(form, "newPlateText") == null) { _log("plate rename: body unreadable (no platform key?)"); return RosResponse.Ok(); }
                        string old = (Get(form, "oldPlateText") ?? "").Trim().ToUpperInvariant();
                        string text = Get(form, "newPlateText").Trim().ToUpperInvariant();
                        if (!PlateTextValid(text)) return RosResponse.Error("InvalidArgument", "licensePlateText");
                        int at = plates.IndexOf(old);
                        if (at < 0) return RosResponse.Error("DoesNotExist", "Plate");
                        if (text != old && plates.Contains(text)) return RosResponse.Error("AlreadyExists", "PLATE_ALREADY_EXISTS");
                        plates[at] = text;
                        modCount++;
                        PlateDataInto(form, ref modCount, ref selected);
                        SavePlates(plates, modCount, selected);
                        _log("plate renamed: " + old + " -> " + text);
                        return RosResponse.Ok();
                    }
                    case "deleteplate":
                    {
                        string text = (Get(form, "plateText") ?? "").Trim().ToUpperInvariant();
                        int at = plates.IndexOf(text);
                        if (at <= 0) return RosResponse.Error("NotAllowed", "Plate"); // the first one stays
                        plates.RemoveAt(at);
                        SavePlates(plates, modCount, Math.Min(selected, plates.Count - 1));
                        return RosResponse.Ok();
                    }
                }
                return RosResponse.Error("DoesNotExist", null, 404);
            }
        }

        // plateData from the app: modCount="n",selectedPlate="n" (either may be missing).
        private static void PlateDataInto(Dictionary<string, string> form, ref int modCount, ref int selected)
        {
            string data = Get(form, "plateData") ?? "";
            var m = Regex.Match(data, "modCount=\"(\\d+)\"");
            if (m.Success) modCount = int.Parse(m.Groups[1].Value);
            m = Regex.Match(data, "selectedPlate=\"(\\d+)\"");
            if (m.Success) selected = int.Parse(m.Groups[1].Value);
        }

        // 1 to 8 characters, letters, digits and spaces (what the game's plates can show).
        private static bool PlateTextValid(string t) =>
            !string.IsNullOrWhiteSpace(t) && t.Length <= 8 && Regex.IsMatch(t, "^[A-Za-z0-9 ]+$");

        private List<string> LoadPlates(out int modCount, out int selected)
        {
            modCount = 0; selected = 0;
            var plates = new List<string>();
            string file = Path.Combine(_dir, "licenseplates.txt");
            if (File.Exists(file))
            {
                var lines = File.ReadAllLines(file);
                if (lines.Length > 0)
                {
                    var head = lines[0].Split(' ');
                    if (head.Length > 0) int.TryParse(head[0], out modCount);
                    if (head.Length > 1) int.TryParse(head[1], out selected);
                }
                for (int i = 1; i < lines.Length; i++)
                    if (PlateTextValid(lines[i])) plates.Add(lines[i].ToUpperInvariant());
            }
            if (plates.Count == 0) plates.Add(DefaultPlate);
            selected = Math.Max(0, Math.Min(selected, plates.Count - 1));
            return plates;
        }

        private void SavePlates(List<string> plates, int modCount, int selected)
        {
            var lines = new List<string> { modCount + " " + selected };
            lines.AddRange(plates);
            File.WriteAllLines(Path.Combine(_dir, "licenseplates.txt"), lines);
        }

        private string TicketXml(string ticket, string email)
        {
            long now = _now();
            return "<Ticket>" + ticket + "</Ticket><PosixTime>" + now + "</PosixTime><SecsUntilExpiration>86400</SecsUntilExpiration>" +
                   "<PlayerAccountId>" + RockstarId + "</PlayerAccountId><Region>1</Region>" +
                   "<RockstarAccount><RockstarId>" + RockstarId + "</RockstarId><Age>30</Age><AvatarUrl></AvatarUrl>" +
                   "<CountryCode>BR</CountryCode><Email>" + WebUtility.HtmlEncode(email) + "</Email><LanguageCode>en</LanguageCode>" +
                   "<Nickname>" + WebUtility.HtmlEncode(Nickname) + "</Nickname></RockstarAccount>" +
                   "<Privileges>1,2,3,4,5,6,8,9,10,11,14,15,16,17,18,19,21,22,27</Privileges>";
        }

        private static string NewToken()
        {
            var b = new byte[24];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(b);
            return Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        // ---------- helpers ----------
        private static Dictionary<string, string> ParseForm(RosRequest r)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string ct;
            r.Headers.TryGetValue("Content-Type", out ct);
            if (r.Body.Length == 0 || (ct != null && ct.IndexOf("multipart", StringComparison.OrdinalIgnoreCase) >= 0)) return d;
            foreach (var kv in Encoding.UTF8.GetString(r.Body).Split('&'))
            {
                int e = kv.IndexOf('=');
                if (e > 0) d[WebUtility.UrlDecode(kv.Substring(0, e))] = WebUtility.UrlDecode(kv.Substring(e + 1));
            }
            return d;
        }

        private static string Get(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? v : null; }

        public static string QueryValue(string query, string key)
        {
            foreach (var kv in (query ?? "").Split('&'))
            {
                int e = kv.IndexOf('=');
                if (e > 0 && string.Equals(kv.Substring(0, e), key, StringComparison.OrdinalIgnoreCase))
                    return WebUtility.UrlDecode(kv.Substring(e + 1));
            }
            return null;
        }

        /// <summary>The filename="..." of the first multipart part, or null.</summary>
        public static string UploadFileName(RosRequest r)
        {
            if (r.Body == null || r.Body.Length == 0) return null;
            int n = Math.Min(r.Body.Length, 1024);
            string head = Encoding.UTF8.GetString(r.Body, 0, n);
            var m = Regex.Match(head, "filename=\"([^\"\\r\\n/\\\\]+)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Returns the first file part of a multipart body, or the raw body.</summary>
        public static byte[] ExtractUpload(RosRequest r)
        {
            string ct;
            r.Headers.TryGetValue("Content-Type", out ct);
            var m = ct == null ? Match.Empty : Regex.Match(ct, "boundary=\"?([^\";]+)\"?", RegexOptions.IgnoreCase);
            if (!m.Success) return r.Body;
            byte[] boundary = Encoding.ASCII.GetBytes("--" + m.Groups[1].Value);
            int start = IndexOf(r.Body, boundary, 0);
            if (start < 0) return r.Body;
            int headEnd = IndexOf(r.Body, Encoding.ASCII.GetBytes("\r\n\r\n"), start);
            if (headEnd < 0) return r.Body;
            int dataStart = headEnd + 4;
            int next = IndexOf(r.Body, boundary, dataStart);
            int dataEnd = next < 0 ? r.Body.Length : next;
            if (dataEnd - 2 >= dataStart && r.Body[dataEnd - 2] == '\r' && r.Body[dataEnd - 1] == '\n') dataEnd -= 2;
            var outp = new byte[dataEnd - dataStart];
            Array.Copy(r.Body, dataStart, outp, 0, outp.Length);
            return outp;
        }

        private static int IndexOf(byte[] hay, byte[] needle, int from)
        {
            for (int i = from; i <= hay.Length - needle.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        private static string Sanitize(string rel)
        {
            var sb = new StringBuilder();
            foreach (char c in rel) sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
            return sb.ToString();
        }

        private void Trace(RosRequest r, RosResponse resp, bool decrypted)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("==== ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(' ')
                  .Append(r.Method).Append(" https://").Append(r.Host).Append(r.Path);
                if (r.Query.Length > 0) sb.Append('?').Append(Regex.Replace(r.Query, "(ticket=)[^&]*", "$1***"));
                sb.AppendLine();
                foreach (var h in r.Headers) sb.Append("  ").Append(h.Key).Append(": ").AppendLine(h.Value);
                if (r.Body.Length > 0)
                {
                    string body = Encoding.UTF8.GetString(r.Body, 0, Math.Min(r.Body.Length, 8192));
                    body = Regex.Replace(body, "((?:password|ticket)=)[^&]*", "$1***", RegexOptions.IgnoreCase);
                    sb.Append("  body (").Append(r.Body.Length).Append(" bytes").Append(decrypted ? ", decrypted" : "")
                      .Append("): ").AppendLine(body);
                }
                sb.Append("  -> ").Append(resp.Code).Append(' ').Append(resp.ContentType).Append(": ")
                  .AppendLine(Encoding.UTF8.GetString(resp.Body, 0, Math.Min(resp.Body.Length, 2048)));
                lock (_lock) File.AppendAllText(Path.Combine(_dir, "ros-log.txt"), sb.ToString(), Encoding.UTF8);
                _log("iFruit " + r.Method + " " + r.Host + r.Path + " -> " + resp.Code);
            }
            catch { /* logging must never break a request */ }
        }
    }
}
