// ChopServer.cs — minimal HTTP server (TcpListener: no admin rights or urlacl needed).
// Serves the companion app (embedded index.html) and the API:
//   GET  /api/state                    -> JSON state
//   POST /api/set?happiness=&hunger=&cleanliness=&trainingLevel=&collar=&credits=
//                                       -> manual edit (any subset of the keys)
//   POST /api/cmd/{name}                -> host commands (reset, resetdefault, resume)
// No PIN or login: anyone on the same network who can reach the port can use the API.
//   *    /<host>.rockstargames.com/...  -> RosEmulator (original iFruit app, patched APK)
using System.Collections.Generic;
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

namespace IFruitRevival
{
    public sealed class ChopServer : IDisposable
    {
        private readonly ChopSim _sim;
        private readonly Func<string> _gameInfo;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private readonly byte[] _page;
        /// <summary>Extra host commands (e.g. reset). Returns the message, or null if unknown.</summary>
        public Func<string, string> Command;
        public Action<string> Log;
        /// <summary>Fake Social Club endpoints for the original iFruit app (optional).</summary>
        public RosEmulator Ros;
        private const int MaxBody = 4 * 1024 * 1024;

        public ChopServer(ChopSim sim, Func<string> gameInfoJson)
        {
            _sim = sim; _gameInfo = gameInfoJson;
            _page = LoadPage();
        }

        public void Start(IPAddress bind, int port)
        {
            _listener = new TcpListener(bind, port);
            _listener.Start();
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "ChopServer" };
            _thread.Start();
        }

        private void Loop()
        {
            while (_running)
            {
                TcpClient c;
                try { c = _listener.AcceptTcpClient(); }
                catch { if (!_running) return; continue; }
                ThreadPool.QueueUserWorkItem(_ => Handle(c));
            }
        }

