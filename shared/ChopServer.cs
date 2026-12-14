// ChopServer.cs — minimal HTTP server (TcpListener: no admin rights or urlacl needed).
// Serves the companion app (embedded index.html) and the API:
//   GET  /api/state                    -> JSON state
//   POST /api/action/{name}?value=N    -> feed | wash | pet | fetch | walk | train | buycollar
//   POST /api/cmd/{name}                -> host commands (reset, resetdefault, resume)
// Every API call requires the PIN (X-Chop-Pin header or ?pin=), shown by the host.
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

namespace ChopApp
{
    public sealed class ChopServer : IDisposable
    {
        private readonly ChopSim _sim;
        private readonly string _pin;
        private readonly Func<string> _gameInfo;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private readonly byte[] _page;
        /// <summary>Extra host commands (e.g. reset). Returns the message, or null if unknown.</summary>
        public Func<string, string> Command;

        public ChopServer(ChopSim sim, string pin, Func<string> gameInfoJson)
        {
            _sim = sim; _pin = pin; _gameInfo = gameInfoJson;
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
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII);
                    string requestLine = reader.ReadLine();
                    if (string.IsNullOrEmpty(requestLine)) return;
                    string pinHeader = null; int contentLength = 0;
                    string line;
                    while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                    {
                        int i = line.IndexOf(':');
                        if (i <= 0) continue;
                        string k = line.Substring(0, i).Trim().ToLowerInvariant(), v = line.Substring(i + 1).Trim();
                        if (k == "x-chop-pin") pinHeader = v;
                        else if (k == "content-length") int.TryParse(v, out contentLength);
                    }
                    if (contentLength > 0 && contentLength < 4096) { var buf = new char[contentLength]; reader.Read(buf, 0, contentLength); }

                    var parts = requestLine.Split(' ');
                    if (parts.Length < 2) { Send(stream, 400, "text/plain", "bad request"); return; }
                    string method = parts[0], target = parts[1];
                    string path = target, query = "";
                    int q = target.IndexOf('?');
                    if (q >= 0) { path = target.Substring(0, q); query = target.Substring(q + 1); }
                    string pin = pinHeader ?? QueryValue(query, "pin");

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                    { Send(stream, 200, "text/html; charset=utf-8", _page); return; }

                    if (!path.StartsWith("/api/")) { Send(stream, 404, "text/plain", "not found"); return; }
                    if (pin != _pin) { Send(stream, 401, "application/json", "{\"ok\":false,\"message\":\"PIN incorreto\"}"); return; }

                    if (method == "GET" && path == "/api/state")
                    {
                        Send(stream, 200, "application/json", _sim.ToJson(_sim.Snapshot(), _gameInfo()));
                        return;
                    }
                    if (method == "POST" && path.StartsWith("/api/action/"))
                    {
                        string action = WebUtility.UrlDecode(path.Substring("/api/action/".Length));
                        int.TryParse(QueryValue(query, "value"), out int value);
                        var r = _sim.Do(action, value);
                        string msg = r.Message.Replace("\\", "\\\\").Replace("\"", "\\\"");
                        Send(stream, 200, "application/json",
                            _sim.ToJson(_sim.Snapshot(), "\"ok\":" + (r.Ok ? "true" : "false") + ",\"message\":\"" + msg + "\"," + _gameInfo()));
                        return;
                    }
                    if (method == "POST" && path.StartsWith("/api/cmd/") && Command != null)
                    {
                        string msg = Command(WebUtility.UrlDecode(path.Substring("/api/cmd/".Length)));
                        bool ok = msg != null;
                        msg = (msg ?? "unknown command").Replace("\\", "\\\\").Replace("\"", "\\\"");
                        Send(stream, 200, "application/json",
                            _sim.ToJson(_sim.Snapshot(), "\"ok\":" + (ok ? "true" : "false") + ",\"message\":\"" + msg + "\"," + _gameInfo()));
                        return;
                    }
                    Send(stream, 404, "application/json", "{\"ok\":false,\"message\":\"unknown route\"}");
                }
                catch { /* connection dropped; ignore */ }
            }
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

        private static void Send(Stream s, int code, string type, byte[] body)
        {
            string status = code == 200 ? "OK" : code == 401 ? "Unauthorized" : code == 404 ? "Not Found" : "Bad Request";
            string head = "HTTP/1.1 " + code + " " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length +
                          "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            s.Write(body, 0, body.Length);
            s.Flush();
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
