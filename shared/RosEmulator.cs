// RosEmulator.cs — fake Rockstar Online Services (ROS) endpoints for the original iFruit app.
//
// The patched APK (apk/build.py) rewrites  https://<host>.rockstargames.com/<path>
// to                                       http://<pc>:8765/<host>.rockstargames.com/<path>
// ChopServer hands those requests here. The protocol is inferred from strings in libifruit.so
// (see docs/apk-analysis.md), so every request and response is written to ros-log.txt to refine it.
//
// Login: any e-mail, and the host PIN as the password. Cloud writes need a ticket we issued.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ChopApp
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
        private readonly string _pin;
        private readonly string _dir;
        private readonly Action<string> _log;
        private readonly object _lock = new object();
        private readonly HashSet<string> _tickets = new HashSet<string>();
        private readonly string _ticketsPath;
        private readonly Func<long> _now;

        public const long RockstarId = 100000001;
        public string Nickname = "ChopRevival";
        /// <summary>Platform reported as linked (OnlineService). Adjust after seeing what the app expects.</summary>
        public string LinkedPlatform = "pcros";
        /// <summary>How long a Presence WaitMessage long-poll is held before an empty reply.</summary>
        public int PresenceHoldMs = 25000;

        public RosEmulator(ChopSim sim, string pin, string dataDir, Action<string> log = null, Func<long> now = null)
        {
            _sim = sim; _pin = pin; _dir = dataDir; _log = log ?? (_ => { });
            _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Directory.CreateDirectory(Path.Combine(_dir, "cloud"));
            _ticketsPath = Path.Combine(_dir, "ros-tickets.txt");
            if (File.Exists(_ticketsPath))
                foreach (var t in File.ReadAllLines(_ticketsPath)) if (t.Trim().Length > 0) _tickets.Add(t.Trim());
        }

        public static bool IsRosHost(string host) =>
            host.EndsWith(".rockstargames.com", StringComparison.OrdinalIgnoreCase);

        public RosResponse Handle(RosRequest r)
        {
            RosResponse resp;
            try { resp = Route(r); }
            catch (Exception e) { resp = RosResponse.Error("InternalError", e.GetType().Name, 500); }
            Trace(r, resp);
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
                string pass = Get(form, "password");
                if (pass != _pin) return RosResponse.Error("AuthenticationFailed", "Password");
                string email = Get(form, "email") ?? Get(form, "login") ?? "chop@local";
                return RosResponse.Ok(TicketXml(IssueTicket(), email));
            }
            if (pl.EndsWith("/auth.asmx/createaccountsc") || pl.EndsWith("/auth.asmx/requestresetpassword"))
                return RosResponse.Error("NotAllowed", "UseThePinAsPassword");

            // ---- socialclub.asmx ----
            if (pl.EndsWith("/socialclub.asmx/getscauthtoken"))
                return RosResponse.Ok("<Result>" + NewToken() + "</Result>");
            if (pl.EndsWith("/getlinkedaccountinfo"))
                return RosResponse.Ok("<PlayerAccounts Count=\"1\"><PlayerAccount AccountId=\"" + RockstarId +
                                      "\" OnlineService=\"" + LinkedPlatform + "\" UserId=\"" + RockstarId +
                                      "\" UserName=\"" + Nickname + "\"></PlayerAccount></PlayerAccounts>");

            // ---- presence / telemetry / misc services ----
            if (pl.Contains("/presence.asmx/waitmessage"))
            {
                Thread.Sleep(PresenceHoldMs);
                return new RosResponse { ContentType = "text/plain", Body = new byte[0] };
            }
            if (pl.Contains("/presence.asmx/") || pl.Contains("/telemetry.asmx/"))
                return RosResponse.Ok();
            if (pl.Contains("/clans.asmx/"))
                return RosResponse.Ok("<Clans Count=\"0\" />");

            // ---- cloud static assets (Titles/…, global/sc/countries/…) ----
            if (pl.Contains("/titles/") || pl.Contains("/global/"))
                return CloudStatic(r);

            // ---- cloud files (members/...) ----
            if (pl.Contains("/members/"))
                return Cloud(r, form);

            return RosResponse.Error("DoesNotExist", null, 404);
        }

        /// <summary>Serves captured Rockstar CDN files (embedded ros-static/* or dataDir override).</summary>
        private RosResponse CloudStatic(RosRequest r)
        {
            string path = r.Path.Replace('\\', '/');
            int titles = path.IndexOf("/Titles/", StringComparison.OrdinalIgnoreCase);
            int global = path.IndexOf("/global/", StringComparison.OrdinalIgnoreCase);
            int idx = titles >= 0 ? titles : global;
            if (idx < 0) return RosResponse.Error("DoesNotExist", null, 404);
            string rel = path.Substring(idx + 1).TrimStart('/'); // Titles/... or global/...
            if (rel.Contains("..") || rel.IndexOf(':') >= 0) return RosResponse.Error("DoesNotExist", null, 404);

            byte[] data = LoadEmbeddedStatic(rel);
            if (data == null)
            {
                string disk = Path.Combine(_dir, "ros-static", rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(disk)) data = File.ReadAllBytes(disk);
            }
            if (data == null) return RosResponse.Error("DoesNotExist", null, 404);

            string ct = rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? "text/xml" :
                        rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" :
                        "application/octet-stream";
            return new RosResponse { Code = 200, ContentType = ct, Body = data };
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
            string file = Path.Combine(_dir, "cloud", Sanitize(rel));
            bool isDog = rel.IndexOf("/dog/", StringComparison.OrdinalIgnoreCase) >= 0;
            string ticket = QueryValue(r.Query, "ticket") ?? Get(form, "ticket");

            if (r.Method == "POST" || r.Method == "PUT")
            {
                if (!TicketValid(ticket)) return RosResponse.Error("AuthenticationFailed", "Ticket", 401);
                byte[] content = ExtractUpload(r);
                lock (_lock) File.WriteAllBytes(file, content);
                if (isDog) ApplyDog(Encoding.UTF8.GetString(content));
                return RosResponse.Ok();
            }

            if (!File.Exists(file)) return RosResponse.Error("DoesNotExist", null, 404);
            string text;
            lock (_lock) text = File.ReadAllText(file, Encoding.UTF8);
            if (isDog) text = PatchDog(text);
            return new RosResponse { ContentType = "application/json", Body = Encoding.UTF8.GetBytes(text) };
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
            if (v.Count == 0) { _log("dog upload had none of the known keys"); return; }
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

        private string TicketXml(string ticket, string email)
        {
            long now = _now();
            return "<Ticket>" + ticket + "</Ticket><PosixTime>" + now + "</PosixTime><SecsUntilExpiration>86400</SecsUntilExpiration>" +
                   "<PlayerAccountId>" + RockstarId + "</PlayerAccountId><Region>1</Region>" +
                   "<RockstarAccount><RockstarId>" + RockstarId + "</RockstarId><Age>30</Age><AvatarUrl></AvatarUrl>" +
                   "<CountryCode>BR</CountryCode><Email>" + WebUtility.HtmlEncode(email) + "</Email><LanguageCode>en</LanguageCode>" +
                   "<Nickname>" + Nickname + "</Nickname></RockstarAccount>" +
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

        private void Trace(RosRequest r, RosResponse resp)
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
                    body = Regex.Replace(body, "(password=)[^&]*", "$1***", RegexOptions.IgnoreCase);
                    sb.Append("  body (").Append(r.Body.Length).Append(" bytes): ").AppendLine(body);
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