        private void Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    var stream = client.GetStream();
                    string head = ReadHead(stream);
                    if (head == null) return;
                    var headLines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string requestLine = headLines[0];
                    if (string.IsNullOrEmpty(requestLine)) return;
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int h = 1; h < headLines.Length; h++)
                    {
                        int i = headLines[h].IndexOf(':');
                        if (i > 0) headers[headLines[h].Substring(0, i).Trim()] = headLines[h].Substring(i + 1).Trim();
                    }
                    string lenText, expect;
                    int contentLength = 0;
                    if (headers.TryGetValue("Content-Length", out lenText)) int.TryParse(lenText, out contentLength);
                    if (contentLength < 0 || contentLength > MaxBody) { Send(stream, 400, "text/plain", "body too large"); return; }
                    if (headers.TryGetValue("Expect", out expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
                    {
                        var cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                        stream.Write(cont, 0, cont.Length);
                    }
                    byte[] body = ReadExact(stream, contentLength);

                    var parts = requestLine.Split(' ');
                    if (parts.Length < 2) { Send(stream, 400, "text/plain", "bad request"); return; }
                    string method = parts[0], target = parts[1];
                    string path = target, query = "";
                    int q = target.IndexOf('?');
                    if (q >= 0) { path = target.Substring(0, q); query = target.Substring(q + 1); }

                    // Original iFruit app: /<host>.rockstargames.com/<path>
                    if (Ros != null && path.Length > 1)
                    {
                        int slash = path.IndexOf('/', 1);
                        string host = slash < 0 ? path.Substring(1) : path.Substring(1, slash - 1);
                        if (RosEmulator.IsRosHost(host))
                        {
                            client.ReceiveTimeout = 0;
                            var rr = new RosRequest { Method = method, Host = host, Path = slash < 0 ? "/" : path.Substring(slash),
                                                      Query = query, Headers = headers, Body = body };
                            var resp = Ros.Handle(rr);
                            Send(stream, resp.Code, resp.ContentType, resp.Body, writeBody: method != "HEAD");
                            return;
                        }
                    }

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                    { Send(stream, 200, "text/html; charset=utf-8", _page); return; }

                    if (!path.StartsWith("/api/")) { Send(stream, 404, "text/plain", "not found"); return; }

                    if (method == "GET" && path == "/api/state")
                    {
                        Send(stream, 200, "application/json", _sim.ToJson(_sim.Snapshot(), Extra()));
                        return;
                    }
                    if (method == "POST" && path == "/api/set")
                    {
                        string msg = ManualSet(query);
                        bool ok = msg != null;
                        Send(stream, 200, "application/json",
                            _sim.ToJson(_sim.Snapshot(), "\"ok\":" + (ok ? "true" : "false") + ",\"message\":\"" +
                                        (ok ? msg : "Nothing to change.") + "\"," + Extra()));
                        return;
                    }
                    if (method == "POST" && path.StartsWith("/api/cmd/") && Command != null)
                    {
                        string msg = Command(WebUtility.UrlDecode(path.Substring("/api/cmd/".Length)));
                        bool ok = msg != null;
                        msg = (msg ?? "unknown command").Replace("\\", "\\\\").Replace("\"", "\\\"");
                        Send(stream, 200, "application/json",
                            _sim.ToJson(_sim.Snapshot(), "\"ok\":" + (ok ? "true" : "false") + ",\"message\":\"" + msg + "\"," + Extra()));
                        return;
                    }
                    Send(stream, 404, "application/json", "{\"ok\":false,\"message\":\"unknown route\"}");
                }
                catch { /* connection dropped; ignore */ }
            }
        }

        private string Extra()
        {
            string app = Ros?.AppSaveJson();
            return app == null ? _gameInfo() : _gameInfo() + "," + app;
        }

        /// <summary>Manual edit from the web page. Values are clamped by ChopSim.Set.</summary>
        private string ManualSet(string query)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var changed = new List<string>();
            Func<string, double?> num = k =>
            {
                double d;
                string v = QueryValue(query, k);
                if (v == null || !double.TryParse(v, System.Globalization.NumberStyles.Float, ci, out d)) return null;
                changed.Add(k);
                return d;
            };
            double? h = num("happiness"), hu = num("hunger"), cl = num("cleanliness"),
                    tl = num("trainingLevel"), co = num("collar"), cr = num("credits");
            if (changed.Count == 0) return null;
            _sim.Set(s =>
            {
                if (h.HasValue) s.Happiness = (float)h.Value;
                if (hu.HasValue) s.Hunger = (float)hu.Value;
                if (cl.HasValue) s.Cleanliness = (float)cl.Value;
                if (tl.HasValue) { s.TrainingLevel = (int)tl.Value; s.TrainingProgress = 0; }
                if (co.HasValue) s.Collar = (int)co.Value;
                if (cr.HasValue) s.Credits = Math.Max(0, (int)cr.Value);
            });
            Log?.Invoke("manual edit from the web page: " + string.Join(", ", changed));
            if (Ros != null)
            {
                var s = _sim.Snapshot();
                var vals = new Dictionary<string, string>();
                Func<float, string> pct = f => ((int)Math.Round(f)).ToString(ci);
                if (h.HasValue) vals["happiness"] = pct(s.Happiness);
                if (hu.HasValue) vals["hunger"] = pct(s.Hunger);
                if (cl.HasValue) vals["cleanliness"] = pct(s.Cleanliness);
                if (tl.HasValue) vals["trainingLevel"] = s.TrainingLevel.ToString(ci);
                if (co.HasValue) vals["collar"] = s.Collar.ToString(ci);
                if (cr.HasValue) vals["credits"] = s.Credits.ToString(ci);
                if (!Ros.ApplyManualEdit(vals))
                    return "Saved: " + string.Join(", ", changed) + ". The app has not synced yet; it gets these values after its first sign-in.";
                return "Saved: " + string.Join(", ", changed) + ". Close iFruit on the phone completely and open it again to see them.";
            }
            return "Saved: " + string.Join(", ", changed) + ".";
        }

        private static string QueryValue(string query, string key)
        {
            foreach (var kv in query.Split('&'))
            {
                int e = kv.IndexOf('=');
                if (e > 0 && kv.Substring(0, e) == key) return WebUtility.UrlDecode(kv.Substring(e + 1));
            }
            return null;
        }

        private static void Send(Stream s, int code, string type, string body) => Send(s, code, type, Encoding.UTF8.GetBytes(body));

        private static void Send(Stream s, int code, string type, byte[] body, bool writeBody = true)
        {
            string status = code == 200 ? "OK" : code == 401 ? "Unauthorized" : code == 404 ? "Not Found" :
                            code == 500 ? "Internal Server Error" : "Bad Request";
            string head = "HTTP/1.1 " + code + " " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length +
                          "\r\nDate: " + DateTime.UtcNow.ToString("r") +
                          "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            if (writeBody && body.Length > 0) s.Write(body, 0, body.Length);
            s.Flush();
        }

        /// <summary>Reads the request line and headers (up to the blank line), byte by byte.</summary>
        private static string ReadHead(Stream s)
        {
            var buf = new List<byte>(512);
            while (buf.Count < 65536)
            {
                int b = s.ReadByte();
                if (b < 0) return buf.Count == 0 ? null : Encoding.ASCII.GetString(buf.ToArray());
                buf.Add((byte)b);
                int n = buf.Count;
                if (n >= 4 && buf[n - 4] == '\r' && buf[n - 3] == '\n' && buf[n - 2] == '\r' && buf[n - 1] == '\n')
                    return Encoding.ASCII.GetString(buf.ToArray(), 0, n - 4);
                if (n >= 2 && buf[n - 2] == '\n' && buf[n - 1] == '\n')
                    return Encoding.ASCII.GetString(buf.ToArray(), 0, n - 2).Replace("\n", "\r\n");
            }
            return null;
        }

        private static byte[] ReadExact(Stream s, int count)
        {
            var data = new byte[count];
            int got = 0;
            while (got < count)
            {
                int r = s.Read(data, got, count - got);
                if (r <= 0) break;
                got += r;
            }
            if (got == count) return data;
            var part = new byte[got];
            Array.Copy(data, part, got);
            return part;
        }

        private static byte[] LoadPage()
        {
            var asm = Assembly.GetExecutingAssembly();
            foreach (var name in asm.GetManifestResourceNames())
                if (name.EndsWith("index.html"))
                    using (var st = asm.GetManifestResourceStream(name))
                    using (var ms = new MemoryStream()) { st.CopyTo(ms); return ms.ToArray(); }
            return Encoding.UTF8.GetBytes("<h1>index.html not embedded</h1>");
        }

        public void Dispose()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
        }
    }
}
