// Tools.cs — finds (or downloads into tools\) the programs the launcher needs: Java (for apktool and
// the signer), apktool, uber-apk-signer and adb.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace IFruitRevival.Launcher
{
    public sealed class Tool
    {
        public string Name, Url, FileName, Sha256, Size, License;
        public override string ToString() => Name;
    }

    public static class Tools
    {
        public static readonly string Dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools");

        // Pinned versions, checked against the SHA-256 their authors publish.
        public static readonly Tool Apktool = new Tool
        {
            Name = "Apktool 3.0.3", FileName = "apktool_3.0.3.jar", Size = "15 MB", License = "Apache 2.0",
            Url = "https://github.com/iBotPeaches/Apktool/releases/download/v3.0.3/apktool_3.0.3.jar",
            Sha256 = "dbf930b076c6b9be08d57c449cacefc3bdd6b71ebd59b3066fc0e1f5b14f9423",
        };
        public static readonly Tool Signer = new Tool
        {
            Name = "uber-apk-signer 1.3.0", FileName = "uber-apk-signer-1.3.0.jar", Size = "3 MB", License = "Apache 2.0",
            Url = "https://github.com/patrickfav/uber-apk-signer/releases/download/v1.3.0/uber-apk-signer-1.3.0.jar",
            Sha256 = "e1299fd6fcf4da527dd53735b56127e8ea922a321128123b9c32d619bba1d835",
        };
        // Latest releases from their official hosts (no fixed hash).
        public static readonly Tool Java = new Tool
        {
            Name = "Java 17 (Eclipse Temurin JRE)", FileName = "jre", Size = "45 MB", License = "GPLv2 with Classpath Exception",
            Url = "https://api.adoptium.net/v3/binary/latest/17/ga/windows/x64/jre/hotspot/normal/eclipse",
        };
        public static readonly Tool Adb = new Tool
        {
            Name = "Android platform-tools (adb)", FileName = "platform-tools", Size = "7 MB", License = "Android SDK terms",
            Url = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip",
        };

        public static string JarPath(Tool t)
        {
            string p = Path.Combine(Dir, t.FileName);
            return File.Exists(p) ? p : null;
        }

        public static string JavaExe()
        {
            var candidates = new[]
            {
                Path.Combine(Dir, "jre", "bin", "java.exe"),
                Environment.GetEnvironmentVariable("JAVA_HOME") is string h && h.Length > 0 ? Path.Combine(h, "bin", "java.exe") : null,
            };
            foreach (var c in candidates) if (c != null && File.Exists(c)) return c;
            return OnPath("java.exe");
        }

        /// <summary>keytool next to the java that is used.</summary>
        public static string KeytoolExe()
        {
            string java = JavaExe();
            if (java == null) return null;
            string k = Path.Combine(Path.GetDirectoryName(java), "keytool.exe");
            return File.Exists(k) ? k : OnPath("keytool.exe");
        }

        public static string AdbExe()
        {
            var candidates = new[]
            {
                Path.Combine(Dir, "platform-tools", "adb.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe"),
            };
            foreach (var c in candidates) if (File.Exists(c)) return c;
            return OnPath("adb.exe");
        }

        public static bool Have(Tool t)
        {
            if (t == Java) return JavaExe() != null && KeytoolExe() != null;
            if (t == Adb) return AdbExe() != null;
            return JarPath(t) != null;
        }

        static string OnPath(string exe)
        {
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try
                {
                    if (d.Length == 0) continue;
                    string p = Path.Combine(d.Trim('"'), exe);
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        /// <summary>Downloads a tool into tools\. Reports progress as text.</summary>
        public static void Download(Tool t, Action<string> log, CancellationToken cancel)
        {
            Directory.CreateDirectory(Dir);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string tmp = Path.Combine(Dir, t.FileName + ".download");
            log("Downloading " + t.Name + " from " + new Uri(t.Url).Host + "...");
            var req = (HttpWebRequest)WebRequest.Create(t.Url);
            req.UserAgent = "iFruitRevival-Launcher";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(tmp))
            {
                long total = resp.ContentLength, done = 0, lastShown = 0;
                var buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    dst.Write(buf, 0, n);
                    done += n;
                    if (done - lastShown >= 4 << 20)
                    {
                        lastShown = done;
                        log("  " + (done >> 20) + " MB" + (total > 0 ? " of " + (total >> 20) + " MB" : ""));
                    }
                }
            }
            if (t.Sha256 != null)
            {
                string got = Sha256(tmp);
                if (got != t.Sha256)
                {
                    File.Delete(tmp);
                    throw new InvalidOperationException(t.Name + ": the download does not match the published SHA-256.");
                }
            }
            if (t == Java || t == Adb)
            {
                string unpack = Path.Combine(Dir, t.FileName + ".unpack");
                if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
                ZipFile.ExtractToDirectory(tmp, unpack);
                File.Delete(tmp);
                // The JRE zip holds one folder (jdk-17...-jre); platform-tools holds "platform-tools".
                string inner = Directory.GetDirectories(unpack).Single();
                string target = Path.Combine(Dir, t.FileName);
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.Move(inner, target);
                Directory.Delete(unpack, true);
            }
            else
            {
                string target = Path.Combine(Dir, t.FileName);
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target);
            }
            log(t.Name + " is ready.");
        }

        public static string Sha256(string path)
        {
            using (var h = SHA256.Create())
            using (var f = File.OpenRead(path))
                return string.Concat(h.ComputeHash(f).Select(b => b.ToString("x2")));
        }

        /// <summary>Runs a program, sends every output line to log, returns exit code and the whole output.</summary>
        public static (int Code, string Output) Run(string exe, string args, Action<string> log, CancellationToken cancel = default, bool quiet = false)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            var all = new System.Text.StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                DataReceivedEventHandler h = (o, e) =>
                {
                    if (e.Data == null) return;
                    lock (all) all.AppendLine(e.Data);
                    if (!quiet && e.Data.Trim().Length > 0) log("  " + e.Data);
                };
                p.OutputDataReceived += h;
                p.ErrorDataReceived += h;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                while (!p.WaitForExit(200))
                    if (cancel.IsCancellationRequested) { try { p.Kill(); } catch { } cancel.ThrowIfCancellationRequested(); }
                p.WaitForExit();
                return (p.ExitCode, all.ToString());
            }
        }

        public static string Quote(string s) => "\"" + s + "\"";
    }
}
