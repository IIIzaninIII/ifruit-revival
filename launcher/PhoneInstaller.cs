// PhoneInstaller.cs — installs the built APK and its OBB files on a phone through adb, and tells the
// app where the server is (server.txt).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace IFruitRevival.Launcher
{
    public sealed class Device
    {
        public string Serial, Model, State;
        public override string ToString() => (Model ?? Serial) + (Model != null ? " (" + Serial + ")" : "") + (State != "device" ? " — " + State : "");
    }

    public static class PhoneInstaller
    {
        const string Pkg = ApkBuilder.Package;
        const string ObbDir = "/sdcard/Android/obb/" + Pkg;
        const string FilesDir = "/sdcard/Android/data/" + Pkg + "/files";

        static string Adb => Tools.AdbExe() ?? throw new InvalidOperationException("adb was not found.");

        public static List<Device> Devices(Action<string> log)
        {
            var r = Tools.Run(Adb, "devices -l", log, quiet: true);
            var list = new List<Device>();
            foreach (var line in r.Output.Split('\n').Select(l => l.Trim()))
            {
                if (line.Length == 0 || line.StartsWith("List of devices") || line.StartsWith("*")) continue;
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                var model = Regex.Match(line, @"model:(\S+)");
                list.Add(new Device { Serial = parts[0], State = parts[1], Model = model.Success ? model.Groups[1].Value.Replace('_', ' ') : null });
            }
            return list;
        }

        /// <summary>Android 11+ wireless debugging: pair once with the code the phone shows.</summary>
        public static bool Pair(string hostPort, string code, Action<string> log)
        {
            var r = Tools.Run(Adb, "pair " + hostPort + " " + code, log);
            return r.Code == 0 && r.Output.IndexOf("Successfully", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool Connect(string hostPort, Action<string> log)
        {
            var r = Tools.Run(Adb, "connect " + hostPort, log);
            return r.Code == 0 && r.Output.IndexOf("connected", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   r.Output.IndexOf("cannot", StringComparison.OrdinalIgnoreCase) < 0 &&
                   r.Output.IndexOf("failed", StringComparison.OrdinalIgnoreCase) < 0;
        }

        /// <summary>
        /// Installs output\ifruit-revival.apk, copies the OBB files the app needs (skipped when the phone
        /// already has them) and writes server.txt. askUninstall is called when the phone has a copy signed
        /// with another key; returning true removes it (the app's data is lost, its saves stay on the PC).
        /// </summary>
        public static void Install(Device d, string serverUrl, Func<bool> askUninstall, Action<string> log, CancellationToken cancel)
        {
            string apk = Path.Combine(ApkBuilder.OutputDir, ApkBuilder.ApkName);
            string s = "-s " + d.Serial + " ";

            log("Installing the app on " + d + "...");
            var r = Tools.Run(Adb, s + "install -r " + Tools.Quote(apk), log, cancel);
            if (r.Code != 0 && Regex.IsMatch(r.Output, "INSTALL_FAILED_UPDATE_INCOMPATIBLE|signatures do not match|INSTALL_FAILED_VERSION_DOWNGRADE"))
            {
                if (!askUninstall()) throw new OperationCanceledException("The app on the phone was kept; nothing was installed.");
                Tools.Run(Adb, s + "uninstall " + Pkg, log, cancel);
                r = Tools.Run(Adb, s + "install " + Tools.Quote(apk), log, cancel);
            }
            if (r.Code != 0 || r.Output.IndexOf("Success", StringComparison.Ordinal) < 0)
                throw new InvalidOperationException("adb install failed.");

            // Android 11+: the OBB folder must be created by the app itself (run-as works because the
            // patched app is debuggable), or the app cannot read files pushed into it.
            Shell(d, "run-as " + Pkg + " mkdir -p " + ObbDir, log, cancel);
            var have = Tools.Run(Adb, s + "shell ls -l " + ObbDir, log, cancel, quiet: true).Output;
            foreach (var (name, size) in new[] { (ApkBuilder.MainObbName, ApkBuilder.MainObbSize), (ApkBuilder.PatchObbName, ApkBuilder.PatchObbSize) })
            {
                if (Regex.IsMatch(have, @"\s" + size + @"\s.*" + Regex.Escape(name)))
                {
                    log(name + " is already on the phone.");
                    continue;
                }
                log("Copying " + name + (size > 1 << 20 ? " (" + (size >> 20) + " MB, this takes a while)" : "") + "...");
                var p = Tools.Run(Adb, s + "push " + Tools.Quote(Path.Combine(ApkBuilder.OutputDir, name)) + " " + ObbDir + "/", log, cancel, quiet: true);
                if (p.Code != 0) throw new InvalidOperationException("Copying " + name + " failed:\n" + p.Output.Trim());
            }
            Shell(d, "run-as " + Pkg + " sh -c 'chmod 666 " + ObbDir + "/*'", log, cancel);

            log("Pointing the app to " + serverUrl + " (server.txt)...");
            Shell(d, "run-as " + Pkg + " sh -c 'mkdir -p " + FilesDir + " && echo " + serverUrl + " > " + FilesDir + "/server.txt'", log, cancel);
            string check = Tools.Run(Adb, s + "shell cat " + FilesDir + "/server.txt", log, cancel, quiet: true).Output.Trim();
            if (check != serverUrl) throw new InvalidOperationException("server.txt could not be written (got \"" + check + "\").");
            log("Installed. Open iFruit on the phone and sign in with any e-mail and any password.");
        }

        /// <summary>Starts the app on the phone.</summary>
        public static void Launch(Device d, Action<string> log) =>
            Tools.Run(Adb, "-s " + d.Serial + " shell monkey -p " + Pkg + " -c android.intent.category.LAUNCHER 1", log, quiet: true);

        static void Shell(Device d, string cmd, Action<string> log, CancellationToken cancel)
        {
            var r = Tools.Run(Adb, "-s " + d.Serial + " shell \"" + cmd + "\"", log, cancel);
            if (r.Code != 0) throw new InvalidOperationException("adb shell failed: " + cmd);
        }
    }
}
